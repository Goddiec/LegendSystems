using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace ApexAPI.Controllers.POS
{
    [ApiController]
    [Authorize]
    [Route("api/pos/transactionlist")]
    public class POSTransactionListController : ControllerBase
    {
        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), ct);

        private IActionResult? ValidateAccess(string store, string permission)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue(permission, out var allowed) || allowed != 1)
                return StatusCode(403);
            if (string.IsNullOrWhiteSpace(store) || store.Trim().Length != 3)
                return BadRequest(new { success = false, message = "A valid store is required." });
            if (!CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403);
            return null;
        }

        // GET: api/TransactionList?store=001&till=001&page=1&pageSize=20
        [HttpGet]
        [CompanyOperation("GET", "POSReprintDocument", "store", "till", "page", "pageSize", StoreQuery = "store")]
        public async Task<IActionResult> GetTransactions(
            [FromQuery] string store,
            [FromQuery] string till,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var companyHeaderError = ValidateAccess(store, "POSReprintDocument");
                if (companyHeaderError != null)
                    return companyHeaderError;

                if (string.IsNullOrWhiteSpace(store))
                    return BadRequest(new
                    {
                        success = false,
                        message = "Store is required."
                    });

                if (string.IsNullOrWhiteSpace(till))
                    return BadRequest(new
                    {
                        success = false,
                        message = "Till is required."
                    });

                // Validate pagination
                if (page < 1)
                    page = 1;

                if (pageSize < 1)
                    pageSize = 20;

                // Maximum page size
                if (pageSize > 100)
                    pageSize = 100;

                const int maximumRecords = 200;

                int offset = 0;

                await using var connection = await OpenConnectionAsync(cancellationToken);

                // --------------------------------------------------
                // Get total records (maximum latest 200)
                // --------------------------------------------------

                string countSql = @"
                    SELECT COUNT(*)
                    FROM
                    (
                        SELECT ID
                        FROM tblsalesheader
                        WHERE Store = @Store
                          AND till_num = @Till
                          AND doc_type IN (1, 2, 5, 6)
                        ORDER BY ID DESC
                        LIMIT 200
                    ) AS LatestTransactions;";

                int totalRecords;

                using (var countCommand = new MySqlCommand(countSql, connection))
                {
                    countCommand.Parameters.AddWithValue("@Store", store);
                    countCommand.Parameters.AddWithValue("@Till", till);

                    object? result = await countCommand.ExecuteScalarAsync(
                        cancellationToken);

                    totalRecords = Convert.ToInt32(result);
                }

                int totalPages = (int)Math.Ceiling(
                    (double)totalRecords / pageSize);

                if (totalPages == 0)
                    totalPages = 1;

                if (page > totalPages)
                    page = totalPages;

                offset = (page - 1) * pageSize;

                // --------------------------------------------------
                // Get latest 200 transactions, then paginate
                // --------------------------------------------------

                string sql = @"
                    SELECT
                        ID,
                        DocNumber,
                        Description,
                        Customer,
                        SaleDate,
                        SaleTime,
                        TotalAmount,
                        Till
                    FROM
                    (
                        SELECT
                            ID,
                            doc_number AS DocNumber,
                            doc_desc AS Description,
                            customer AS Customer,
                            sale_date AS SaleDate,
                            sale_time AS SaleTime,
                            total_incl AS TotalAmount,
                            till_num AS Till
                        FROM tblsalesheader
                        WHERE Store = @Store
                          AND till_num = @Till
                          AND doc_type IN (1, 2, 5, 6)
                        ORDER BY ID DESC
                        LIMIT 200
                    ) AS LatestTransactions
                    ORDER BY ID DESC
                    LIMIT @PageSize OFFSET @Offset;";

                var transactions = new List<TransactionListItem>();

                using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@Store", store);
                    command.Parameters.AddWithValue("@Till", till);
                    command.Parameters.AddWithValue("@PageSize", pageSize);
                    command.Parameters.AddWithValue("@Offset", offset);

                    using (var reader = await command.ExecuteReaderAsync(
                        cancellationToken))
                    {
                        while (await reader.ReadAsync(cancellationToken))
                        {
                            transactions.Add(new TransactionListItem
                            {
                                ID = reader.GetInt32("ID"),

                                DocNumber = reader["DocNumber"]?.ToString() ?? "",

                                Description = reader["Description"]?.ToString() ?? "",

                                Customer = reader["Customer"]?.ToString() ?? "",

                                SaleDate = reader["SaleDate"] == DBNull.Value
                                    ? null
                                    : Convert.ToDateTime(reader["SaleDate"]),

                                SaleTime = reader["SaleTime"]?.ToString() ?? "",

                                TotalAmount = reader["TotalAmount"] == DBNull.Value
                                    ? 0
                                    : Convert.ToDecimal(reader["TotalAmount"]),

                                Till = reader["Till"]?.ToString() ?? ""
                            });
                        }
                    }
                }

                return Ok(new
                {
                    success = true,

                    transactions,

                    currentPage = page,

                    pageSize,

                    totalRecords,

                    totalPages,

                    maximumRecords = maximumRecords
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load transactions."
                });
            }
        }

        // GET: api/TransactionList/quotations?store=001&till=001&page=1&pageSize=20
        // Returns only quotations that have not yet been converted into invoices.
        [HttpGet("quotations")]
        [CompanyOperation("GET", "ERPQuotation", "store", "till", "page", "pageSize", StoreQuery = "store")]
        public async Task<IActionResult> GetQuotations(
            [FromQuery] string store,
            [FromQuery] string till,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var companyHeaderError = ValidateAccess(store, "ERPQuotation");
                if (companyHeaderError != null)
                    return companyHeaderError;

                if (string.IsNullOrWhiteSpace(store))
                    return BadRequest(new { success = false, message = "Store is required." });

                if (string.IsNullOrWhiteSpace(till))
                    return BadRequest(new { success = false, message = "Till is required." });

                if (page < 1) page = 1;
                if (pageSize < 1) pageSize = 20;
                if (pageSize > 100) pageSize = 100;

                const int maximumRecords = 200;
                int offset = 0;
                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string countSql = @"
                    SELECT COUNT(*)
                    FROM
                    (
                        SELECT ID
                        FROM tblsalesheader
                        WHERE Store = @Store
                          AND till_num = @Till
                          AND doc_type = 3
                          AND invoice_used = 0
                        ORDER BY ID DESC
                        LIMIT 200
                    ) AS LatestQuotations;";

                int totalRecords;
                using (var countCommand = new MySqlCommand(countSql, connection))
                {
                    countCommand.Parameters.AddWithValue("@Store", store);
                    countCommand.Parameters.AddWithValue("@Till", till);
                    totalRecords = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken));
                }

                int totalPages = Math.Max(1, (int)Math.Ceiling((double)totalRecords / pageSize));
                if (page > totalPages) page = totalPages;
                offset = (page - 1) * pageSize;

                const string sql = @"
                    SELECT
                        ID,
                        doc_number AS DocNumber,
                        doc_desc AS Description,
                        customer AS Customer,
                        sale_date AS SaleDate,
                        sale_time AS SaleTime,
                        total_incl AS TotalAmount,
                        till_num AS Till
                    FROM
                    (
                        SELECT
                            ID,
                            doc_number,
                            doc_desc,
                            customer,
                            sale_date,
                            sale_time,
                            total_incl,
                            till_num
                        FROM tblsalesheader
                        WHERE Store = @Store
                          AND till_num = @Till
                          AND doc_type = 3
                          AND invoice_used = 0
                        ORDER BY ID DESC
                        LIMIT 200
                    ) AS LatestQuotations
                    ORDER BY ID DESC
                    LIMIT @PageSize OFFSET @Offset;";

                var quotations = new List<TransactionListItem>();
                using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@Store", store);
                    command.Parameters.AddWithValue("@Till", till);
                    command.Parameters.AddWithValue("@PageSize", pageSize);
                    command.Parameters.AddWithValue("@Offset", offset);

                    using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        quotations.Add(new TransactionListItem
                        {
                            ID = reader.GetInt32("ID"),
                            DocNumber = reader["DocNumber"]?.ToString() ?? "",
                            Description = reader["Description"]?.ToString() ?? "",
                            Customer = reader["Customer"]?.ToString() ?? "",
                            SaleDate = reader["SaleDate"] == DBNull.Value ? null : Convert.ToDateTime(reader["SaleDate"]),
                            SaleTime = reader["SaleTime"]?.ToString() ?? "",
                            TotalAmount = reader["TotalAmount"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["TotalAmount"]),
                            Till = reader["Till"]?.ToString() ?? ""
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    quotations,
                    currentPage = page,
                    pageSize,
                    totalRecords,
                    totalPages,
                    maximumRecords
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load quotations."
                });
            }
        }


        // GET: api/TransactionList/quotation/{documentNumber}?store=001
        // Only unused quotations can be loaded into the POS.
        [HttpGet("quotation/{documentNumber}")]
        [CompanyOperation("GET", "ERPQuotation", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetQuotation(
            string documentNumber,
            [FromQuery] string store,
            CancellationToken cancellationToken = default)
        {
            var companyHeaderError = ValidateAccess(store, "ERPQuotation");
            if (companyHeaderError != null)
                return companyHeaderError;

            documentNumber = (documentNumber ?? string.Empty).Trim();
            store = (store ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "Quotation number is required." });
            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string headerSql = @"
                    SELECT ID, doc_number AS DocNumber, doc_desc AS Description,
                           doc_type AS DocType, invoice_used AS InvoiceUsed, store AS Store,
                           till_num AS Till, COALESCE(customer, '') AS CustomerCode,
                           COALESCE(sales_code, '') AS SalesCode, sale_date AS SaleDate,
                           sale_time AS SaleTime, COALESCE(total_incl, 0) AS TotalAmount,
                           COALESCE(discount, 0) AS DocumentDiscount,
                           COALESCE(disc_percent, 0) AS DocumentDiscountPercent,
                           COALESCE(reference_1, '') AS Reference
                    FROM tblsalesheader
                    WHERE doc_number = @DocNumber AND store = @Store
                      AND doc_type = 3 AND invoice_used = 0
                    LIMIT 2;";

                object? header = null;
                string customerCode = "";
                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    command.Parameters.AddWithValue("@DocNumber", documentNumber);
                    command.Parameters.AddWithValue("@Store", store);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        customerCode = Convert.ToString(reader["CustomerCode"]) ?? "";
                        header = new
                        {
                            id = Convert.ToInt32(reader["ID"]),
                            docNumber = Convert.ToString(reader["DocNumber"]) ?? documentNumber,
                            description = Convert.ToString(reader["Description"]) ?? "QUOTATION",
                            docType = Convert.ToInt32(reader["DocType"]),
                            invoiceUsed = Convert.ToInt32(reader["InvoiceUsed"]),
                            store = Convert.ToString(reader["Store"]) ?? store,
                            till = Convert.ToString(reader["Till"]) ?? "",
                            customerCode = Convert.ToString(reader["CustomerCode"]) ?? "",
                            salesCode = Convert.ToString(reader["SalesCode"]) ?? "",
                            saleDate = reader["SaleDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["SaleDate"]),
                            saleTime = Convert.ToString(reader["SaleTime"]) ?? "",
                            totalAmount = Convert.ToDecimal(reader["TotalAmount"]),
                            documentDiscount = Convert.ToDecimal(reader["DocumentDiscount"]),
                            documentDiscountPercent = Convert.ToDecimal(reader["DocumentDiscountPercent"]),
                            reference = Convert.ToString(reader["Reference"]) ?? ""
                        };
                        if (await reader.ReadAsync(cancellationToken))
                            return Conflict(new { success = false, message = "Duplicate quotation records found." });
                    }
                }

                if (header == null)
                    return NotFound(new { success = false, message = "This quotation was not found, has already been used, or does not belong to the selected store." });

                const string linesSql = @"
                    SELECT ID, COALESCE(item_code, '') AS ItemCode,
                           COALESCE(description, '') AS Description,
                           COALESCE(quantity, 0) AS Quantity,
                           COALESCE(excl_price, 0) AS ExclPrice,
                           COALESCE(incl_price, 0) AS InclPrice,
                           COALESCE(tax, 0) AS TaxAmount,
                           COALESCE(tax_per, 0) AS TaxPercent,
                           COALESCE(discount, 0) AS LineDiscount,
                           COALESCE(discount_perc, 0) AS DiscountPercent,
                           COALESCE(cost_price, 0) AS CostPrice,
                           COALESCE(unit, 'EA') AS Unit,
                           COALESCE(tax_type, '') AS TaxCode,
                           COALESCE(type, 'I') AS LineType,
                           COALESCE(category, '') AS Category
                    FROM tblsaleslines
                    WHERE doc_number = @DocNumber AND store = @Store AND doc_type = '3'
                      AND COALESCE(customer, '') = @Customer
                    ORDER BY ID;";

                var lines = new List<object>();
                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.AddWithValue("@DocNumber", documentNumber);
                    command.Parameters.AddWithValue("@Store", store);
                    command.Parameters.AddWithValue("@Customer", customerCode);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        lines.Add(new
                        {
                            id = Convert.ToInt32(reader["ID"]),
                            itemCode = Convert.ToString(reader["ItemCode"]) ?? "",
                            description = Convert.ToString(reader["Description"]) ?? "",
                            quantity = Convert.ToDecimal(reader["Quantity"]),
                            exclPrice = Convert.ToDecimal(reader["ExclPrice"]),
                            inclusivePrice = Convert.ToDecimal(reader["InclPrice"]),
                            taxAmount = Convert.ToDecimal(reader["TaxAmount"]),
                            taxPercent = Convert.ToDecimal(reader["TaxPercent"]),
                            lineDiscount = Convert.ToDecimal(reader["LineDiscount"]),
                            discountPercent = Convert.ToDecimal(reader["DiscountPercent"]),
                            costPrice = CompanyAssignedStores.Resolve(HttpContext)!.Permissions.TryGetValue("ERPHideCostPrice", out var hideCost) && hideCost == 1 ? 0m : Convert.ToDecimal(reader["CostPrice"]),
                            unit = Convert.ToString(reader["Unit"]) ?? "EA",
                            taxCode = Convert.ToString(reader["TaxCode"]) ?? "",
                            lineType = Convert.ToString(reader["LineType"]) ?? "I",
                            category = Convert.ToString(reader["Category"]) ?? ""
                        });
                    }
                }

                if (lines.Count == 0)
                    return Conflict(new { success = false, message = "The selected quotation does not contain any lines." });

                return Ok(new { success = true, header, lines });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load the selected quotation."
                });
            }
        }


        // POST: api/TransactionList/quotation/{documentNumber}/mark-used?store=001
        // Called only after the POS invoice save has succeeded.
        [HttpPost("quotation/{documentNumber}/mark-used")]
        public IActionResult MarkQuotationAsUsed(string documentNumber, [FromQuery] string store,
            CancellationToken cancellationToken = default) =>
            StatusCode(403, new { success = false, message = "Quotation conversion must be completed within invoice posting." });

        private async Task<IActionResult> MarkQuotationAsUsedCore(
            string documentNumber,
            [FromQuery] string store,
            CancellationToken cancellationToken = default)
        {
            var companyHeaderError = ValidateAccess(store, "ERPQuotation");
            if (companyHeaderError != null)
                return companyHeaderError;

            documentNumber = (documentNumber ?? string.Empty).Trim();
            store = (store ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "Quotation number is required." });

            if (string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Store is required." });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = @"
                    UPDATE tblsalesheader
                    SET invoice_used = 1
                    WHERE doc_number = @DocNumber
                      AND store = @Store
                      AND doc_type = 3
                      AND invoice_used = 0;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@DocNumber", documentNumber);
                command.Parameters.AddWithValue("@Store", store);

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    return Conflict(new
                    {
                        success = false,
                        message = "The quotation was not found, has already been converted, or does not belong to this store."
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Quotation marked as converted.",
                    documentNumber,
                    invoiceUsed = 1
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to mark quotation as converted."
                });
            }
        }

    }

    // --------------------------------------------------
    // Transaction DTO
    // --------------------------------------------------

    public class TransactionListItem
    {
        public int ID { get; set; }

        public string DocNumber { get; set; } = "";

        public string Description { get; set; } = "";

        public string Customer { get; set; } = "";

        public DateTime? SaleDate { get; set; }

        public string SaleTime { get; set; } = "";

        public decimal TotalAmount { get; set; }

        public string Till { get; set; } = "";
    }
}