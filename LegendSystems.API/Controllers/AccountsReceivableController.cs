using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Linq;
using LegendSystems.API.Authentication;
using System.Threading;
using System.Threading.Tasks;

using LegendSystems.API.Services;

namespace LegendSystems.API.Controllers
{
    public sealed class CustomerInvoiceDto
    {
        public string InvoiceNumber { get; set; } = string.Empty;
        public string CustomerCode { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public DateTime? InvoiceDate { get; set; }
        public DateTime? DueDate { get; set; }
        public decimal InvoiceAmount { get; set; }
        public decimal AmountPaid { get; set; }
        public decimal OutstandingAmount { get; set; }
        public string PaymentStatus { get; set; } = string.Empty;
        public string StoreCode { get; set; } = string.Empty;
        public int DocType { get; set; }
    }

    public sealed class CustomerReceiptDto
    {
        public int JournalID { get; set; }
        public string DocNumber { get; set; } = string.Empty;
        public DateTime? ReceiptDate { get; set; }
        public string CustomerCode { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public decimal ReceiptAmount { get; set; }
        public decimal AllocatedAmount { get; set; }
        public decimal UnallocatedAmount { get; set; }
        public string Store { get; set; } = string.Empty;
    }

    public sealed class ReceiptAllocationDto
    {
        public int ID { get; set; }
        public int JournalID { get; set; }
        public string InvoiceNumber { get; set; } = string.Empty;
        public string CustomerCode { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
        public decimal AllocatedAmount { get; set; }
        public DateTime? AllocationDate { get; set; }
        public string UserID { get; set; } = string.Empty;
    }

    public sealed class AllocateReceiptRequest
    {
        public int JournalID { get; set; }
        public List<ReceiptAllocationLineDto> Allocations { get; set; } = new();
    }

    public sealed class ReceiptAllocationLineDto
    {
        public string InvoiceNumber { get; set; } = string.Empty;
        public decimal AllocatedAmount { get; set; }
    }

    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public sealed class AccountsReceivableController : ControllerBase
    {
        private readonly ILogger<AccountsReceivableController> _logger;

        public AccountsReceivableController(
            ILogger<AccountsReceivableController> logger)
        {
            _logger = logger;
        }

        // GET api/accountsreceivable/invoices
        // Supports server-side search, filters and pagination across the full store history.
        [HttpGet("invoices")]
        [CompanyOperation("GET", "ERPReportsCustomers", "store", "customerCode", "page", "pageSize", "search", "status", "fromDate", "toDate", StoreQuery = "store")]
        public async Task<IActionResult> GetCustomerInvoices(
            [FromQuery] string store,
            [FromQuery] string? customerCode,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string? search = null,
            [FromQuery] string? status = null,
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null,
            CancellationToken cancellationToken = default)
        {
            store = (store ?? string.Empty).Trim();
            customerCode = customerCode?.Trim();
            search = (search ?? string.Empty).Trim();
            status = (status ?? string.Empty).Trim();

            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!HasStore(store)) return StatusCode(403, new { success = false, message = "Assigned store required." });

            if (fromDate.HasValue && toDate.HasValue &&
                fromDate.Value.Date > toDate.Value.Date)
                return BadRequest(new { success = false, message = "From Date cannot be later than To Date." });

            var allowedStatuses = new[] { "", "All", "Open", "Part Paid", "Overdue", "Paid" };
            if (!allowedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase))
                return BadRequest(new { success = false, message = "Invalid invoice status filter." });

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 50);
            int offset = (page - 1) * pageSize;

            if (CurrentScope is null) return Unauthorized();

            // Each invoice is read once. Direct tender payments come from its own header row;
            // allocations are aggregated only for the requested store.
            const string baseSql = TradeBalanceQueries.Receivables;

            const string filteredSql = @"
                SELECT q.*,
                    CASE
                        WHEN q.OutstandingAmount <= 0 THEN 'Paid'
                        WHEN q.AmountPaid > 0 THEN 'Part Paid'
                        WHEN q.DueDate < CURDATE() THEN 'Overdue'
                        ELSE 'Open'
                    END AS PaymentStatus
                FROM (" + baseSql + @") q";

            const string whereSql = @"
                WHERE (@customerCode IS NULL OR z.CustomerCode = @customerCode)
                  AND (
                      @search = '' OR
                      z.InvoiceNumber LIKE @searchLike OR
                      z.Reference LIKE @searchLike OR
                      z.CustomerCode LIKE @searchLike OR
                      z.CustomerName LIKE @searchLike
                  )
                  AND (@fromDate IS NULL OR z.InvoiceDate >= @fromDate)
                  AND (@toDate IS NULL OR z.InvoiceDate < DATE_ADD(@toDate, INTERVAL 1 DAY))
                  AND (@status = '' OR @status = 'All' OR z.PaymentStatus = @status)";

