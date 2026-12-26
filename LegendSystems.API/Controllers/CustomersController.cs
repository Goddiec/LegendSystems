using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/customers")]
    [Authorize]
    public sealed class CustomersController : ControllerBase
    {
        private readonly ILogger<CustomersController> _logger;

        public CustomersController(
            ILogger<CustomersController> logger)
        {
            _logger = logger;
        }

        // GET https://localhost:7361/api/customers/details?storeCode=001&customerCode=CUST001
        [HttpGet("details")]
        [CompanyOperation("GET", "ERPEditCustomer", "storeCode", "customerCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetCustomerDetails(
            [FromQuery] string storeCode,
            [FromQuery] string customerCode,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(storeCode) ||
                string.IsNullOrWhiteSpace(customerCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code and customer code are required."
                });
            }

            if (!CanAccessStore(storeCode))
                return StatusCode(403, new { success = false, message = "Access to this company or store is denied." });

            const string sql = @"
                SELECT
                    c.Code,
                    c.Description,
                    c.Store,
                    (
                        COALESCE(c.Balance01, 0) + COALESCE(c.Balance02, 0) +
                        COALESCE(c.Balance03, 0) + COALESCE(c.Balance04, 0) +
                        COALESCE(c.Balance05, 0) + COALESCE(c.Balance06, 0) +
                        COALESCE(c.Balance07, 0) + COALESCE(c.Balance08, 0) +
                        COALESCE(c.Balance09, 0) + COALESCE(c.Balance10, 0) +
                        COALESCE(c.Balance11, 0) + COALESCE(c.Balance12, 0) +
                        COALESCE(c.Balance13, 0) +
                        COALESCE(c.LastBal01, 0) + COALESCE(c.LastBal02, 0) +
                        COALESCE(c.LastBal03, 0) + COALESCE(c.LastBal04, 0) +
                        COALESCE(c.LastBal05, 0) + COALESCE(c.LastBal06, 0) +
                        COALESCE(c.LastBal07, 0) + COALESCE(c.LastBal08, 0) +
                        COALESCE(c.LastBal09, 0) + COALESCE(c.LastBal10, 0) +
                        COALESCE(c.LastBal11, 0) + COALESCE(c.LastBal12, 0) +
                        COALESCE(c.LastBal13, 0) +
                        COALESCE(c.balance, 0)
                    ) AS Balance,
                    c.Address01,
                    c.Address02,
                    c.Address03,
                    c.Address04,
                    c.Address05,
                    c.SalesRep,
                    c.PriceRegime,
                    c.Creditlimit AS CreditLimit,
                    c.TaxCode,
                    COALESCE(t.tax_value, 0) AS TaxValue
                FROM tblcustomers c
                INNER JOIN tbltaxtypes t ON c.TaxCode = t.tax_code
                WHERE c.Store = @storeCode
                  AND c.Code = @customerCode
                LIMIT 1;";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                command.Parameters.AddWithValue("@customerCode", customerCode.Trim());

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Customer was not found for the selected store."
                    });
                }

                string ReadString(string column)
                {
                    var value = reader[column];
                    return value == DBNull.Value
                        ? string.Empty
                        : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                }

                decimal ReadDecimal(string column)
                {
                    var value = reader[column];
                    return value == DBNull.Value
                        ? 0m
                        : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                }

                var customer = new CustomerDetailsDto
                {
                    Code = ReadString("Code"),
                    Description = ReadString("Description"),
                    Store = ReadString("Store"),
                    Balance = ReadDecimal("Balance"),
                    Address01 = ReadString("Address01"),
                    Address02 = ReadString("Address02"),
                    Address03 = ReadString("Address03"),
                    Address04 = ReadString("Address04"),
                    Address05 = ReadString("Address05"),
                    SalesRep = ReadString("SalesRep"),
                    PriceRegime = ReadString("PriceRegime"),
                    CreditLimit = ReadDecimal("CreditLimit"),
                    TaxCode = ReadString("TaxCode"),
                    TaxValue = ReadDecimal("TaxValue")
                };

                return Ok(new { success = true, data = customer });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to load customer {CustomerCode} for store {StoreCode}.",
                    customerCode,
                    storeCode);

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load customer details. Check the API log for details."
                });
            }
        }


        // GET https://localhost:7361/api/customers?storeCode=001&page=1&pageSize=50&search=
        [HttpGet]
        [CompanyOperation("GET", "ERPEditCustomer", "storeCode", "page", "pageSize", "search", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetCustomers(
            [FromQuery] string storeCode,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string search = "",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(storeCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });
            }

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);

            long offset = ((long)page - 1) * pageSize;
            search = search?.Trim() ?? "";

            if (!CanAccessStore(storeCode))
                return StatusCode(403, new { success = false, message = "Access to this company or store is denied." });

            const string whereSql = @"
        FROM tblcustomers c
        WHERE c.Store = @storeCode
          AND (
                @search = ''
                OR c.Code LIKE @searchPattern
                OR c.Description LIKE @searchPattern
                OR COALESCE(c.SalesRep, '') LIKE @searchPattern
          )";

            const string countSql = @"
        SELECT COUNT(*)
        " + whereSql + ";";

            const string dataSql = @"
        SELECT
            c.Code,
            c.Description,
            (
                COALESCE(c.Balance01, 0) +
                COALESCE(c.Balance02, 0) +
                COALESCE(c.Balance03, 0) +
                COALESCE(c.Balance04, 0) +
                COALESCE(c.Balance05, 0) +
                COALESCE(c.Balance06, 0) +
                COALESCE(c.Balance07, 0) +
                COALESCE(c.Balance08, 0) +
                COALESCE(c.Balance09, 0) +
                COALESCE(c.Balance10, 0) +
                COALESCE(c.Balance11, 0) +
                COALESCE(c.Balance12, 0) +
                COALESCE(c.Balance13, 0) +
                COALESCE(c.LastBal01, 0) +
                COALESCE(c.LastBal02, 0) +
                COALESCE(c.LastBal03, 0) +
                COALESCE(c.LastBal04, 0) +
                COALESCE(c.LastBal05, 0) +
                COALESCE(c.LastBal06, 0) +
                COALESCE(c.LastBal07, 0) +
                COALESCE(c.LastBal08, 0) +
                COALESCE(c.LastBal09, 0) +
                COALESCE(c.LastBal10, 0) +
                COALESCE(c.LastBal11, 0) +
                COALESCE(c.LastBal12, 0) +
                COALESCE(c.LastBal13, 0) +
                COALESCE(c.balance, 0)
            ) AS Balance,
            COALESCE(c.Creditlimit, 0) AS CreditLimit,
            COALESCE(c.SalesRep, '') AS SalesRep
        " + whereSql + @"
        ORDER BY c.Description, c.Code
        LIMIT @pageSize OFFSET @offset;";

            try
            {
                var customers = new List<object>();
                long totalRecords;

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

                // First: get total matching customer count.
                await using (var countCommand = new MySqlCommand(countSql, connection))
                {
                    countCommand.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                    countCommand.Parameters.AddWithValue("@search", search);
                    countCommand.Parameters.AddWithValue("@searchPattern", $"%{search}%");

                    var countResult = await countCommand.ExecuteScalarAsync(cancellationToken);

                    totalRecords = Convert.ToInt64(
                        countResult, CultureInfo.InvariantCulture);
                }

                // Second: retrieve only the requested page.
                await using (var command = new MySqlCommand(dataSql, connection))
                {
                    command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                    command.Parameters.AddWithValue("@search", search);
                    command.Parameters.AddWithValue("@searchPattern", $"%{search}%");
                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        customers.Add(new
                        {
                            Code = reader["Code"]?.ToString() ?? "",
                            Description = reader["Description"]?.ToString() ?? "",
                            Balance = reader["Balance"] == DBNull.Value
                                ? 0m
                                : Convert.ToDecimal(
                                    reader["Balance"], CultureInfo.InvariantCulture),
                            CreditLimit = reader["CreditLimit"] == DBNull.Value
                                ? 0m
                                : Convert.ToDecimal(
                                    reader["CreditLimit"], CultureInfo.InvariantCulture),
                            SalesRep = reader["SalesRep"]?.ToString() ?? ""
                        });
                    }
                }

                int totalPages = (int)Math.Ceiling(
                    (double)totalRecords / pageSize);

                return Ok(new
                {
                    success = true,
                    data = customers,
                    pagination = new
                    {
                        page,
                        pageSize,
                        totalRecords,
                        totalPages,
                        hasPreviousPage = page > 1,
                        hasNextPage = page < totalPages
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to load customers for store {StoreCode}.",
                    storeCode);

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load customers. Check the API log for details."
                });
            }
        }



        // GET: api/customers/balances?storeCode=001&customerCode=CUST001
        // Dedicated endpoint for the 13-period customer balance figures.
        [HttpGet("balances")]
        [CompanyOperation("GET", "ERPEditCustomer", "storeCode", "customerCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetCustomerBalances(
            [FromQuery] string storeCode,
            [FromQuery] string customerCode,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(storeCode) ||
                string.IsNullOrWhiteSpace(customerCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code and customer code are required."
                });
            }

            if (!CanAccessStore(storeCode))
                return StatusCode(403, new { success = false, message = "Access to this company or store is denied." });

            try
            {
                var columns = new List<string>();
                for (int i = 1; i <= 13; i++)
                {
                    string n = i.ToString("00", CultureInfo.InvariantCulture);
                    columns.Add($"COALESCE(SalesBal{n}, 0) AS SalesBal{n}");
                    columns.Add($"COALESCE(LastBal{n}, 0) AS LastBal{n}");
                    columns.Add($"COALESCE(LastSalesBal{n}, 0) AS LastSalesBal{n}");
                    columns.Add($"COALESCE(Balance{n}, 0) AS Balance{n}");
                }

                string sql = $@"
                    SELECT {string.Join(", ", columns)}
                    FROM tblcustomers
                    WHERE Store = @storeCode
                      AND Code = @customerCode
                    LIMIT 1;";

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                command.Parameters.AddWithValue("@customerCode", customerCode.Trim());

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Customer was not found for the selected store."
                    });
                }

                decimal ReadAmount(string column)
                {
                    var raw = reader[column];
                    return raw == DBNull.Value
                        ? 0m
                        : Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
                }

                var sales = new decimal[13];
                var lastBalances = new decimal[13];
                var lastSales = new decimal[13];
                var balances = new decimal[13];

                decimal totalSales = 0m;
                decimal totalLastBalances = 0m;
                decimal totalLastSales = 0m;
                decimal totalBalances = 0m;

                for (int i = 1; i <= 13; i++)
                {
                    string n = i.ToString("00", CultureInfo.InvariantCulture);
                    int index = i - 1;

                    sales[index] = ReadAmount($"SalesBal{n}");
                    lastBalances[index] = ReadAmount($"LastBal{n}");
                    lastSales[index] = ReadAmount($"LastSalesBal{n}");
                    balances[index] = ReadAmount($"Balance{n}");

                    totalSales += sales[index];
                    totalLastBalances += lastBalances[index];
                    totalLastSales += lastSales[index];
                    totalBalances += balances[index];
                }

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        sales,
                        lastBalances,
                        lastSales,
                        balances,
                        totalSales,
                        totalLastBalances,
                        totalLastSales,
                        totalBalances
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to load balances for customer {CustomerCode} in store {StoreCode}.",
                    customerCode,
                    storeCode);

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load customer balances. Check the API log for details."
                });
            }
        }

        private bool CanAccessStore(string storeCode)
        {
            return HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope
                && scope.Permissions.TryGetValue("ERPEditCustomer", out var permission)
                && permission == 1
                && scope.Stores.Contains(storeCode.Trim(), StringComparer.Ordinal);
        }

    }

    public sealed class CustomerDetailsDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
        public decimal Balance { get; set; }
        public string Address01 { get; set; } = string.Empty;
        public string Address02 { get; set; } = string.Empty;
        public string Address03 { get; set; } = string.Empty;
        public string Address04 { get; set; } = string.Empty;
        public string Address05 { get; set; } = string.Empty;
        public string SalesRep { get; set; } = string.Empty;
        public string PriceRegime { get; set; } = string.Empty;
        public decimal CreditLimit { get; set; }
        public string TaxCode { get; set; } = string.Empty;
        public decimal TaxValue { get; set; }
    }
}
