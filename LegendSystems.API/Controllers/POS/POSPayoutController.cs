using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/payout")]
    [Authorize]
    public sealed class POSPayoutController : ControllerBase
    {
        private readonly ILogger<POSPayoutController> _logger;

        public POSPayoutController(ILogger<POSPayoutController> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Saves a payout or payin header only. Payout values are negative; payin values are positive.
        /// POST api/payout
        /// </summary>
        [HttpPost]
        public IActionResult Create([FromBody] CreatePayoutRequest request, CancellationToken cancellationToken)
        {
            // Fail closed until till, shift, account and cashup coordination are validated.
            return StatusCode(403, new { success = false, message = "Payout and Payin posting is temporarily restricted pending financial validation." });
        }

        // Retained for review; not an exposed MVC action.
        private async Task<IActionResult> CreateCore(CreatePayoutRequest request, CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("POSPayout", out var permission) || permission != 1)
                return Forbid();

            if (request == null)
                return BadRequest(new { success = false, message = "A payout payload is required." });

            request.DocumentNumber = (request.DocumentNumber ?? string.Empty).Trim();
            request.TransactionType = (request.TransactionType ?? string.Empty).Trim();
            request.AccountType = (request.AccountType ?? string.Empty).Trim();
            request.AccountCode = (request.AccountCode ?? string.Empty).Trim();
            request.AccountDescription = (request.AccountDescription ?? string.Empty).Trim();
            request.StoreCode = (request.StoreCode ?? string.Empty).Trim();
            request.TillNumber = (request.TillNumber ?? string.Empty).Trim();
            request.PaymentMethod = (request.PaymentMethod ?? string.Empty).Trim();
            request.Reference = (request.Reference ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(request.DocumentNumber)) return BadRequest(new { success = false, message = "A payout document number is required." });
            if (!CompanyAssignedStores.Allows(scope, request.StoreCode)) return Forbid();
            if (request.StoreCode.Length != 3) return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (request.TransactionType != "Payout" && request.TransactionType != "Payin") return BadRequest(new { success = false, message = "Transaction type must be Payout or Payin." });
            if (request.AccountType != "Supplier Account" && request.AccountType != "General Ledger Account") return BadRequest(new { success = false, message = "Select a valid account type." });
            if (string.IsNullOrWhiteSpace(request.AccountCode)) return BadRequest(new { success = false, message = "A supplier or ledger account is required." });
            if (string.IsNullOrWhiteSpace(request.TillNumber)) return BadRequest(new { success = false, message = "A till number is required." });
            if (request.Amount == 0) return BadRequest(new { success = false, message = "The amount must be greater than zero." });
            if (string.IsNullOrWhiteSpace(request.PaymentMethod)) return BadRequest(new { success = false, message = "A payment method is required." });

            // Enforce sign on the server, regardless of the sign sent by the browser.
            var amount = Math.Abs(request.Amount);
            var signedAmount = request.TransactionType == "Payout" ? -amount : amount;
            var username = scope.Username;
            if (string.IsNullOrWhiteSpace(username)) return BadRequest(new { success = false, message = "The logged-in username could not be determined. Please sign in again." });

            var saleDate = request.SaleDate?.Date ?? DateTime.Today;
            var saleTime = request.SaleTime ?? DateTime.Now.TimeOfDay;
            var tender = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                ["cash"] = 0,
                ["credit card"] = 0,
                ["eft"] = 0,
                ["debit card"] = 0,
                ["cheque"] = 0,
                ["voucher"] = 0,
                ["account"] = 0,
                ["snapscan"] = 0,
                ["zapper"] = 0,
                ["extra"] = 0,
                ["offline card"] = 0,
                ["fnb qr"] = 0
            };
            var method = request.PaymentMethod.ToLowerInvariant();
            var tenderKey = method switch
            {
                "cash" or "petty cash" => "cash",
                "bank transfer" => "eft",
                "card" or "credit card" => "credit card",
                "debit card" => "debit card",
                "cheque" => "cheque",
                "voucher" => "voucher",
                _ => "extra"
            };
            tender[tenderKey] = signedAmount;

            const string insertSql = @"
                INSERT INTO tblsalesheader
                (
                    doc_number, till_num, user_id, shift_num, doc_type, doc_desc,
                    sale_date, sale_time, total_incl, disc_percent, discount, total_tax,
                    change_amnt, customer, sales_code, total_tender, cash, credit_card,
                    eft, debit_card, cheque, voucher, account, snap_scan, zapper, extra,
                    offline_card, fnb_qr, round_variance, store, delivery_1, delivery_2,
                    delivery_3, delivery_4, delivery_5, contact_name, customer_VAT_reg,
                    total_cost, supplier_num, gl_num, reference_1, reference_2, printed, status, items_total
                )
                VALUES
                (
                    @docNumber, @tillNumber, @userName, @shiftNumber, 0, @docDescription,
                    @saleDate, @saleTime, @amount, 0, 0, 0,
                    0, '', '', @amount, @cash, @creditCard,
                    @eft, @debitCard, @cheque, @voucher, 0, 0, 0, @extra,
                    0, 0, 0, @storeCode, '', '', '', '', '', @accountDescription, '',
                    0, @supplierNum, @glNum, @accountType, @reference, 0, 'pending', @amount
                );";

            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            try
            {
                const string counterSql = @"
                    SELECT COALESCE(payout, '') AS Prefix, COALESCE(code_10, 0) AS CurrentCounter
                    FROM tblmultistore WHERE code = @storeCode LIMIT 1 FOR UPDATE;";
                string prefix;
                long currentCounter;
                await using (var counterCommand = new MySqlCommand(counterSql, connection, transaction))
                {
                    counterCommand.Parameters.AddWithValue("@storeCode", request.StoreCode);
                    await using var reader = await counterCommand.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new { success = false, message = $"Store {request.StoreCode} was not found." });
                    }
                    prefix = Convert.ToString(reader["Prefix"])?.Trim() ?? string.Empty;
                    currentCounter = Convert.ToInt64(reader["CurrentCounter"]);
                }

                if (string.IsNullOrWhiteSpace(prefix))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new { success = false, message = "The payout prefix is not configured for this store." });
                }
                var expectedNumber = prefix + (currentCounter + 1).ToString("D5");
                if (!string.Equals(request.DocumentNumber, expectedNumber, StringComparison.OrdinalIgnoreCase))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new { success = false, message = "The payout number is no longer current. Please try saving again." });
                }

                await using (var command = new MySqlCommand(insertSql, connection, transaction))
                {
                    command.Parameters.AddWithValue("@docNumber", request.DocumentNumber);
                    command.Parameters.AddWithValue("@tillNumber", request.TillNumber);
                    command.Parameters.AddWithValue("@userName", username.Trim());
                    command.Parameters.AddWithValue("@shiftNumber", request.ShiftNumber);
                    command.Parameters.AddWithValue("@docDescription", request.TransactionType);
                    command.Parameters.AddWithValue("@saleDate", saleDate);
                    command.Parameters.AddWithValue("@saleTime", saleTime);
                    command.Parameters.AddWithValue("@amount", signedAmount);
                    command.Parameters.AddWithValue("@supplierNum", request.AccountType == "Supplier Account" ? request.AccountCode : string.Empty);
                    command.Parameters.AddWithValue("@glNum", request.AccountType == "General Ledger Account" ? request.AccountCode : string.Empty);
                    command.Parameters.AddWithValue("@accountDescription", request.AccountDescription);
                    command.Parameters.AddWithValue("@storeCode", request.StoreCode);
                    command.Parameters.AddWithValue("@accountType", request.AccountType);
                    command.Parameters.AddWithValue("@reference", request.Reference);
                    command.Parameters.AddWithValue("@cash", tender["cash"]);
                    command.Parameters.AddWithValue("@creditCard", tender["credit card"]);
                    command.Parameters.AddWithValue("@eft", tender["eft"]);
                    command.Parameters.AddWithValue("@debitCard", tender["debit card"]);
                    command.Parameters.AddWithValue("@cheque", tender["cheque"]);
                    command.Parameters.AddWithValue("@voucher", tender["voucher"]);
                    command.Parameters.AddWithValue("@extra", tender["extra"]);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                const string incrementSql = @"UPDATE tblmultistore SET code_10 = COALESCE(code_10, 0) + 1 WHERE code = @storeCode;";
                await using (var increment = new MySqlCommand(incrementSql, connection, transaction))
                {
                    increment.Parameters.AddWithValue("@storeCode", request.StoreCode);
                    if (await increment.ExecuteNonQueryAsync(cancellationToken) != 1)
                        throw new InvalidOperationException("The payout counter could not be incremented.");
                }
                await transaction.CommitAsync(cancellationToken);
                return Ok(new { success = true, message = request.TransactionType + " saved successfully.", documentNumber = request.DocumentNumber, transactionType = request.TransactionType, amount = signedAmount });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Conflict(new { success = false, message = "This payout document number already exists." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to save POS {TransactionType} {DocumentNumber}.", request.TransactionType, request.DocumentNumber);
                return StatusCode(500, new { success = false, message = "Unable to save the payout transaction." });
            }
        }
    }

    public sealed class CreatePayoutRequest
    {
        public string? DocumentNumber { get; set; }
        public string? TransactionType { get; set; }
        public string? AccountType { get; set; }
        public string? AccountCode { get; set; }
        public string? AccountDescription { get; set; }
        public string? TillNumber { get; set; }
        public string? UserId { get; set; }
        public int ShiftNumber { get; set; }
        public string? StoreCode { get; set; }
        public DateTime? SaleDate { get; set; }
        public TimeSpan? SaleTime { get; set; }
        public decimal Amount { get; set; }
        public string? PaymentMethod { get; set; }
        public string? Reference { get; set; }
    }
}