            string countSql = @"
                SELECT COUNT(*)
                FROM (" + filteredSql + @") z " + whereSql + ";";

            string dataSql = @"
                SELECT z.*
                FROM (" + filteredSql + @") z " + whereSql + @"
                ORDER BY z.InvoiceDate DESC, z.InvoiceNumber DESC
                LIMIT @limit OFFSET @offset;";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                long totalCount;
                await using (var countCommand = new MySqlCommand(countSql, connection))
                {
                    countCommand.CommandTimeout = 60;
                    AddInvoiceFilterParameters(countCommand, store, customerCode, search, status, fromDate, toDate);
                    totalCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken));
                }

                var invoices = new List<CustomerInvoiceDto>();
                await using (var command = new MySqlCommand(dataSql, connection))
                {
                    command.CommandTimeout = 60;
                    AddInvoiceFilterParameters(command, store, customerCode, search, status, fromDate, toDate);
                    command.Parameters.AddWithValue("@limit", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        invoices.Add(new CustomerInvoiceDto
                        {
                            InvoiceNumber = ReadString(reader, "InvoiceNumber"),
                            CustomerCode = ReadString(reader, "CustomerCode"),
                            CustomerName = ReadString(reader, "CustomerName"),
                            Reference = ReadString(reader, "Reference"),
                            InvoiceDate = ReadNullableDate(reader, "InvoiceDate"),
                            DueDate = ReadNullableDate(reader, "DueDate"),
                            InvoiceAmount = ReadDecimal(reader, "InvoiceAmount"),
                            AmountPaid = ReadDecimal(reader, "AmountPaid"),
                            OutstandingAmount = ReadDecimal(reader, "OutstandingAmount"),
                            PaymentStatus = ReadString(reader, "PaymentStatus"),
                            StoreCode = ReadString(reader, "StoreCode"),
                            DocType = ReadInt(reader, "DocType")
                        });
                    }
                }

