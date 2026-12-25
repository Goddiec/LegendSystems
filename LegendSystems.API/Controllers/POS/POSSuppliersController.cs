using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/suppliers")]
    [Authorize]
    public sealed class POSSuppliersController : ControllerBase
    {
        private readonly ILogger<POSSuppliersController> _logger;

        public POSSuppliersController(
            ILogger<POSSuppliersController> logger)
        {
            _logger = logger;
        }

        // GET api/suppliers?storeCode=001&page=1&pageSize=50&search=
        [HttpGet]
        [CompanyOperation("GET", "ERPEditSupplier", "storeCode", "page", "pageSize", "search", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetSuppliers(
            [FromQuery] string storeCode,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string? search = null,
            CancellationToken cancellationToken = default)
        {
            if (!CanAccessStore(storeCode))
                return StatusCode(403, new { success = false, message = "Access to this company or store is denied." });

            if (string.IsNullOrWhiteSpace(storeCode))
            {
                return BadRequest(new { success = false, message = "Store code is required." });
            }

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            search = search?.Trim();

            const string balanceExpression = "COALESCE(s.Balance01, 0) + COALESCE(s.Balance02, 0) + COALESCE(s.Balance03, 0) + COALESCE(s.Balance04, 0) + COALESCE(s.Balance05, 0) + COALESCE(s.Balance06, 0) + COALESCE(s.Balance07, 0) + COALESCE(s.Balance08, 0) + COALESCE(s.Balance09, 0) + COALESCE(s.Balance10, 0) + COALESCE(s.Balance11, 0) + COALESCE(s.Balance12, 0) + COALESCE(s.Balance13, 0) + COALESCE(s.LastBalance01, 0) + COALESCE(s.LastBalance02, 0) + COALESCE(s.LastBalance03, 0) + COALESCE(s.LastBalance04, 0) + COALESCE(s.LastBalance05, 0) + COALESCE(s.LastBalance06, 0) + COALESCE(s.LastBalance07, 0) + COALESCE(s.LastBalance08, 0) + COALESCE(s.LastBalance09, 0) + COALESCE(s.LastBalance10, 0) + COALESCE(s.LastBalance11, 0) + COALESCE(s.LastBalance12, 0) + COALESCE(s.LastBalance13, 0) + COALESCE(s.Balance, 0)";

            const string fromWhere = @"
                FROM tblsuppliers s
                LEFT JOIN tblsuppliercategories c ON s.Category = c.sup_cat_code
                WHERE s.Store = @storeCode
                  AND (
                    @search = '' OR
                    s.Code LIKE @searchLike OR
                    s.Description LIKE @searchLike OR
                    c.sup_cat_description LIKE @searchLike
                  )";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                long totalRecords;
                await using (var countCommand = new MySqlCommand(
                    "SELECT COUNT(*) " + fromWhere, connection))
                {
                    AddSearchParameters(countCommand, storeCode, search);
                    totalRecords = Convert.ToInt64(
                        await countCommand.ExecuteScalarAsync(cancellationToken));
                }

                var offset = (long)(page - 1) * pageSize;
                var sql = $@"
                    SELECT
                        s.Code AS Code,
                        s.Description AS Description,
                        {balanceExpression} AS Balance,
                        COALESCE(s.CreditLimit, 0) AS CreditLimit,
                        COALESCE(c.sup_cat_description, '') AS Category,
                        COALESCE(s.Address1, '') AS Address1,
                        COALESCE(s.Address2, '') AS Address2,
                        COALESCE(s.Address3, '') AS Address3,
                        COALESCE(s.Address4, '') AS Address4,
                        COALESCE(s.Address5, '') AS Address5
                    {fromWhere}
                    ORDER BY s.Code
                    LIMIT @pageSize OFFSET @offset;";

                var data = new List<object>();

                await using (var command = new MySqlCommand(sql, connection))
                {
                    AddSearchParameters(command, storeCode, search);
                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        data.Add(new
                        {
                            code = ReadString(reader, "Code"),
                            description = ReadString(reader, "Description"),
                            balance = ReadDecimal(reader, "Balance"),
                            creditLimit = ReadDecimal(reader, "CreditLimit"),
                            category = ReadString(reader, "Category"),
                            address1 = ReadString(reader, "Address1"),
                            address2 = ReadString(reader, "Address2"),
                            address3 = ReadString(reader, "Address3"),
                            address4 = ReadString(reader, "Address4"),
                            address5 = ReadString(reader, "Address5")
                        });
                    }
                }

                var totalPages = totalRecords == 0
                    ? 0
                    : (int)Math.Ceiling(totalRecords / (double)pageSize);

                return Ok(new
                {
                    success = true,
                    data,
                    pagination = new
                    {
                        page,
                        pageSize,
                        totalRecords,
                        totalPages
                    }
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499, new { success = false, message = "The request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load suppliers for store {StoreCode}.", storeCode);
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading suppliers."
                });
            }
        }


        // GET api/suppliers/balances?storeCode=001&supplierCode=SUP001
        // Returns the supplier's 13-period balances and purchase totals.
        [HttpGet("balances")]
        [CompanyOperation("GET", "ERPEditSupplier", "storeCode", "supplierCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetSupplierBalances(
            [FromQuery] string storeCode,
            [FromQuery] string supplierCode,
            CancellationToken cancellationToken = default)
        {
            if (!CanAccessStore(storeCode))
                return StatusCode(403, new { success = false, message = "Access to this company or store is denied." });

            if (string.IsNullOrWhiteSpace(storeCode) ||
                string.IsNullOrWhiteSpace(supplierCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code and supplier code are required."
                });
            }

            try
            {
                var columns = new List<string>();
                for (int i = 1; i <= 13; i++)
                {
                    string n = i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    columns.Add($"COALESCE(`Balance{n}`, 0) AS `Balance{n}`");
                    columns.Add($"COALESCE(`LastBalance{n}`, 0) AS `LastBalance{n}`");
                    columns.Add($"COALESCE(`PurchBal{n}`, 0) AS `PurchBal{n}`");
                    columns.Add($"COALESCE(`LastPurchBal{n}`, 0) AS `LastPurchBal{n}`");
                }

                string sql = $@"
                    SELECT {string.Join(", ", columns)}
                    FROM `tblsuppliers`
                    WHERE `Store` = @storeCode
                      AND `Code` = @supplierCode
                    ORDER BY `ID` DESC
                    LIMIT 1;";

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                command.Parameters.AddWithValue("@supplierCode", supplierCode.Trim());

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Supplier was not found for the selected store."
                    });
                }

                decimal ReadAmount(string column)
                {
                    int ordinal = reader.GetOrdinal(column);
                    return reader.IsDBNull(ordinal)
                        ? 0m
                        : Convert.ToDecimal(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
                }

                var thisYearBalances = new decimal[13];
                var lastYearBalances = new decimal[13];
                var thisYearPurchases = new decimal[13];
                var lastYearPurchases = new decimal[13];

                decimal totalThisYearBalances = 0m;
                decimal totalLastYearBalances = 0m;
                decimal totalThisYearPurchases = 0m;
                decimal totalLastYearPurchases = 0m;

                for (int i = 1; i <= 13; i++)
                {
                    string n = i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    int index = i - 1;

                    thisYearBalances[index] = ReadAmount($"Balance{n}");
                    lastYearBalances[index] = ReadAmount($"LastBalance{n}");
                    thisYearPurchases[index] = ReadAmount($"PurchBal{n}");
                    lastYearPurchases[index] = ReadAmount($"LastPurchBal{n}");

                    totalThisYearBalances += thisYearBalances[index];
                    totalLastYearBalances += lastYearBalances[index];
                    totalThisYearPurchases += thisYearPurchases[index];
                    totalLastYearPurchases += lastYearPurchases[index];
                }

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        thisYearBalances,
                        lastYearBalances,
                        thisYearPurchases,
                        lastYearPurchases,
                        totalThisYearBalances,
                        totalLastYearBalances,
                        totalThisYearPurchases,
                        totalLastYearPurchases
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Unable to load balances for supplier {SupplierCode} in store {StoreCode}.",
                    supplierCode, storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load supplier balances. Check the API log for details."
                });
            }
        }


        private static void AddSearchParameters(
            MySqlCommand command,
            string storeCode,
            string? search)
        {
            var term = search ?? string.Empty;
            command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
            command.Parameters.AddWithValue("@search", term);
            command.Parameters.AddWithValue("@searchLike", $"%{term}%");
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? string.Empty
                : Convert.ToString(reader.GetValue(ordinal))?.Trim() ?? string.Empty;
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? 0m
                : Convert.ToDecimal(reader.GetValue(ordinal));
        }


        private bool CanAccessStore(string? storeCode)
        {
            return HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope
                && scope.Permissions.TryGetValue("ERPEditSupplier", out var permission)
                && permission == 1
                && !string.IsNullOrWhiteSpace(storeCode)
                && storeCode.Trim().Length == 3
                && scope.Stores.Contains(storeCode.Trim(), StringComparer.Ordinal);
        }
    }
}
