using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/account-payment")]
    [Authorize]
    public sealed class POSAccountPaymentController : ControllerBase
    {
        private readonly ILogger<POSAccountPaymentController> _logger;

        public POSAccountPaymentController(ILogger<POSAccountPaymentController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? CurrentScope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private IActionResult AccessDenied() => StatusCode(403, new
        {
            success = false,
            message = "A valid company session and authorised store are required."
        });

        /// <summary>
        /// Returns the latest 10 Tax Invoices and Credit Notes for a customer.
        /// Reads tblsalesheader only; no allocations or ledger records are involved.
        /// GET api/account-payment/customer/{customerCode}/transactions
        /// </summary>
        [HttpGet("customer/{customerCode}/transactions")]
        [CompanyOperation("GET", "ERPPOS")]
        public async Task<IActionResult> GetCustomerTransactions(
            [FromRoute] string customerCode,
            CancellationToken cancellationToken)
        {
            customerCode = (customerCode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(customerCode))
                return BadRequest(new { success = false, message = "A customer code is required." });

            var scope = CurrentScope;
            if (scope is null || scope.Stores.Count == 0 ||
                !scope.Permissions.TryGetValue("ERPPOS", out var posPermission) || posPermission != 1)
                return AccessDenied();

            var storeParameters = scope.Stores.Select((_, i) => "@allowedStore" + i).ToArray();

            string sql = $@"
                SELECT
                    doc_number AS documentNumber,
                    doc_type AS documentType,
                    sale_date AS documentDate,
                    total_incl AS documentTotal
                FROM tblsalesheader
                WHERE customer = @customerCode
                  AND doc_type IN (1, 2)
                  AND store IN ({string.Join(",", storeParameters)})
                ORDER BY sale_date DESC, doc_number DESC
                LIMIT 10;";

            try
            {
                var transactions = new List<object>();
                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@customerCode", customerCode);
                for (int i = 0; i < storeParameters.Length; i++)
                    command.Parameters.AddWithValue(storeParameters[i], scope.Stores[i]);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var documentType = Convert.ToInt32(reader["documentType"]);
                    transactions.Add(new
                    {
                        documentNumber = reader["documentNumber"] == DBNull.Value ? string.Empty : Convert.ToString(reader["documentNumber"]),
                        documentType,
                        documentTypeName = documentType == 1 ? "Tax Invoice" : "Credit Note",
                        documentDate = reader["documentDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["documentDate"]),
                        documentTotal = reader["documentTotal"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["documentTotal"])
                    });
                }

                return Ok(new
                {
                    success = true,
                    customerCode,
                    count = transactions.Count,
                    transactions
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load recent sales transactions for customer {CustomerCode}.", customerCode);
                return StatusCode(500, new { success = false, message = "Unable to load the customer's recent transactions." });
            }
        }

        /// <summary>
        /// Creates the Receipt transaction header only.
        /// Does not create sales lines, ledger transactions, or invoice allocations.
        /// POST api/account-payment/receipt
        /// </summary>
        [HttpPost("receipt")]
        [CompanyOperation("POST", "ERPPOS", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreateReceiptHeader(
            [FromBody] CreateReceiptHeaderRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "A receipt payload is required." });

            request.DocumentNumber = (request.DocumentNumber ?? string.Empty).Trim();
            request.StoreCode = (request.StoreCode ?? string.Empty).Trim();
            request.TillNumber = (request.TillNumber ?? string.Empty).Trim();
            request.CustomerCode = (request.CustomerCode ?? string.Empty).Trim();
            request.SalesCode = (request.SalesCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(request.DocumentNumber))
                return BadRequest(new { success = false, message = "A receipt document number is required." });

            if (request.StoreCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });

            if (string.IsNullOrWhiteSpace(request.CustomerCode))
                return BadRequest(new { success = false, message = "A customer code is required." });

            if (request.TotalAmount <= 0)
                return BadRequest(new { success = false, message = "The receipt amount must be greater than zero." });

            if (request.TotalTender < 0 || request.Cash < 0 || request.CreditCard < 0 ||
                request.Eft < 0 || request.DebitCard < 0 || request.Cheque < 0 ||
                request.Voucher < 0 || request.Account < 0 || request.SnapScan < 0 ||
                request.Zapper < 0 || request.Extra < 0 || request.OfflineCard < 0 || request.FnbQr < 0)
            {
                return BadRequest(new { success = false, message = "Receipt payment values cannot be negative." });
            }

            var scope = CurrentScope;
            if (scope is null || !scope.Stores.Contains(request.StoreCode, StringComparer.Ordinal) ||
                !scope.Permissions.TryGetValue("ERPPOS", out var posPermission) || posPermission != 1)
                return AccessDenied();

            var now = DateTime.Now;
            var saleDate = request.SaleDate?.Date ?? now.Date;
            var saleTime = request.SaleTime ?? now.TimeOfDay;
            var userId = scope.Username;
            if (string.IsNullOrWhiteSpace(userId)) return AccessDenied();

            const string sql = @"
                INSERT INTO tblsalesheader
                (
                    doc_number,
                    till_num,
                    user_id,
                    shift_num,
                    doc_type,
                    doc_desc,
                    sale_date,
                    sale_time,
                    total_incl,
                    disc_percent,
                    discount,
                    total_tax,
                    change_amnt,
                    customer,
                    sales_code,
                    total_tender,
                    cash,
                    credit_card,
                    eft,
                    debit_card,
                    cheque,
                    voucher,
                    account,
                    snap_scan,
                    zapper,
                    extra,
                    offline_card,
                    fnb_qr,
                    round_variance,
                    store,
                    delivery_1,
                    delivery_2,
                    delivery_3,
                    delivery_4,
                    delivery_5,
                    contact_name,
                    customer_VAT_reg,
                    total_cost,
                    supplier_num,
                    reference_1,
                    reference_2,
                    printed,
                    status,
                    items_total
                )
                VALUES
                (
                    @docNumber,
                    @tillNumber,
                    @userId,
                    @shiftNumber,
                    6,
                    'Receipt',
                    @saleDate,
                    @saleTime,
                    @totalAmount,
                    0,
                    0,
                    @totalTax,
                    @changeAmount,
                    @customerCode,
                    @salesCode,
                    @totalTender,
                    @cash,
                    @creditCard,
                    @eft,
                    @debitCard,
                    @cheque,
                    @voucher,
                    @account,
                    @snapScan,
                    @zapper,
                    @extra,
                    @offlineCard,
                    @fnbQr,
                    @roundVariance,
                    @storeCode,
                    @delivery1,
                    @delivery2,
                    @delivery3,
                    @delivery4,
                    @delivery5,
                    @contactName,
                    @customerVatReg,
                    0,
                    '',
                    @reference1,
                    @reference2,
                    0,
                    'pending',
                    @totalAmount
                );";

            await using var connection = await OpenCompanyAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            try
            {
                // Lock this store's receipt counter so concurrent payments cannot
                // generate and save the same receipt number.
                const string counterSql = @"
                    SELECT proforma, COALESCE(code_5, 0) AS CurrentCounter
                    FROM tblmultistore
                    WHERE code = @storeCode
                    LIMIT 1
                    FOR UPDATE;";

                string receiptPrefix;
                long currentCounter;
                await using (var counterCommand = new MySqlCommand(counterSql, connection, transaction))
                {
                    counterCommand.Parameters.AddWithValue("@storeCode", request.StoreCode);
                    await using var counterReader = await counterCommand.ExecuteReaderAsync(cancellationToken);
                    if (!await counterReader.ReadAsync(cancellationToken))
                    {
                        await counterReader.CloseAsync();
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new { success = false, message = $"Store {request.StoreCode} was not found." });
                    }

                    receiptPrefix = counterReader.IsDBNull(counterReader.GetOrdinal("proforma"))
                        ? string.Empty
                        : counterReader.GetString("proforma").Trim();
                    currentCounter = Convert.ToInt64(counterReader["CurrentCounter"]);
                }

                var expectedDocumentNumber = receiptPrefix + (currentCounter + 1).ToString("D5");
                if (!string.Equals(request.DocumentNumber, expectedDocumentNumber, StringComparison.OrdinalIgnoreCase))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new
                    {
                        success = false,
                        message = "The receipt number has already been used or is no longer current. Please try saving the payment again."
                    });
                }

                await using var command = new MySqlCommand(sql, connection, transaction);
                command.Parameters.AddWithValue("@docNumber", request.DocumentNumber);
                command.Parameters.AddWithValue("@tillNumber", string.IsNullOrWhiteSpace(request.TillNumber) ? "001" : request.TillNumber);
                command.Parameters.AddWithValue("@userId", userId);
                command.Parameters.AddWithValue("@shiftNumber", request.ShiftNumber);
                command.Parameters.AddWithValue("@saleDate", saleDate);
                command.Parameters.AddWithValue("@saleTime", saleTime);
                command.Parameters.AddWithValue("@totalAmount", request.TotalAmount);
                command.Parameters.AddWithValue("@totalTax", request.TotalTax);
                command.Parameters.AddWithValue("@changeAmount", request.ChangeAmount);
                command.Parameters.AddWithValue("@customerCode", request.CustomerCode);
                command.Parameters.AddWithValue("@salesCode", request.SalesCode);
                command.Parameters.AddWithValue("@totalTender", request.TotalTender == 0 ? request.TotalAmount : request.TotalTender);
                command.Parameters.AddWithValue("@cash", request.Cash);
                command.Parameters.AddWithValue("@creditCard", request.CreditCard);
                command.Parameters.AddWithValue("@eft", request.Eft);
                command.Parameters.AddWithValue("@debitCard", request.DebitCard);
                command.Parameters.AddWithValue("@cheque", request.Cheque);
                command.Parameters.AddWithValue("@voucher", request.Voucher);
                command.Parameters.AddWithValue("@account", request.Account);
                command.Parameters.AddWithValue("@snapScan", request.SnapScan);
                command.Parameters.AddWithValue("@zapper", request.Zapper);
                command.Parameters.AddWithValue("@extra", request.Extra);
                command.Parameters.AddWithValue("@offlineCard", request.OfflineCard);
                command.Parameters.AddWithValue("@fnbQr", request.FnbQr);
                command.Parameters.AddWithValue("@roundVariance", request.RoundVariance);
                command.Parameters.AddWithValue("@storeCode", request.StoreCode);
                command.Parameters.AddWithValue("@delivery1", request.Delivery1 ?? string.Empty);
                command.Parameters.AddWithValue("@delivery2", request.Delivery2 ?? string.Empty);
                command.Parameters.AddWithValue("@delivery3", request.Delivery3 ?? string.Empty);
                command.Parameters.AddWithValue("@delivery4", request.Delivery4 ?? string.Empty);
                command.Parameters.AddWithValue("@delivery5", request.Delivery5 ?? string.Empty);
                command.Parameters.AddWithValue("@contactName", request.ContactName ?? string.Empty);
                command.Parameters.AddWithValue("@customerVatReg", request.CustomerVatReg ?? string.Empty);
                command.Parameters.AddWithValue("@reference1", request.Reference1 ?? string.Empty);
                command.Parameters.AddWithValue("@reference2", request.Reference2 ?? string.Empty);

                await command.ExecuteNonQueryAsync(cancellationToken);

                // Increment only after the receipt header insert succeeds. This is
                // part of the same transaction, so both changes commit or roll back.
                const string incrementCounterSql = @"
                    UPDATE tblmultistore
                    SET code_5 = COALESCE(code_5, 0) + 1
                    WHERE code = @storeCode;";
                await using (var incrementCommand = new MySqlCommand(incrementCounterSql, connection, transaction))
                {
                    incrementCommand.Parameters.AddWithValue("@storeCode", request.StoreCode);
                    var affectedStores = await incrementCommand.ExecuteNonQueryAsync(cancellationToken);
                    if (affectedStores != 1)
                        throw new InvalidOperationException($"Unable to increment receipt counter for store {request.StoreCode}.");
                }

                await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(connection, transaction,
                    HttpContext, request.StoreCode, request.DocumentNumber, "Finance", "Created", "Receipt",
                    "Customer receipt saved", cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Receipt header created successfully.",
                    documentNumber = request.DocumentNumber,
                    documentType = 6,
                    documentDescription = "Receipt",
                    customerCode = request.CustomerCode,
                    totalAmount = request.TotalAmount
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Conflict(new { success = false, message = "This receipt document number already exists." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to create account payment receipt header {DocumentNumber}.", request.DocumentNumber);
                return StatusCode(500, new { success = false, message = "Unable to create the receipt header." });
            }
        }
    }

    public sealed class CreateReceiptHeaderRequest
    {
        public string? DocumentNumber { get; set; }
        public string? TillNumber { get; set; }
        public string? UserId { get; set; }
        public int ShiftNumber { get; set; }
        public string? StoreCode { get; set; }
        public string? CustomerCode { get; set; }
        public string? SalesCode { get; set; }
        public DateTime? SaleDate { get; set; }
        public TimeSpan? SaleTime { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal TotalTax { get; set; }
        public decimal ChangeAmount { get; set; }
        public decimal TotalTender { get; set; }
        public decimal Cash { get; set; }
        public decimal CreditCard { get; set; }
        public decimal Eft { get; set; }
        public decimal DebitCard { get; set; }
        public decimal Cheque { get; set; }
        public decimal Voucher { get; set; }
        public decimal Account { get; set; }
        public decimal SnapScan { get; set; }
        public decimal Zapper { get; set; }
        public decimal Extra { get; set; }
        public decimal OfflineCard { get; set; }
        public decimal FnbQr { get; set; }
        public decimal RoundVariance { get; set; }
        public string? Delivery1 { get; set; }
        public string? Delivery2 { get; set; }
        public string? Delivery3 { get; set; }
        public string? Delivery4 { get; set; }
        public string? Delivery5 { get; set; }
        public string? ContactName { get; set; }
        public string? CustomerVatReg { get; set; }
        public string? Reference1 { get; set; }
        public string? Reference2 { get; set; }
    }
}