                int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));

                return Ok(new
                {
                    success = true,
                    store,
                    page,
                    pageSize,
                    totalCount,
                    totalPages,
                    count = invoices.Count,
                    data = invoices
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed loading Accounts Receivable invoices for store {Store}.", store);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load customer invoices. Check the API log."
                });
            }
        }

        private static void AddInvoiceFilterParameters(
            MySqlCommand command,
            string store,
            string? customerCode,
            string search,
            string status,
            DateTime? fromDate,
            DateTime? toDate)
        {
            command.Parameters.AddWithValue("@store", store);
            command.Parameters.AddWithValue("@customerCode",
                string.IsNullOrWhiteSpace(customerCode) ? DBNull.Value : customerCode);
            command.Parameters.AddWithValue("@search", search);
            command.Parameters.AddWithValue("@searchLike", "%" + search + "%");
            command.Parameters.AddWithValue("@status", status);
            command.Parameters.AddWithValue("@fromDate",
                fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value);
            command.Parameters.AddWithValue("@toDate",
                toDate.HasValue ? (object)toDate.Value.Date : DBNull.Value);
        }

        // GET api/accountsreceivable/receipts?store=001&customerCode=CUST001
        // Customer identity is validated by matching tbljournals.Account to tblcustomers.Code + Store.
        // Status=0 means posted; Type=2 means Cashbook receipt.
        [HttpGet("receipts")]
        [CompanyOperation("GET", "ERPReportsCustomers", "store", "customerCode", StoreQuery = "store")]
        public async Task<IActionResult> GetPostedReceipts(
            [FromQuery] string store,
            [FromQuery] string? customerCode,
            CancellationToken cancellationToken = default)
        {
            store = (store ?? string.Empty).Trim();
            customerCode = customerCode?.Trim();

            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!HasStore(store)) return StatusCode(403, new { success = false, message = "Assigned store required." });

            if (CurrentScope is null) return Unauthorized();

            const string sql = @"
                SELECT
                    j.ID AS JournalID,
                    COALESCE(j.DocNumber, '') AS DocNumber,
                    j.`Date` AS ReceiptDate,
                    j.Account AS CustomerCode,
                    c.Description AS CustomerName,
                    COALESCE(j.`Reference`, '') AS Reference,
                    COALESCE(j.`Description`, '') AS Description,
                    COALESCE(j.Credit, 0) AS ReceiptAmount,
                    COALESCE(a.AllocatedAmount, 0) AS AllocatedAmount,
                    COALESCE(j.Credit, 0) - COALESCE(a.AllocatedAmount, 0) AS UnallocatedAmount,
                    j.Store
                FROM tbljournals j
                INNER JOIN tblcustomers c
                    ON c.Code = j.Account AND c.Store = j.Store
                LEFT JOIN
                (
                    SELECT JournalID, SUM(AllocatedAmount) AS AllocatedAmount
                    FROM tblreceiptallocations
                    WHERE Store = @store
                    GROUP BY JournalID
                ) a ON a.JournalID = j.ID
                WHERE j.Store = @store
                  AND j.Status = 0
                  AND CAST(j.`Type` AS UNSIGNED) = 2
                  AND COALESCE(j.Credit, 0) > 0
                  AND (@customerCode IS NULL OR j.Account = @customerCode)
                ORDER BY j.`Date` DESC, j.ID DESC;";

            try
            {
                var receipts = new List<CustomerReceiptDto>();
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.CommandTimeout = 60;
                command.Parameters.AddWithValue("@store", store);
                command.Parameters.AddWithValue("@customerCode",
                    string.IsNullOrWhiteSpace(customerCode) ? DBNull.Value : customerCode);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    receipts.Add(new CustomerReceiptDto
                    {
                        JournalID = ReadInt(reader, "JournalID"),
                        DocNumber = ReadString(reader, "DocNumber"),
                        ReceiptDate = ReadNullableDate(reader, "ReceiptDate"),
                        CustomerCode = ReadString(reader, "CustomerCode"),
                        CustomerName = ReadString(reader, "CustomerName"),
                        Reference = ReadString(reader, "Reference"),
                        Description = ReadString(reader, "Description"),
                        ReceiptAmount = ReadDecimal(reader, "ReceiptAmount"),
                        AllocatedAmount = ReadDecimal(reader, "AllocatedAmount"),
                        UnallocatedAmount = ReadDecimal(reader, "UnallocatedAmount"),
                        Store = ReadString(reader, "Store")
                    });
                }

                return Ok(new { success = true, store, count = receipts.Count, data = receipts });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed loading posted customer receipts for store {Store}.", store);
                return StatusCode(500, new { success = false, message = "Unable to load posted customer receipts. Check the API log." });
            }
        }

        // GET api/accountsreceivable/receipts/123/allocations
        [HttpGet("receipts/{journalId:int}/allocations")]
        [CompanyOperation("GET", "ERPReportsCustomers")]
        public async Task<IActionResult> GetReceiptAllocations(
            int journalId,
            CancellationToken cancellationToken = default)
        {
            if (journalId <= 0)
                return BadRequest(new { success = false, message = "A valid receipt JournalID is required." });

            if (CurrentScope is null) return Unauthorized();

            const string sql = @"
                SELECT ID, JournalID, InvoiceNumber, CustomerCode, Store,
                       AllocatedAmount, AllocationDate, COALESCE(UserID, '') AS UserID
                FROM tblreceiptallocations
                WHERE JournalID = @journalId AND Store IN ({stores})
                ORDER BY ID;";

            try
            {
                var rows = new List<ReceiptAllocationDto>();
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.CommandText = sql.Replace("{stores}", AddStoreParameters(command));
                command.Parameters.AddWithValue("@journalId", journalId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    rows.Add(new ReceiptAllocationDto
                    {
                        ID = ReadInt(reader, "ID"),
                        JournalID = ReadInt(reader, "JournalID"),
                        InvoiceNumber = ReadString(reader, "InvoiceNumber"),
                        CustomerCode = ReadString(reader, "CustomerCode"),
                        Store = ReadString(reader, "Store"),
                        AllocatedAmount = ReadDecimal(reader, "AllocatedAmount"),
                        AllocationDate = ReadNullableDate(reader, "AllocationDate"),
                        UserID = ReadString(reader, "UserID")
                    });
                }

                return Ok(new { success = true, journalId, count = rows.Count, data = rows });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed loading allocations for receipt {JournalID}.", journalId);
                return StatusCode(500, new { success = false, message = "Unable to load receipt allocations. Check the API log." });
            }
        }

        // POST api/accountsreceivable/allocate
        // A single receipt can be split across several invoices.
        [HttpPost("allocate")]
        [CompanyOperation("POST", "ERPProcessCashbook", MaxBodyBytes = 65536)]
        public async Task<IActionResult> AllocateReceipt(
            [FromBody] AllocateReceiptRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null || request.JournalID <= 0 ||
                request.Allocations == null || request.Allocations.Count == 0)
                return BadRequest(new { success = false, message = "Receipt and at least one invoice allocation are required." });

            if (request.Allocations.Any(x =>
                    x == null || string.IsNullOrWhiteSpace(x.InvoiceNumber) || x.AllocatedAmount <= 0))
                return BadRequest(new { success = false, message = "Every allocation must have an invoice number and an amount greater than zero." });

            // Combine repeated invoice rows before validating and saving.
            var allocations = request.Allocations
                .GroupBy(x => x.InvoiceNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new ReceiptAllocationLineDto
                {
                    InvoiceNumber = g.Key,
                    AllocatedAmount = g.Sum(x => x.AllocatedAmount)
                })
                .ToList();

            if (CurrentScope is null) return Unauthorized();

            await using var connection = await OpenCompanyAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            try
            {
                string customerCode;
                string store;
                decimal receiptAmount;
                decimal alreadyAllocated;

                const string receiptSql = @"
                    SELECT j.Account, j.Store, COALESCE(j.Credit, 0) AS ReceiptAmount,
                           COALESCE((
                               SELECT SUM(ra.AllocatedAmount)
                               FROM tblreceiptallocations ra
                               WHERE ra.JournalID = j.ID
                           ), 0) AS AlreadyAllocated
                    FROM tbljournals j
                    INNER JOIN tblcustomers c
                        ON c.Code = j.Account AND c.Store = j.Store
                    WHERE j.ID = @journalId
                      AND j.Store IN ({stores})
                      AND j.Status = 0
                      AND CAST(j.`Type` AS UNSIGNED) = 2
                      AND COALESCE(j.Credit, 0) > 0
                    FOR UPDATE;";

                await using (var command = new MySqlCommand(receiptSql, connection, transaction))
                {
                    command.CommandText = receiptSql.Replace("{stores}", AddStoreParameters(command));
                    command.Parameters.AddWithValue("@journalId", request.JournalID);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                    {
                        return NotFound(new { success = false, message = "Posted customer receipt was not found." });
                    }

                    customerCode = ReadString(reader, "Account");
                    store = ReadString(reader, "Store");
                    receiptAmount = ReadDecimal(reader, "ReceiptAmount");
                    alreadyAllocated = ReadDecimal(reader, "AlreadyAllocated");
                }

                decimal requestedTotal = allocations.Sum(x => x.AllocatedAmount);
                decimal receiptAvailable = receiptAmount - alreadyAllocated;

                if (requestedTotal > receiptAvailable)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new
                    {
                        success = false,
                        message = "The allocation exceeds the unallocated receipt balance.",
                        receiptAmount,
                        alreadyAllocated,
                        receiptAvailable,
                        requestedTotal
                    });
                }

                foreach (var allocation in allocations)
                {
                    const string invoiceSql = @"
                        SELECT
                            h.customer AS CustomerCode,
                            h.store AS Store,
                            COALESCE(h.total_incl, 0) AS InvoiceAmount,
                            (
                                COALESCE(h.cash, 0) + COALESCE(h.credit_card, 0) +
                                COALESCE(h.eft, 0) + COALESCE(h.debit_card, 0) +
                                COALESCE(h.cheque, 0) + COALESCE(h.voucher, 0) +
                                COALESCE(h.snap_scan, 0) + COALESCE(h.zapper, 0) +
                                COALESCE(h.extra, 0) + COALESCE(h.offline_card, 0) +
                                COALESCE(h.fnb_qr, 0)
                            ) AS DirectPaid,
                            COALESCE((
                                SELECT SUM(ra.AllocatedAmount)
                                FROM tblreceiptallocations ra
                                WHERE ra.InvoiceNumber = h.doc_number
                                  AND ra.CustomerCode = h.customer
                                  AND ra.Store = h.store
                            ), 0) AS PreviouslyAllocated
                        FROM tblsalesheader h
                        WHERE h.doc_number = @invoiceNumber
                          AND h.customer = @customerCode
                          AND h.store = @store
                          AND h.doc_type IN (1, 2)
                        LIMIT 1
                        FOR UPDATE;";

                    decimal invoiceAmount;
                    decimal directPaid;
                    decimal previouslyAllocated;

                    await using (var command = new MySqlCommand(invoiceSql, connection, transaction))
                    {
                        command.Parameters.AddWithValue("@invoiceNumber", allocation.InvoiceNumber);
                        command.Parameters.AddWithValue("@customerCode", customerCode);
                        command.Parameters.AddWithValue("@store", store);
                        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                        if (!await reader.ReadAsync(cancellationToken))
                        {
                            return BadRequest(new
                            {
                                success = false,
                                message = $"Invoice {allocation.InvoiceNumber} does not belong to this receipt's customer and store."
                            });
                        }

                        invoiceAmount = ReadDecimal(reader, "InvoiceAmount");
                        directPaid = ReadDecimal(reader, "DirectPaid");
                        previouslyAllocated = ReadDecimal(reader, "PreviouslyAllocated");
                    }

                    decimal outstanding = invoiceAmount - directPaid - previouslyAllocated;
                    if (outstanding <= 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return BadRequest(new { success = false, message = $"Invoice {allocation.InvoiceNumber} is already fully paid." });
                    }

                    if (allocation.AllocatedAmount > outstanding)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return BadRequest(new
                        {
                            success = false,
                            message = $"Allocation exceeds the outstanding balance for invoice {allocation.InvoiceNumber}.",
                            invoiceNumber = allocation.InvoiceNumber,
                            outstanding,
                            requestedAmount = allocation.AllocatedAmount
                        });
                    }

                    const string insertSql = @"
                        INSERT INTO tblreceiptallocations
                            (JournalID, InvoiceNumber, CustomerCode, Store,
                             AllocatedAmount, AllocationDate, UserID)
                        VALUES
                            (@journalId, @invoiceNumber, @customerCode, @store,
                             @allocatedAmount, CURDATE(), @userId);";

                    await using var insert = new MySqlCommand(insertSql, connection, transaction);
                    insert.Parameters.AddWithValue("@journalId", request.JournalID);
                    insert.Parameters.AddWithValue("@invoiceNumber", allocation.InvoiceNumber);
                    insert.Parameters.AddWithValue("@customerCode", customerCode);
                    insert.Parameters.AddWithValue("@store", store);
                    insert.Parameters.AddWithValue("@allocatedAmount", allocation.AllocatedAmount);
                    insert.Parameters.AddWithValue("@userId", GetCurrentUser());
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    message = "Receipt allocated successfully.",
                    journalId = request.JournalID,
                    customerCode,
                    store,
                    totalAllocated = requestedTotal,
                    remainingUnallocated = receiptAvailable - requestedTotal
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Failed allocating receipt {JournalID}.", request.JournalID);
                return StatusCode(500, new { success = false, message = "Unable to allocate receipt. No allocations were committed. Check the API log." });
            }
        }

        // DELETE api/accountsreceivable/allocations/123
        [HttpDelete("allocations/{id:int}")]
        [CompanyOperation("DELETE", "ERPProcessCashbook")]
        public async Task<IActionResult> ReverseAllocation(
            int id,
            CancellationToken cancellationToken = default)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid allocation ID is required." });

            if (CurrentScope is null) return Unauthorized();

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                const string sql = "DELETE FROM tblreceiptallocations WHERE ID = @id AND Store IN ({stores});";
                await using var command = new MySqlCommand(sql, connection);
                command.CommandText = sql.Replace("{stores}", AddStoreParameters(command));
                command.Parameters.AddWithValue("@id", id);
                int affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                    return NotFound(new { success = false, message = "Receipt allocation was not found." });

                return Ok(new { success = true, message = "Receipt allocation reversed successfully.", allocationId = id });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed reversing receipt allocation {AllocationID}.", id);
                return StatusCode(500, new { success = false, message = "Unable to reverse receipt allocation. Check the API log." });
            }
        }

        private CompanyScope? CurrentScope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private bool HasStore(string store) => CurrentScope is { } scope &&
            scope.Stores.Contains(store, StringComparer.Ordinal);

        private string GetCurrentUser() => CurrentScope?.Username ??
            throw new InvalidOperationException("A central company session is required.");

        private string AddStoreParameters(MySqlCommand command)
        {
            var stores = CurrentScope?.Stores ?? Array.Empty<string>();
            if (stores.Count == 0) return "NULL";
            var names = new List<string>();
            for (int i = 0; i < stores.Count; i++)
            {
                string name = "@allowedStore" + i;
                command.Parameters.AddWithValue(name, stores[i]);
                names.Add(name);
            }
            return string.Join(",", names);
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? string.Empty
                : Convert.ToString(reader.GetValue(ordinal))?.Trim() ?? string.Empty;
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal));
        }

        private static int ReadInt(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal));
        }

        private static DateTime? ReadNullableDate(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : Convert.ToDateTime(reader.GetValue(ordinal));
        }
    }
}
