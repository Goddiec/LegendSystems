using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using LegendSystems.API.Services;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/accountspayable")]
    [Authorize]
    public class AccountsPayableController : ControllerBase
    {
        private readonly ILogger<AccountsPayableController> _logger;

        public AccountsPayableController(
            ILogger<AccountsPayableController> logger)
        {
            _logger = logger;
        }

        // ------------------------------------------------------------
        // Shared helpers
        // ------------------------------------------------------------

        private CompanyScope? CurrentScope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private string GetUsername() => CurrentScope?.Username ?? "";

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private IActionResult? ValidateStore(ref string store)
        {
            store = (store ?? "").Trim();
            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A valid three-character store code is required." });
            if (CurrentScope is not { } scope || !scope.Stores.Contains(store, StringComparer.Ordinal))
                return StatusCode(403, new { success = false, message = "Assigned store required." });
            return null;
        }

        private IActionResult? ValidateDateRange(DateTime? fromDate, DateTime? toDate)
        {
            if (fromDate.HasValue && toDate.HasValue &&
                fromDate.Value.Date > toDate.Value.Date)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "From Date cannot be later than To Date."
                });
            }

            return null;
        }

        private static void AddInvoiceQueryParameters(
            MySqlCommand command,
            string store,
            DateTime? fromDate,
            DateTime? toDate,
            string search,
            string supplier,
            string status)
        {
            command.Parameters.AddWithValue("@store", store);
            command.Parameters.AddWithValue("@fromDate",
                fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value);
            command.Parameters.AddWithValue("@toDate",
                toDate.HasValue ? (object)toDate.Value.Date : DBNull.Value);
            command.Parameters.AddWithValue("@search", search);
            command.Parameters.AddWithValue("@searchLike", "%" + search + "%");
            command.Parameters.AddWithValue("@supplier", supplier);
            command.Parameters.AddWithValue("@status", status);
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? ""
                : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? "";
        }

        private static int ReadInt(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? 0
                : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static long ReadLong(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? 0L
                : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? 0m
                : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static DateTime? ReadDate(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? (DateTime?)null
                : Convert.ToDateTime(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private bool IsAuthenticatedUsernameAvailable(out string username)
        {
            username = GetUsername();
            return !string.IsNullOrWhiteSpace(username);
        }

        // ------------------------------------------------------------
        // GET supplier invoices
        // One invoice is one group: original invoice row + payment rows.
        // Payment rows have invoice_amount = 0 and admount_paid = payment.
        // ------------------------------------------------------------

        [HttpGet("supplier-invoices")]
        [CompanyOperation("GET", "ERPReportsSuppliers", "store", "fromDate", "toDate", "page", "pageSize", "search", "supplier", "status", StoreQuery = "store")]
        public async Task<IActionResult> GetSupplierInvoices(
            [FromQuery] string store,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string search = "",
            [FromQuery] string supplier = "",
            [FromQuery] string status = "",
            CancellationToken cancellationToken = default)
        {
            if (!IsAuthenticatedUsernameAvailable(out string username))
                return Unauthorized(new
                {
                    success = false,
                    message = "The authenticated username could not be determined from the login token."
                });

            IActionResult? storeError = ValidateStore(ref store);
            if (storeError != null) return storeError;

            IActionResult? dateError = ValidateDateRange(fromDate, toDate);
            if (dateError != null) return dateError;

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            int offset = (page - 1) * pageSize;

            search = (search ?? "").Trim();
            supplier = (supplier ?? "").Trim();
            status = (status ?? "").Trim();

            if (!string.IsNullOrEmpty(status) &&
                !status.Equals("Open", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("Overdue", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("Paid", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { success = false, message = "Invalid invoice status filter." });
            }

            // Important: the date filter is applied to the original invoice date,
            // but payment rows remain included in SUM(admount_paid).
            const string groupedSql = TradeBalanceQueries.Payables;

            string filteredSql = @"
                SELECT groupedInvoices.*,
                       GREATEST(
                           COALESCE(groupedInvoices.invoiceAmount, 0) -
                           COALESCE(groupedInvoices.amountPaid, 0), 0
                       ) AS outstanding
                FROM (" + groupedSql + @") AS groupedInvoices
                WHERE (@supplier = '' OR groupedInvoices.supplierName = @supplier)
                  AND (
                    @status = '' OR
                    (@status = 'Paid' AND
                        GREATEST(COALESCE(groupedInvoices.invoiceAmount, 0) -
                                 COALESCE(groupedInvoices.amountPaid, 0), 0) <= 0) OR
                    (@status = 'Overdue' AND
                        GREATEST(COALESCE(groupedInvoices.invoiceAmount, 0) -
                                 COALESCE(groupedInvoices.amountPaid, 0), 0) > 0 AND
                        groupedInvoices.dueDate < CURDATE()) OR
                    (@status = 'Open' AND
                        GREATEST(COALESCE(groupedInvoices.invoiceAmount, 0) -
                                 COALESCE(groupedInvoices.amountPaid, 0), 0) > 0 AND
                        (groupedInvoices.dueDate IS NULL OR groupedInvoices.dueDate >= CURDATE()))
                  )";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                string summarySql = @"
                    SELECT
                        COUNT(*) AS totalCount,
                        COALESCE(SUM(outstanding), 0) AS totalOutstanding,
                        COALESCE(SUM(CASE WHEN outstanding > 0 AND dueDate < CURDATE()
                                          THEN outstanding ELSE 0 END), 0) AS overdueAmount,
                        COALESCE(SUM(CASE WHEN outstanding > 0 AND
                                          MONTH(dueDate) = MONTH(CURDATE()) AND
                                          YEAR(dueDate) = YEAR(CURDATE())
                                          THEN outstanding ELSE 0 END), 0) AS dueThisMonth,
                        COUNT(DISTINCT CASE WHEN outstanding > 0 THEN supplierCode END) AS suppliersWithBalances
                    FROM (" + filteredSql + @") AS filteredInvoices";

                int totalCount;
                decimal totalOutstanding, overdueAmount, dueThisMonth;
                int suppliersWithBalances;

                await using (var command = new MySqlCommand(summarySql, connection))
                {
                    AddInvoiceQueryParameters(command, store, fromDate, toDate, search, supplier, status);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    await reader.ReadAsync(cancellationToken);
                    totalCount = ReadInt(reader, "totalCount");
                    totalOutstanding = ReadDecimal(reader, "totalOutstanding");
                    overdueAmount = ReadDecimal(reader, "overdueAmount");
                    dueThisMonth = ReadDecimal(reader, "dueThisMonth");
                    suppliersWithBalances = ReadInt(reader, "suppliersWithBalances");
                }

                string dataSql = filteredSql + @"
                    ORDER BY invoiceDate DESC, id DESC
                    LIMIT @pageSize OFFSET @offset";

                var invoices = new List<object>();
                await using (var command = new MySqlCommand(dataSql, connection))
                {
                    AddInvoiceQueryParameters(command, store, fromDate, toDate, search, supplier, status);
                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        DateTime? invoiceDate = ReadDate(reader, "invoiceDate");
                        DateTime? dueDate = ReadDate(reader, "dueDate");
                        DateTime? salesDate = ReadDate(reader, "salesDate");
                        decimal invoiceAmount = ReadDecimal(reader, "invoiceAmount");
                        decimal amountPaid = ReadDecimal(reader, "amountPaid");
                        decimal outstanding = ReadDecimal(reader, "outstanding");

                        string invoiceStatus = outstanding <= 0m
                            ? "Paid"
                            : dueDate.HasValue && dueDate.Value.Date < DateTime.Today
                                ? "Overdue"
                                : "Open";

                        invoices.Add(new
                        {
                            id = ReadLong(reader, "id"),
                            supplierCode = ReadString(reader, "supplierCode"),
                            supplierName = ReadString(reader, "supplierName"),
                            invoiceNumber = ReadString(reader, "invoiceNumber"),
                            reference = ReadString(reader, "reference"),
                            invoiceDate = invoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            dueDate = dueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            salesDate = salesDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            invoiceAmount,
                            amountPaid,
                            outstanding,
                            status = invoiceStatus,
                            username = ReadString(reader, "username")
                        });
                    }
                }

                const string supplierOptionsSql = @"
                    SELECT a.supplier_code AS supplierCode,
                           MAX(s.Description) AS supplierName
                    FROM tblaccounttspayable AS a
                    LEFT JOIN
                    (
                        SELECT Code, MAX(Description) AS Description
                        FROM tblsuppliers
                        WHERE Store = @store
                        GROUP BY Code
                    ) AS s ON s.Code = a.supplier_code
                    WHERE a.Store = @store
                      AND COALESCE(a.invoice_amount, 0) > 0
                      AND (@fromDate IS NULL OR a.invoice_date >= @fromDate)
                      AND (@toDate IS NULL OR a.invoice_date < DATE_ADD(@toDate, INTERVAL 1 DAY))
                    GROUP BY a.supplier_code
                    ORDER BY supplierName";

                var supplierOptions = new List<object>();
                await using (var command = new MySqlCommand(supplierOptionsSql, connection))
                {
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@fromDate",
                        fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value);
                    command.Parameters.AddWithValue("@toDate",
                        toDate.HasValue ? (object)toDate.Value.Date : DBNull.Value);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        supplierOptions.Add(new
                        {
                            supplierCode = ReadString(reader, "supplierCode"),
                            supplierName = ReadString(reader, "supplierName")
                        });
                    }
                }

                int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
                return Ok(new
                {
                    success = true,
                    store,
                    fromDate = fromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    toDate = toDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    page,
                    pageSize,
                    totalCount,
                    totalPages,
                    count = invoices.Count,
                    summary = new
                    {
                        totalOutstanding,
                        overdueAmount,
                        dueThisMonth,
                        suppliersWithBalances
                    },
                    suppliers = supplierOptions,
                    data = invoices
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to load supplier invoices for store {Store}, user {Username}.",
                    store, username);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load supplier invoices."
                });
            }
        }

        // ------------------------------------------------------------
        // GET supplier age analysis
        // First aggregate each invoice and all its payment rows, then age
        // the remaining balance. This avoids showing old unpaid balances.
        // ------------------------------------------------------------

        [HttpGet("supplier-age-analysis")]
        [CompanyOperation("GET", "ERPReportsSuppliers", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetSupplierAgeAnalysis(
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (!IsAuthenticatedUsernameAvailable(out string username))
                return Unauthorized(new
                {
                    success = false,
                    message = "The authenticated username could not be determined from the login token."
                });

            IActionResult? storeError = ValidateStore(ref store);
            if (storeError != null) return storeError;

            const string sql = @"
                SELECT
                    invoices.supplierCode,
                    MAX(s.Description) AS supplierName,
                    SUM(CASE WHEN invoices.dueDate >= CURDATE()
                             THEN invoices.outstanding ELSE 0 END) AS currentAmount,
                    SUM(CASE WHEN DATEDIFF(CURDATE(), invoices.dueDate) BETWEEN 1 AND 30
                             THEN invoices.outstanding ELSE 0 END) AS days30,
                    SUM(CASE WHEN DATEDIFF(CURDATE(), invoices.dueDate) BETWEEN 31 AND 60
                             THEN invoices.outstanding ELSE 0 END) AS days60,
                    SUM(CASE WHEN DATEDIFF(CURDATE(), invoices.dueDate) BETWEEN 61 AND 90
                             THEN invoices.outstanding ELSE 0 END) AS days90,
                    SUM(CASE WHEN DATEDIFF(CURDATE(), invoices.dueDate) > 90
                             THEN invoices.outstanding ELSE 0 END) AS days90Plus,
                    SUM(invoices.outstanding) AS totalOutstanding
                FROM
                (
                    SELECT
                        a.supplier_code AS supplierCode,
                        a.invoice_number AS invoiceNumber,
                        MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.due_date END) AS dueDate,
                        GREATEST(
                            MAX(COALESCE(a.invoice_amount, 0)) -
                            SUM(CASE
                                WHEN EXISTS (
                                    SELECT 1
                                    FROM tblapprovalrequest ar
                                    WHERE ar.RequestType = 'SUPPLIER_PAYMENT'
                                      AND ar.SourceModule = 'Accounts Payable'
                                      AND ar.SourceRecordId = a.ID
                                      AND ar.Store = a.Store
                                      AND ar.Status <> 'Approved'
                                ) THEN 0
                                ELSE COALESCE(a.admount_paid, 0)
                            END), 0
                        ) AS outstanding
                    FROM tblaccounttspayable a
                    WHERE a.Store = @store
                    GROUP BY a.Store, a.supplier_code, a.invoice_number
                ) AS invoices
                LEFT JOIN
                (
                    SELECT Code, MAX(Description) AS Description
                    FROM tblsuppliers
                    WHERE Store = @store
                    GROUP BY Code
                ) AS s ON s.Code = invoices.supplierCode
                WHERE invoices.dueDate IS NOT NULL
                  AND invoices.outstanding > 0
                GROUP BY invoices.supplierCode
                ORDER BY totalOutstanding DESC;";

            try
            {
                var rows = new List<object>();
                decimal totalCurrent = 0m;
                decimal totalDays30 = 0m;
                decimal totalDays60 = 0m;
                decimal totalDays90 = 0m;
                decimal totalDays90Plus = 0m;
                decimal totalOutstanding = 0m;

                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@store", store);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    decimal current = ReadDecimal(reader, "currentAmount");
                    decimal days30 = ReadDecimal(reader, "days30");
                    decimal days60 = ReadDecimal(reader, "days60");
                    decimal days90 = ReadDecimal(reader, "days90");
                    decimal days90Plus = ReadDecimal(reader, "days90Plus");
                    decimal supplierOutstanding = ReadDecimal(reader, "totalOutstanding");

                    totalCurrent += current;
                    totalDays30 += days30;
                    totalDays60 += days60;
                    totalDays90 += days90;
                    totalDays90Plus += days90Plus;
                    totalOutstanding += supplierOutstanding;

                    rows.Add(new
                    {
                        supplierCode = ReadString(reader, "supplierCode"),
                        supplierName = ReadString(reader, "supplierName"),
                        current,
                        days30,
                        days60,
                        days90,
                        days90Plus,
                        totalOutstanding = supplierOutstanding
                    });
                }

                return Ok(new
                {
                    success = true,
                    store,
                    count = rows.Count,
                    summary = new
                    {
                        current = totalCurrent,
                        days30 = totalDays30,
                        days60 = totalDays60,
                        days90 = totalDays90,
                        days90Plus = totalDays90Plus,
                        totalOutstanding
                    },
                    data = rows
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to load supplier age analysis for store {Store}, user {Username}.",
                    store, username);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load supplier age analysis."
                });
            }
        }

        // ------------------------------------------------------------
        // GET outstanding invoices for one supplier
        // ------------------------------------------------------------

        [HttpGet("suppliers/{supplierCode}/outstanding-invoices")]
        [CompanyOperation("GET", "ERPReportsSuppliers", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetOutstandingSupplierInvoices(
            [FromRoute] string supplierCode,
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (!IsAuthenticatedUsernameAvailable(out _))
                return Unauthorized(new { success = false, message = "Please sign in again." });

            IActionResult? storeError = ValidateStore(ref store);
            if (storeError != null) return storeError;

            supplierCode = (supplierCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(supplierCode))
                return BadRequest(new { success = false, message = "Supplier code is required." });

            const string sql = @"
                SELECT
                    MIN(a.ID) AS invoiceId,
                    a.supplier_code AS supplierCode,
                    MAX(s.Description) AS supplierName,
                    a.invoice_number AS invoiceNumber,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.reference END) AS reference,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.invoice_date END) AS invoiceDate,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.due_date END) AS dueDate,
                    MAX(COALESCE(a.invoice_amount, 0)) AS invoiceAmount,
                    SUM(CASE
                        WHEN EXISTS (
                            SELECT 1
                            FROM tblapprovalrequest ar
                            WHERE ar.RequestType = 'SUPPLIER_PAYMENT'
                              AND ar.SourceModule = 'Accounts Payable'
                              AND ar.SourceRecordId = a.ID
                              AND ar.Store = a.Store
                              AND ar.Status <> 'Approved'
                        ) THEN 0
                        ELSE COALESCE(a.admount_paid, 0)
                    END) AS amountPaid,
                    GREATEST(
                        MAX(COALESCE(a.invoice_amount, 0)) -
                        SUM(CASE
                            WHEN EXISTS (
                                SELECT 1
                                FROM tblapprovalrequest ar
                                WHERE ar.RequestType = 'SUPPLIER_PAYMENT'
                                  AND ar.SourceModule = 'Accounts Payable'
                                  AND ar.SourceRecordId = a.ID
                                  AND ar.Store = a.Store
                                  AND ar.Status <> 'Approved'
                            ) THEN 0
                            ELSE COALESCE(a.admount_paid, 0)
                        END), 0
                    ) AS outstanding
                FROM tblaccounttspayable a
                LEFT JOIN
                (
                    SELECT Code, MAX(Description) AS Description
                    FROM tblsuppliers
                    WHERE Store = @store
                    GROUP BY Code
                ) AS s ON s.Code = a.supplier_code
                WHERE a.Store = @store
                  AND a.supplier_code = @supplierCode
                GROUP BY a.Store, a.supplier_code, a.invoice_number
                HAVING MAX(COALESCE(a.invoice_amount, 0)) >
                       SUM(CASE
                            WHEN EXISTS (
                                SELECT 1
                                FROM tblapprovalrequest ar
                                WHERE ar.RequestType = 'SUPPLIER_PAYMENT'
                                  AND ar.SourceModule = 'Accounts Payable'
                                  AND ar.SourceRecordId = a.ID
                                  AND ar.Store = a.Store
                                  AND ar.Status <> 'Approved'
                            ) THEN 0
                            ELSE COALESCE(a.admount_paid, 0)
                       END)
                ORDER BY MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.due_date END),
                         MIN(a.ID);";

            try
            {
                var rows = new List<object>();
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@store", store);
                command.Parameters.AddWithValue("@supplierCode", supplierCode);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    DateTime? invoiceDate = ReadDate(reader, "invoiceDate");
                    DateTime? dueDate = ReadDate(reader, "dueDate");

                    rows.Add(new
                    {
                        invoiceId = ReadLong(reader, "invoiceId"),
                        supplierCode = ReadString(reader, "supplierCode"),
                        supplierName = ReadString(reader, "supplierName"),
                        invoiceNumber = ReadString(reader, "invoiceNumber"),
                        reference = ReadString(reader, "reference"),
                        invoiceDate = invoiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        dueDate = dueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        invoiceAmount = ReadDecimal(reader, "invoiceAmount"),
                        amountPaid = ReadDecimal(reader, "amountPaid"),
                        outstanding = ReadDecimal(reader, "outstanding")
                    });
                }

                return Ok(new { success = true, store, supplierCode, data = rows });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to load outstanding invoices for supplier {SupplierCode}, store {Store}.",
                    supplierCode, store);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load outstanding supplier invoices."
                });
            }
        }

        // ------------------------------------------------------------
        // POST supplier invoice
        // ------------------------------------------------------------

        public sealed class AddSupplierInvoiceRequest
        {
            public string Store { get; set; } = "";
            public string SupplierCode { get; set; } = "";
            public string InvoiceNumber { get; set; } = "";
            public string? Reference { get; set; }
            public DateTime InvoiceDate { get; set; }
            public DateTime DueDate { get; set; }
            public decimal InvoiceAmount { get; set; }
            public decimal AmountPaid { get; set; }
        }

        [HttpPost("supplier-invoices")]
        [CompanyOperation("POST", "ERPSupplierInvoice", MaxBodyBytes = 65536)]
        public async Task<IActionResult> AddSupplierInvoice(
            [FromBody] AddSupplierInvoiceRequest request,
            CancellationToken cancellationToken)
        {
            if (!IsAuthenticatedUsernameAvailable(out string username))
                return Unauthorized(new
                {
                    success = false,
                    message = "The authenticated username could not be determined from the login token."
                });

            if (request == null)
                return BadRequest(new { success = false, message = "Request body is required." });

            string store = request.Store ?? "";
            IActionResult? storeError = ValidateStore(ref store);
            if (storeError != null) return storeError;

            string supplierCode = (request.SupplierCode ?? "").Trim();
            string invoiceNumber = (request.InvoiceNumber ?? "").Trim();
            string reference = (request.Reference ?? "").Trim();

            if (string.IsNullOrWhiteSpace(supplierCode))
                return BadRequest(new { success = false, message = "Please select a supplier." });
            if (string.IsNullOrWhiteSpace(invoiceNumber))
                return BadRequest(new { success = false, message = "Invoice number is required." });
            if (request.InvoiceDate == default)
                return BadRequest(new { success = false, message = "Invoice date is required." });
            if (request.DueDate == default)
                return BadRequest(new { success = false, message = "Due date is required." });
            if (request.InvoiceAmount <= 0m)
                return BadRequest(new { success = false, message = "Invoice amount must be greater than zero." });
            if (request.AmountPaid < 0m)
                return BadRequest(new { success = false, message = "Amount paid cannot be negative." });
            if (request.AmountPaid > request.InvoiceAmount)
                return BadRequest(new { success = false, message = "Amount paid cannot exceed invoice amount." });

            DateTime invoiceDate = request.InvoiceDate.Date;
            DateTime dueDate = request.DueDate.Date;
            if (dueDate <= invoiceDate)
                dueDate = invoiceDate.AddDays(30);

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string supplierSql = @"
                    SELECT COUNT(*)
                    FROM tblsuppliers
                    WHERE Store = @store AND Code = @supplierCode;";

                await using (var command = new MySqlCommand(supplierSql, connection))
                {
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@supplierCode", supplierCode);
                    int exists = Convert.ToInt32(
                        await command.ExecuteScalarAsync(cancellationToken),
                        CultureInfo.InvariantCulture);

                    if (exists == 0)
                        return BadRequest(new
                        {
                            success = false,
                            message = "The selected supplier was not found for this store."
                        });
                }

                const string duplicateSql = @"
                    SELECT COUNT(*)
                    FROM tblaccounttspayable
                    WHERE Store = @store
                      AND supplier_code = @supplierCode
                      AND invoice_number = @invoiceNumber
                      AND COALESCE(invoice_amount, 0) > 0;";

                await using (var command = new MySqlCommand(duplicateSql, connection))
                {
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@supplierCode", supplierCode);
                    command.Parameters.AddWithValue("@invoiceNumber", invoiceNumber);

                    int duplicateCount = Convert.ToInt32(
                        await command.ExecuteScalarAsync(cancellationToken),
                        CultureInfo.InvariantCulture);

                    if (duplicateCount > 0)
                        return Conflict(new
                        {
                            success = false,
                            message = "An invoice with this number has already been captured for this supplier and store."
                        });
                }

                // This is a payment-allocation row, not a second supplier invoice.
                // Keep invoice_date and due_date NULL: the original invoice row
                // retains the invoice dates used by the AP balance and age analysis.
                // sales_date records the actual payment date for payment history.
                const string insertSql = @"
                    INSERT INTO tblaccounttspayable
                    (
                        supplier_code, invoice_number, reference,
                        invoice_date, due_date, sales_date,
                        invoice_amount, admount_paid, username, store
                    )
                    VALUES
                    (
                        @supplierCode, @invoiceNumber, @reference,
                        @invoiceDate, @dueDate, @salesDate,
                        @invoiceAmount, @amountPaid, @username, @store
                    );
                    SELECT LAST_INSERT_ID();";

                await using var insertCommand = new MySqlCommand(insertSql, connection);
                insertCommand.Parameters.AddWithValue("@supplierCode", supplierCode);
                insertCommand.Parameters.AddWithValue("@invoiceNumber", invoiceNumber);
                insertCommand.Parameters.AddWithValue("@reference",
                    string.IsNullOrWhiteSpace(reference) ? DBNull.Value : reference);
                insertCommand.Parameters.AddWithValue("@invoiceDate", invoiceDate);
                insertCommand.Parameters.AddWithValue("@dueDate", dueDate);
                insertCommand.Parameters.AddWithValue("@salesDate", DateTime.Today);
                insertCommand.Parameters.AddWithValue("@invoiceAmount", request.InvoiceAmount);
                insertCommand.Parameters.AddWithValue("@amountPaid", request.AmountPaid);
                insertCommand.Parameters.AddWithValue("@username", username);
                insertCommand.Parameters.AddWithValue("@store", store);

                object? result = await insertCommand.ExecuteScalarAsync(cancellationToken);
                long invoiceId = Convert.ToInt64(result, CultureInfo.InvariantCulture);

                return Ok(new
                {
                    success = true,
                    message = "Supplier invoice saved successfully.",
                    invoiceId,
                    store,
                    supplierCode,
                    invoiceNumber,
                    invoiceDate = invoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    dueDate = dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    salesDate = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    invoiceAmount = request.InvoiceAmount,
                    amountPaid = request.AmountPaid,
                    username
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to save supplier invoice {InvoiceNumber} for supplier {SupplierCode}, store {Store}, user {Username}.",
                    invoiceNumber, supplierCode, store, username);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to save supplier invoice."
                });
            }
        }

        // ------------------------------------------------------------
        // POST record supplier payment
        // Payment is a new row in tblaccounttspayable.
        // invoice_amount = 0 identifies payment rows.
        // admount_paid = this payment amount.
        // ------------------------------------------------------------

        public sealed class SupplierPaymentRequest
        {
            public string Store { get; set; } = "";
            public long InvoiceId { get; set; }
            public decimal AmountPaid { get; set; }
            public DateTime PaymentDate { get; set; }
            public string CashbookAccount { get; set; } = "";
        }

        [HttpPost("supplier-payments")]
        [CompanyOperation("POST", "ERPProcessCashbook", MaxBodyBytes = 65536)]
        public async Task<IActionResult> RecordSupplierPayment(
            [FromBody] SupplierPaymentRequest request,
            CancellationToken cancellationToken)
        {
            if (!IsAuthenticatedUsernameAvailable(out string username))
                return Unauthorized(new { success = false, message = "Please sign in again." });

            if (request == null)
                return BadRequest(new { success = false, message = "Request body is required." });

            string store = request.Store ?? "";
            IActionResult? storeError = ValidateStore(ref store);
            if (storeError != null) return storeError;

            if (request.InvoiceId <= 0)
                return BadRequest(new { success = false, message = "A valid invoice must be selected." });
            if (request.AmountPaid <= 0m)
                return BadRequest(new { success = false, message = "Payment amount must be greater than zero." });
            if (request.PaymentDate == default)
                return BadRequest(new { success = false, message = "Payment date is required." });
            if (string.IsNullOrWhiteSpace(request.CashbookAccount))
                return BadRequest(new { success = false, message = "Select a cashbook ledger account." });

            DateTime paymentDate = request.PaymentDate.Date;
            string cashbookAccount = new string(request.CashbookAccount
                .Where(char.IsLetterOrDigit).ToArray());
            if (string.IsNullOrWhiteSpace(cashbookAccount))
                return BadRequest(new { success = false, message = "Cashbook ledger account is invalid." });

            await using var connection = await OpenCompanyAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            try
            {
                // Enforce the current financial-year date range on the server as well
                // as in the browser: PeriodStart01This through PeriodEnd13This.
                const string periodSql = @"
                    SELECT PeriodStart01This, PeriodEnd13This
                    FROM tblledgerparameters
                    ORDER BY ID
                    LIMIT 1;";
                DateTime periodStart;
                DateTime periodEnd;
                await using (var periodCommand = new MySqlCommand(periodSql, connection, transaction))
                {
                    await using var periodReader = await periodCommand.ExecuteReaderAsync(cancellationToken);
                    if (!await periodReader.ReadAsync(cancellationToken) ||
                        periodReader.IsDBNull(0) || periodReader.IsDBNull(1))
                        return BadRequest(new
                        {
                            success = false,
                            message = "Current financial-year dates are not configured."
                        });

                    periodStart = periodReader.GetDateTime(0).Date;
                    periodEnd = periodReader.GetDateTime(1).Date;
                }

                if (paymentDate < periodStart || paymentDate > periodEnd)
                    return BadRequest(new
                    {
                        success = false,
                        message = $"Payment date must fall between {periodStart:yyyy-MM-dd} and {periodEnd:yyyy-MM-dd}."
                    });

                // Confirm the selected ledger is a cashbook account (Category B60)
                // belonging to the selected store.
                const string cashbookSql = @"
                    SELECT Number
                    FROM tblledger
                    WHERE Category = 'B60'
                      AND Store = @store
                      AND REPLACE(REPLACE(REPLACE(TRIM(Number), '/', ''), '-', ''), ' ', '') = @cashbookAccount
                    LIMIT 1;";
                bool validCashbookAccount;
                await using (var cashbookCommand = new MySqlCommand(cashbookSql, connection, transaction))
                {
                    cashbookCommand.Parameters.AddWithValue("@store", store);
                    cashbookCommand.Parameters.AddWithValue("@cashbookAccount", cashbookAccount);
                    object? ledgerResult = await cashbookCommand.ExecuteScalarAsync(cancellationToken);
                    validCashbookAccount = ledgerResult != null && ledgerResult != DBNull.Value;
                }

                if (!validCashbookAccount)
                    return BadRequest(new
                    {
                        success = false,
                        message = "The selected cashbook ledger account does not belong to this store."
                    });

                // Lock the original invoice row. All payments for this invoice use
                // the same lock, preventing simultaneous overpayment.
                const string invoiceSql = @"
                    SELECT supplier_code, invoice_number, reference
                    FROM tblaccounttspayable
                    WHERE ID = @invoiceId
                      AND Store = @store
                      AND COALESCE(invoice_amount, 0) > 0
                    FOR UPDATE;";

                string supplierCode;
                string invoiceNumber;
                string reference;

                await using (var command = new MySqlCommand(invoiceSql, connection, transaction))
                {
                    command.Parameters.AddWithValue("@invoiceId", request.InvoiceId);
                    command.Parameters.AddWithValue("@store", store);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        return NotFound(new
                        {
                            success = false,
                            message = "The selected supplier invoice was not found for this store."
                        });

                    supplierCode = ReadString(reader, "supplier_code");
                    invoiceNumber = ReadString(reader, "invoice_number");
                    reference = ReadString(reader, "reference");
                }

                const string balanceSql = @"
                    SELECT
                        MAX(COALESCE(invoice_amount, 0)) AS invoiceAmount,
                        SUM(COALESCE(admount_paid, 0)) AS amountPaid
                    FROM tblaccounttspayable
                    WHERE Store = @store
                      AND supplier_code = @supplierCode
                      AND invoice_number = @invoiceNumber;";

                decimal invoiceAmount;
                decimal alreadyPaid;

                await using (var command = new MySqlCommand(balanceSql, connection, transaction))
                {
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@supplierCode", supplierCode);
                    command.Parameters.AddWithValue("@invoiceNumber", invoiceNumber);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    await reader.ReadAsync(cancellationToken);
                    invoiceAmount = ReadDecimal(reader, "invoiceAmount");
                    alreadyPaid = ReadDecimal(reader, "amountPaid");
                }

                decimal outstanding = invoiceAmount - alreadyPaid;
                if (outstanding <= 0m)
                    return BadRequest(new
                    {
                        success = false,
                        message = "This invoice is already fully paid."
                    });

                if (request.AmountPaid > outstanding)
                    return BadRequest(new
                    {
                        success = false,
                        message = "Payment cannot exceed the outstanding balance.",
                        outstanding
                    });

                const string insertSql = @"
                    INSERT INTO tblaccounttspayable
                    (
                        supplier_code, invoice_number, reference,
                        invoice_date, due_date, sales_date,
                        invoice_amount, admount_paid, username, store
                    )
                    VALUES
                    (
                        @supplierCode, @invoiceNumber, @reference,
                        NULL, NULL, @paymentDate,
                        0, @amountPaid, @username, @store
                    );
                    SELECT LAST_INSERT_ID();";

                long paymentId;
                await using (var command = new MySqlCommand(insertSql, connection, transaction))
                {
                    command.Parameters.AddWithValue("@supplierCode", supplierCode);
                    command.Parameters.AddWithValue("@invoiceNumber", invoiceNumber);
                    command.Parameters.AddWithValue("@reference",
                        string.IsNullOrWhiteSpace(reference) ? DBNull.Value : reference);
                    command.Parameters.AddWithValue("@paymentDate", paymentDate);
                    command.Parameters.AddWithValue("@amountPaid", request.AmountPaid);
                    command.Parameters.AddWithValue("@username", username);
                    command.Parameters.AddWithValue("@store", store);

                    object? result = await command.ExecuteScalarAsync(cancellationToken);
                    paymentId = Convert.ToInt64(result, CultureInfo.InvariantCulture);
                }

                // Create the pending Cashbook payment batch in tbljournals.
                // The batch document-number format follows the Cashbook controller.
                string docNumber = "CB" + DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);

                const string journalSql = @"
                    INSERT INTO tbljournals
                        (DocNumber, `Date`, Account, `Reference`, `Description`, Debit, Credit,
                         Contra, Store, `Type`, GCS, TaxType, Discount, UserID,
                         CashbookAccount, DateCaptured, Status)
                    VALUES
                        (@docNumber, @date, @account, @reference, @description, 0.00, @credit,
                         @contra, @store, @type, @gcs, @taxType, @discount, @userID,
                         @cashbookAccount, CURDATE(), 50);";

                await using (var journalCommand = new MySqlCommand(journalSql, connection, transaction))
                {
                    journalCommand.Parameters.Add("@docNumber", MySqlDbType.VarChar).Value = docNumber;
                    journalCommand.Parameters.Add("@date", MySqlDbType.Date).Value = paymentDate;
                    journalCommand.Parameters.Add("@account", MySqlDbType.VarChar).Value = supplierCode;
                    journalCommand.Parameters.Add("@reference", MySqlDbType.VarChar).Value =
                        string.IsNullOrWhiteSpace(reference) ? (object)DBNull.Value : reference;
                    journalCommand.Parameters.Add("@description", MySqlDbType.VarChar).Value =
                        supplierCode + " - SUPPLIER PAYMENT";
                    journalCommand.Parameters.Add("@credit", MySqlDbType.Decimal).Value = request.AmountPaid;
                    journalCommand.Parameters.Add("@contra", MySqlDbType.VarChar).Value = cashbookAccount;
                    journalCommand.Parameters.Add("@store", MySqlDbType.VarChar).Value = store;
                    journalCommand.Parameters.Add("@type", MySqlDbType.VarChar).Value = "1";
                    journalCommand.Parameters.Add("@gcs", MySqlDbType.VarChar).Value = "S";
                    journalCommand.Parameters.Add("@taxType", MySqlDbType.VarChar).Value = "002";
                    journalCommand.Parameters.Add("@discount", MySqlDbType.Decimal).Value = 0m;
                    journalCommand.Parameters.Add("@userID", MySqlDbType.VarChar).Value = username;
                    journalCommand.Parameters.Add("@cashbookAccount", MySqlDbType.VarChar).Value = cashbookAccount;
                    await journalCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                // Resolve the configured approval route for supplier payments.
                // A payment must not be submitted without at least one active approver rule.
                const string rulesSql = @"
                    SELECT StepNo, StepName, ApproverType, ApproverUserId,
                           ApproverRole, RequiredApprovals
                    FROM tblapprovalrule
                    WHERE RequestType = 'SUPPLIER_PAYMENT'
                      AND IsActive = 1
                      AND (Store IS NULL OR Store = @store)
                      AND (MinimumAmount IS NULL OR @amount >= MinimumAmount)
                      AND (MaximumAmount IS NULL OR @amount <= MaximumAmount)
                      AND (EffectiveFrom IS NULL OR EffectiveFrom <= @paymentDate)
                      AND (EffectiveTo IS NULL OR EffectiveTo >= @paymentDate)
                    ORDER BY StepNo, ID;";

                var approvalRules = new List<(int StepNo, string StepName, string ApproverType,
                    string ApproverUserId, string ApproverRole, int RequiredApprovals)>();
                await using (var rulesCommand = new MySqlCommand(rulesSql, connection, transaction))
                {
                    rulesCommand.Parameters.AddWithValue("@store", store);
                    rulesCommand.Parameters.AddWithValue("@amount", request.AmountPaid);
                    rulesCommand.Parameters.AddWithValue("@paymentDate", paymentDate);
                    await using var rulesReader = await rulesCommand.ExecuteReaderAsync(cancellationToken);
                    while (await rulesReader.ReadAsync(cancellationToken))
                    {
                        approvalRules.Add((
                            Convert.ToInt32(rulesReader["StepNo"], CultureInfo.InvariantCulture),
                            ReadString(rulesReader, "StepName"),
                            ReadString(rulesReader, "ApproverType"),
                            ReadString(rulesReader, "ApproverUserId"),
                            ReadString(rulesReader, "ApproverRole"),
                            Math.Max(1, Convert.ToInt32(rulesReader["RequiredApprovals"], CultureInfo.InvariantCulture))));
                    }
                }

                if (approvalRules.Count == 0)
                    return BadRequest(new
                    {
                        success = false,
                        message = "No active approval rule is configured for supplier payments for this store and amount. Configure a SUPPLIER_PAYMENT rule before submitting payments."
                    });

                string requestNumber = "APR" + DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
                var firstRule = approvalRules[0];
                const string approvalRequestSql = @"
                    INSERT INTO tblapprovalrequest
                    (RequestNumber, RequestType, SourceModule, SourceTable, SourceRecordId,
                     SourceDocumentNumber, Store, RequestedBy, RequestTitle, RequestDescription,
                     Amount, CurrencyCode, Priority, Status, CurrentStepNo,
                     CurrentApproverUserId, CurrentApproverRole, SubmittedAt,
                     CreatedBy, UpdatedBy)
                    VALUES
                    (@requestNumber, 'SUPPLIER_PAYMENT', 'Accounts Payable',
                     'tblaccounttspayable', @paymentId, @docNumber, @store, @username,
                     @title, @description, @amount, 'ZAR', 'Normal', 'Pending',
                     @stepNo, @approverUserId, @approverRole, NOW(), @username, @username);
                    SELECT LAST_INSERT_ID();";

                long approvalRequestId;
                await using (var approvalCommand = new MySqlCommand(approvalRequestSql, connection, transaction))
                {
                    approvalCommand.Parameters.AddWithValue("@requestNumber", requestNumber);
                    approvalCommand.Parameters.AddWithValue("@paymentId", paymentId);
                    approvalCommand.Parameters.AddWithValue("@docNumber", docNumber);
                    approvalCommand.Parameters.AddWithValue("@store", store);
                    approvalCommand.Parameters.AddWithValue("@username", username);
                    approvalCommand.Parameters.AddWithValue("@title", "Supplier payment - " + supplierCode);
                    approvalCommand.Parameters.AddWithValue("@description",
                        "Supplier " + supplierCode + ", invoice " + invoiceNumber +
                        ", cashbook batch " + docNumber + ", cashbook account " + cashbookAccount);
                    approvalCommand.Parameters.AddWithValue("@amount", request.AmountPaid);
                    approvalCommand.Parameters.AddWithValue("@stepNo", firstRule.StepNo);
                    approvalCommand.Parameters.AddWithValue("@approverUserId",
                        string.IsNullOrWhiteSpace(firstRule.ApproverUserId) ? (object)DBNull.Value : firstRule.ApproverUserId);
                    approvalCommand.Parameters.AddWithValue("@approverRole",
                        string.IsNullOrWhiteSpace(firstRule.ApproverRole) ? (object)DBNull.Value : firstRule.ApproverRole);
                    approvalRequestId = Convert.ToInt64(
                        await approvalCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
                }

                const string stepSql = @"
                    INSERT INTO tblapprovalstep
                    (ApprovalRequestId, StepNo, StepName, ApproverType, ApproverUserId,
                     ApproverRole, AssignedAt, Decision, IsMandatory, MinimumApprovals)
                    VALUES
                    (@requestId, @stepNo, @stepName, @approverType, @approverUserId,
                     @approverRole, NOW(), @decision, 1, @minimumApprovals);";
                foreach (var rule in approvalRules)
                {
                    await using var stepCommand = new MySqlCommand(stepSql, connection, transaction);
                    stepCommand.Parameters.AddWithValue("@requestId", approvalRequestId);
                    stepCommand.Parameters.AddWithValue("@stepNo", rule.StepNo);
                    stepCommand.Parameters.AddWithValue("@stepName", rule.StepName);
                    stepCommand.Parameters.AddWithValue("@approverType", rule.ApproverType);
                    stepCommand.Parameters.AddWithValue("@approverUserId",
                        string.IsNullOrWhiteSpace(rule.ApproverUserId) ? (object)DBNull.Value : rule.ApproverUserId);
                    stepCommand.Parameters.AddWithValue("@approverRole",
                        string.IsNullOrWhiteSpace(rule.ApproverRole) ? (object)DBNull.Value : rule.ApproverRole);
                    stepCommand.Parameters.AddWithValue("@decision", rule.StepNo == firstRule.StepNo ? "Pending" : "Waiting");
                    stepCommand.Parameters.AddWithValue("@minimumApprovals", rule.RequiredApprovals);
                    await stepCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                const string historySql = @"
                    INSERT INTO tblapprovalhistory
                    (ApprovalRequestId, ActionType, FromStatus, ToStatus, ActionBy, Comment)
                    VALUES (@requestId, 'Submitted', 'Draft', 'Pending', @username,
                            'Supplier payment submitted for approval. Cashbook journal remains at status 50.');";
                await using (var historyCommand = new MySqlCommand(historySql, connection, transaction))
                {
                    historyCommand.Parameters.AddWithValue("@requestId", approvalRequestId);
                    historyCommand.Parameters.AddWithValue("@username", username);
                    await historyCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                // AP payment + journal (status 50) + approval request + routing steps
                // are committed together. Unapproved payments are excluded from balances.
                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Supplier payment submitted for approval. The Cashbook journal remains at status 50 until approval.",
                    paymentId,
                    docNumber,
                    approvalRequestId,
                    requestNumber,
                    approvalStatus = "Pending",
                    cashbookStatus = 50,
                    invoiceId = request.InvoiceId,
                    store,
                    supplierCode,
                    invoiceNumber,
                    paymentDate = paymentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    cashbookAccount,
                    amountPaid = request.AmountPaid,
                    newAmountPaid = alreadyPaid,
                    outstanding = outstanding
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex,
                    "Failed to record supplier payment for invoice {InvoiceId}, store {Store}, user {Username}.",
                    request.InvoiceId, store, username);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to record supplier payment."
                });
            }
        }

        // ------------------------------------------------------------
        // GET supplier payment history
        // Only payment rows are returned. Original invoice rows are excluded.
        // ------------------------------------------------------------

        [HttpGet("supplier-payments")]
        [CompanyOperation("GET", "ERPReportsSuppliers", "store", "fromDate", "toDate", "page", "pageSize", StoreQuery = "store")]
        public async Task<IActionResult> GetSupplierPayments(
            [FromQuery] string store,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            CancellationToken cancellationToken = default)
        {
            if (!IsAuthenticatedUsernameAvailable(out string username))
                return Unauthorized(new
                {
                    success = false,
                    message = "The authenticated username could not be determined from the login token."
                });

            IActionResult? storeError = ValidateStore(ref store);
            if (storeError != null) return storeError;

            IActionResult? dateError = ValidateDateRange(fromDate, toDate);
            if (dateError != null) return dateError;

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            int offset = (page - 1) * pageSize;

            const string whereSql = @"
                FROM tblaccounttspayable AS a
                LEFT JOIN
                (
                    SELECT Code, MAX(Description) AS Description
                    FROM tblsuppliers
                    WHERE Store = @store
                    GROUP BY Code
                ) AS s ON s.Code = a.supplier_code
                WHERE a.Store = @store
                  AND COALESCE(a.invoice_amount, 0) = 0
                  AND COALESCE(a.admount_paid, 0) > 0
                  AND a.sales_date IS NOT NULL
                  AND (@fromDate IS NULL OR a.sales_date >= @fromDate)
                  AND (@toDate IS NULL OR a.sales_date < DATE_ADD(@toDate, INTERVAL 1 DAY))";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                int totalCount;
                decimal totalAmountPaid;

                string summarySql = @"
                    SELECT COUNT(*) AS totalCount,
                           COALESCE(SUM(a.admount_paid), 0) AS totalAmountPaid
                    " + whereSql;

                await using (var command = new MySqlCommand(summarySql, connection))
                {
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@fromDate",
                        fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value);
                    command.Parameters.AddWithValue("@toDate",
                        toDate.HasValue ? (object)toDate.Value.Date : DBNull.Value);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    await reader.ReadAsync(cancellationToken);
                    totalCount = ReadInt(reader, "totalCount");
                    totalAmountPaid = ReadDecimal(reader, "totalAmountPaid");
                }

                string dataSql = @"
                    SELECT
                        a.ID AS paymentId,
                        a.sales_date AS paymentDay,
                        a.supplier_code AS supplier,
                        COALESCE(s.Description, a.supplier_code) AS supplierName,
                        a.reference AS reference,
                        a.invoice_number AS invoiceNumber,
                        a.admount_paid AS amountPaid,
                        a.username AS username
                    " + whereSql + @"
                    ORDER BY a.sales_date DESC, a.ID DESC
                    LIMIT @pageSize OFFSET @offset";

                var rows = new List<object>();
                await using (var command = new MySqlCommand(dataSql, connection))
                {
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@fromDate",
                        fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value);
                    command.Parameters.AddWithValue("@toDate",
                        toDate.HasValue ? (object)toDate.Value.Date : DBNull.Value);
                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        DateTime? paymentDay = ReadDate(reader, "paymentDay");

                        rows.Add(new
                        {
                            paymentId = ReadLong(reader, "paymentId"),
                            paymentDay = paymentDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            supplier = ReadString(reader, "supplier"),
                            supplierName = ReadString(reader, "supplierName"),
                            reference = ReadString(reader, "reference"),
                            invoiceNumber = ReadString(reader, "invoiceNumber"),
                            amountPaid = ReadDecimal(reader, "amountPaid"),
                            username = ReadString(reader, "username")
                        });
                    }
                }

                int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
                return Ok(new
                {
                    success = true,
                    store,
                    fromDate = fromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    toDate = toDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    page,
                    pageSize,
                    totalCount,
                    totalPages,
                    count = rows.Count,
                    summary = new { totalAmountPaid },
                    data = rows
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to load supplier payment history for store {Store}, user {Username}.",
                    store, username);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load supplier payments."
                });
            }
        }
    }
}
