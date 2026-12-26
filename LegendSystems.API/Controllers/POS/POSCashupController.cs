using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers.POS
{

    public class CashupFinaliseRequest
    {
        public string TillNum { get; set; } = "001";
        public int FloatId { get; set; }
        public int HeadCount { get; set; }
        public CashupDenominations Denominations { get; set; } = new();
        public CashupPayments Payments { get; set; } = new();
    }

    public class CashupDenominations
    {
        public decimal R500 { get; set; }
        public decimal R200 { get; set; }
        public decimal R100 { get; set; }
        public decimal R50 { get; set; }
        public decimal R20 { get; set; }
        public decimal R10 { get; set; }
        public decimal R5 { get; set; }
        public decimal R2 { get; set; }
        public decimal R1 { get; set; }
        public decimal R50c { get; set; }
        public decimal R20c { get; set; }
        public decimal R10c { get; set; }
        public decimal R5c { get; set; }
        public decimal R2c { get; set; }
        public decimal R1c { get; set; }
    }

    public class CashupPayments
    {
        public decimal Cash { get; set; }
        public decimal CreditCard { get; set; }
        public decimal EFT { get; set; }
        public decimal Cheque { get; set; }
        public decimal Voucher { get; set; }
        public decimal SnapScan { get; set; }
        public decimal Zapper { get; set; }
        public decimal Extra { get; set; }
        public decimal FNBQR { get; set; }
        public decimal Payouts { get; set; }

        public decimal SystemCash { get; set; }
        public decimal SystemCreditCard { get; set; }
        public decimal SystemEFT { get; set; }
        public decimal SystemCheque { get; set; }
        public decimal SystemVoucher { get; set; }
        public decimal SystemSnapScan { get; set; }
        public decimal SystemZapper { get; set; }
        public decimal SystemExtra { get; set; }
        public decimal SystemFNBQR { get; set; }

        public decimal CashVariance { get; set; }
        public decimal TotalVariance { get; set; }
    }

    [ApiController]
    [Route("api/pos/cashup")]
    [Authorize]
    public class POSCashupController : ControllerBase
    {
        private readonly ILogger<POSCashupController> _logger;

        public POSCashupController(
            ILogger<POSCashupController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? CurrentScope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string GetUsername() => CurrentScope?.Username ?? "";
        private bool HasPermission(string permission) => CurrentScope is { } scope && scope.Permissions.TryGetValue(permission, out var value) && value == 1;
        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);
        private string? ResolveStore(string? requested)
        {
            var stores = CurrentScope?.Stores;
            if (stores is null) return null;
            var store = requested?.Trim();
            if (string.IsNullOrEmpty(store) && stores.Count == 1) store = stores[0];
            return stores.Any(x => string.Equals(x, store, StringComparison.Ordinal)) ? store : null;
        }

        // ============================================================
        // DENOMINATORS
        // ============================================================

        [HttpGet("denominators")]
        [CompanyOperation("GET", "POSAccessCashup")]
        public async Task<IActionResult> GetDenominators(
            CancellationToken cancellationToken)
        {
            if (!HasPermission("POSAccessCashup")) return Forbid();
            string username = GetUsername();
            string errorId = HttpContext.TraceIdentifier;

            _logger.LogInformation(
                "Cashup denominators request started. Username: {Username}, TraceId: {TraceId}",
                username,
                errorId);

            if (string.IsNullOrWhiteSpace(username))
            {
                _logger.LogWarning(
                    "Cashup denominators request rejected because username could not be determined. TraceId: {TraceId}",
                    errorId);

                return Unauthorized(new
                {
                    success = false,
                    message = "The authenticated username could not be determined from the login token."
                });
            }

            const string sql = @"
                SELECT
                    value_500 AS Value500,
                    value_200 AS Value200,
                    value_100 AS Value100,
                    value_50 AS Value50,
                    value_20 AS Value20,
                    value_10 AS Value10,
                    value_5 AS Value5,
                    value_2 AS Value2,
                    value_1 AS Value1,
                    value_50c AS Value50c,
                    value_20c AS Value20c,
                    value_10c AS Value10c,
                    value_5c AS Value5c,
                    value_2c AS Value2c,
                    value_1c AS Value1c
                FROM tbldenominators
                LIMIT 1;";

            try
            {
                _logger.LogInformation(
                    "Cashup denominators opening database connection. TraceId: {TraceId}",
                    errorId);

                var data = new Dictionary<string, object?>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                _logger.LogInformation(
                    "Cashup denominators database connection opened successfully. TraceId: {TraceId}",
                    errorId);

                await using var command = new MySqlCommand(sql, connection);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (await reader.ReadAsync(cancellationToken))
                {
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        data[reader.GetName(i)] =
                            reader.IsDBNull(i) ? 0 : reader.GetValue(i);
                    }

                    _logger.LogInformation(
                        "Cashup denominations loaded successfully. Count: {Count}, TraceId: {TraceId}",
                        data.Count,
                        errorId);
                }
                else
                {
                    _logger.LogWarning(
                        "No denomination records found in tbldenominators. TraceId: {TraceId}",
                        errorId);
                }

                return Ok(new
                {
                    success = true,
                    data
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Cashup denominators failed. Username: {Username}, TraceId: {TraceId}",
                    username,
                    errorId);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load cashup denominations.",
                    errorId
                });
            }
        }

        // ============================================================
        // CASHUP INITIALIZATION
        // ============================================================

        [HttpGet("cashup-init")]
        [CompanyOperation("GET", "POSAccessCashup", "tillNum", "store")]
        public async Task<IActionResult> GetCashupInit(
            [FromQuery] string tillNum = "001",
            [FromQuery] string? store = null,
            CancellationToken cancellationToken = default)
        {
            if (!HasPermission("POSAccessCashup") || !HasPermission("POSShowCashupTotals")) return Forbid();
            store = ResolveStore(store);
            if (store is null) return Forbid();
            string username = GetUsername();
            string errorId = HttpContext.TraceIdentifier;

            tillNum = (tillNum ?? "").Trim();

            string currentStep = "Initial validation";

            _logger.LogInformation(
                "Cashup initialization started. TillNum: {TillNum}, Username: {Username}, TraceId: {TraceId}",
                tillNum,
                username,
                errorId);

            // ------------------------------------------------------------
            // VALIDATION
            // ------------------------------------------------------------

            if (string.IsNullOrWhiteSpace(username))
            {
                _logger.LogWarning(
                    "Cashup initialization rejected. Username could not be determined. TraceId: {TraceId}",
                    errorId);

                return Unauthorized(new
                {
                    success = false,
                    message = "The authenticated username could not be determined from the login token.",
                    errorId
                });
            }

            if (string.IsNullOrWhiteSpace(tillNum))
            {
                _logger.LogWarning(
                    "Cashup initialization rejected because till number is empty. Username: {Username}, TraceId: {TraceId}",
                    username,
                    errorId);

                return BadRequest(new
                {
                    success = false,
                    message = "Till number is required.",
                    errorId
                });
            }

            // ------------------------------------------------------------
            // SQL
            // ------------------------------------------------------------

            const string payMethodsSql = @"
                SELECT
                    IFNULL(pay_method_1, 'Card') AS PayMethod1,
                    IFNULL(pay_method_2, 'EFT') AS PayMethod2,
                    IFNULL(pay_method_3, 'Cheque') AS PayMethod3,
                    IFNULL(pay_method_4, 'Voucher') AS PayMethod4,
                    IFNULL(pay_method_5, 'Snap Scan') AS PayMethod5,
                    IFNULL(pay_method_6, 'Zapper') AS PayMethod6,
                    IFNULL(pay_method_7, 'Extra') AS PayMethod7,
                    IFNULL(pay_method_8, 'Offline Card') AS PayMethod8,
                    IFNULL(pay_method_9, 'FNB QR Code') AS PayMethod9
                FROM tblparameters2
                LIMIT 1;";

            const string shiftSql = @"
                SELECT
                    ID AS FloatId,
                    `Float` AS FloatAmount,
                    CashupNum
                FROM tblcashup
                WHERE store = @store AND tillNum = @tillNum
                  AND ShiftStatus = 0
                LIMIT 1;";

            // IMPORTANT:
            // This is the correct table and cashup field.
            const string countSql = @"
                SELECT COUNT(ID)
                FROM tblsalesheader
                WHERE store = @store AND till_num = @tillNum
                  AND cashed_up = 0;";

            const string totalsSql = @"
                SELECT
                    IFNULL(SUM(cash), 0) AS Cash,
                    IFNULL(SUM(credit_card), 0) AS CreditCard,
                    IFNULL(SUM(debit_card), 0) AS DebitCard,
                    IFNULL(SUM(cheque), 0) AS Cheque,
                    IFNULL(SUM(voucher), 0) AS Voucher,
                    IFNULL(SUM(snap_scan), 0) AS SnapScan,
                    IFNULL(SUM(zapper), 0) AS Zapper,
                    IFNULL(SUM(extra), 0) AS Extra,
                    IFNULL(SUM(offline_card), 0) AS OfflineCard,
                    IFNULL(SUM(fnb_qr), 0) AS FnbQr,
                    IFNULL(SUM(eft), 0) AS Eft
                FROM tblsalesheader
                WHERE cashed_up = 0
                  AND doc_type IN (1, 2, 5)
                  AND store = @store AND till_num = @tillNum;";

            const string payoutSql = @"
                SELECT IFNULL(SUM(cash), 0)
                FROM tblsalesheader
                WHERE cashed_up = 0
                  AND doc_type = 5
                  AND store = @store AND till_num = @tillNum;";

            // ------------------------------------------------------------
            // DEFAULT DATA
            // ------------------------------------------------------------

            var payMethods = new Dictionary<string, object?>();

            var shift = new Dictionary<string, object?>
            {
                ["FloatId"] = 0,
                ["FloatAmount"] = 0m,
                ["CashupNum"] = 0
            };

            var data = new Dictionary<string, object?>
            {
                ["TransactionCount"] = 0,

                ["Cash"] = 0m,
                ["CreditCard"] = 0m,
                ["DebitCard"] = 0m,
                ["Cheque"] = 0m,
                ["Voucher"] = 0m,
                ["SnapScan"] = 0m,
                ["Zapper"] = 0m,
                ["Extra"] = 0m,
                ["OfflineCard"] = 0m,
                ["FnbQr"] = 0m,
                ["Eft"] = 0m,
                ["PayoutCash"] = 0m
            };

            // ------------------------------------------------------------
            // EXECUTION
            // ------------------------------------------------------------

            try
            {
                currentStep = "Opening database connection";

                _logger.LogInformation(
                    "Cashup initialization connecting to database. TillNum: {TillNum}, Username: {Username}, TraceId: {TraceId}",
                    tillNum,
                    username,
                    errorId);

                await using var connection = await OpenCompanyAsync(cancellationToken);

                _logger.LogInformation(
                    "Cashup database connection opened successfully. TillNum: {TillNum}, TraceId: {TraceId}",
                    tillNum,
                    errorId);

                // ========================================================
                // PAYMENT METHODS
                // ========================================================

                currentStep = "Loading payment methods";

                _logger.LogInformation(
                    "Cashup step started: Loading payment methods from tblparameters2. TraceId: {TraceId}",
                    errorId);

                await using (var command =
                    new MySqlCommand(payMethodsSql, connection))
                {
                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    if (await reader.ReadAsync(cancellationToken))
                    {
                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            payMethods[reader.GetName(i)] =
                                reader.IsDBNull(i)
                                    ? ""
                                    : reader.GetValue(i);
                        }

                        _logger.LogInformation(
                            "Cashup payment methods loaded successfully. Count: {Count}, TraceId: {TraceId}",
                            payMethods.Count,
                            errorId);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "No payment method records found in tblparameters2. TraceId: {TraceId}",
                            errorId);
                    }
                }

                // ========================================================
                // SHIFT / FLOAT
                // ========================================================

                currentStep = "Loading shift and float";

                _logger.LogInformation(
                    "Cashup step started: Loading active shift and float. TillNum: {TillNum}, TraceId: {TraceId}",
                    tillNum,
                    errorId);

                await using (var command =
                    new MySqlCommand(shiftSql, connection))
                {
                    command.Parameters.AddWithValue("@tillNum", tillNum);
                    command.Parameters.AddWithValue("@store", store);

                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    if (await reader.ReadAsync(cancellationToken))
                    {
                        shift["FloatId"] =
                            reader["FloatId"] == DBNull.Value
                                ? 0
                                : reader["FloatId"];

                        shift["FloatAmount"] =
                            reader["FloatAmount"] == DBNull.Value
                                ? 0m
                                : reader["FloatAmount"];

                        shift["CashupNum"] =
                            reader["CashupNum"] == DBNull.Value
                                ? 0
                                : reader["CashupNum"];

                        _logger.LogInformation(
                            "Active shift loaded successfully. FloatId: {FloatId}, FloatAmount: {FloatAmount}, CashupNum: {CashupNum}, TillNum: {TillNum}, TraceId: {TraceId}",
                            shift["FloatId"],
                            shift["FloatAmount"],
                            shift["CashupNum"],
                            tillNum,
                            errorId);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "No active shift found for till {TillNum}. TraceId: {TraceId}",
                            tillNum,
                            errorId);
                    }
                }

                // ========================================================
                // TRANSACTION COUNT
                // ========================================================

                currentStep = "Loading transaction count";

                _logger.LogInformation(
                    "Cashup step started: Counting uncashup transactions. TillNum: {TillNum}, TraceId: {TraceId}",
                    tillNum,
                    errorId);

                await using (var command =
                    new MySqlCommand(countSql, connection))
                {
                    command.Parameters.AddWithValue("@tillNum", tillNum);
                    command.Parameters.AddWithValue("@store", store);

                    object? result =
                        await command.ExecuteScalarAsync(cancellationToken);

                    data["TransactionCount"] =
                        result == null || result == DBNull.Value
                            ? 0
                            : Convert.ToInt32(result);

                    _logger.LogInformation(
                        "Cashup transaction count loaded. Count: {TransactionCount}, TillNum: {TillNum}, TraceId: {TraceId}",
                        data["TransactionCount"],
                        tillNum,
                        errorId);
                }

                // ========================================================
                // PAYMENT TOTALS
                // ========================================================

                currentStep = "Loading payment totals";

                _logger.LogInformation(
                    "cashed_up step started: Loading payment totals from tblsalesheader. TillNum: {TillNum}, TraceId: {TraceId}",
                    tillNum,
                    errorId);

                await using (var command =
                    new MySqlCommand(totalsSql, connection))
                {
                    command.Parameters.AddWithValue("@tillNum", tillNum);
                    command.Parameters.AddWithValue("@store", store);

                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    if (await reader.ReadAsync(cancellationToken))
                    {
                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            data[reader.GetName(i)] =
                                reader.IsDBNull(i)
                                    ? 0m
                                    : reader.GetValue(i);
                        }

                        _logger.LogInformation(
                            "Cashup payment totals loaded successfully. Cash: {Cash}, CreditCard: {CreditCard}, DebitCard: {DebitCard}, EFT: {Eft}, Cheque: {Cheque}, Voucher: {Voucher}, SnapScan: {SnapScan}, Zapper: {Zapper}, Extra: {Extra}, FnbQr: {FnbQr}, TraceId: {TraceId}",
                            data["Cash"],
                            data["CreditCard"],
                            data["DebitCard"],
                            data["Eft"],
                            data["Cheque"],
                            data["Voucher"],
                            data["SnapScan"],
                            data["Zapper"],
                            data["Extra"],
                            data["FnbQr"],
                            errorId);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Cashup totals query returned no records. TillNum: {TillNum}, TraceId: {TraceId}",
                            tillNum,
                            errorId);
                    }
                }

                // ========================================================
                // PAYOUTS
                // ========================================================

                currentStep = "Loading payout totals";

                _logger.LogInformation(
                    "Cashup step started: Loading payout totals. TillNum: {TillNum}, TraceId: {TraceId}",
                    tillNum,
                    errorId);

                await using (var command =
                    new MySqlCommand(payoutSql, connection))
                {
                    command.Parameters.AddWithValue("@tillNum", tillNum);
                    command.Parameters.AddWithValue("@store", store);

                    object? result =
                        await command.ExecuteScalarAsync(cancellationToken);

                    data["PayoutCash"] =
                        result == null || result == DBNull.Value
                            ? 0m
                            : result;

                    _logger.LogInformation(
                        "Cashup payout total loaded successfully. PayoutCash: {PayoutCash}, TillNum: {TillNum}, TraceId: {TraceId}",
                        data["PayoutCash"],
                        tillNum,
                        errorId);
                }

                // ========================================================
                // SUCCESS
                // ========================================================

                _logger.LogInformation(
                    "Cashup initialization completed successfully. TillNum: {TillNum}, Username: {Username}, TransactionCount: {TransactionCount}, TraceId: {TraceId}",
                    tillNum,
                    username,
                    data["TransactionCount"],
                    errorId);

                return Ok(new
                {
                    success = true,
                    data,
                    shift,
                    payMethods
                });
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning(
                    "Cashup initialization was cancelled. TillNum: {TillNum}, Username: {Username}, Step: {Step}, TraceId: {TraceId}",
                    tillNum,
                    username,
                    currentStep,
                    errorId);

                return StatusCode(499, new
                {
                    success = false,
                    message = "Cashup request was cancelled.",
                    errorId
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "CASHUP INITIALIZATION FAILED. TillNum: {TillNum}, Username: {Username}, Step: {Step}, TraceId: {TraceId}",
                    tillNum,
                    username,
                    currentStep,
                    errorId);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load cashup data.",
                    errorId,
                    failedStep = currentStep
                });
            }
        }

        // ============================================================
        // FINALISE CASHUP
        // ============================================================


        public class IssueFloatRequest
        {
            public string TillNum { get; set; } = "001";
            public decimal FloatAmount { get; set; }
        }

        // Mutations remain disabled until store-scoped shift locking and server-side totals are verified.
        [HttpPost("issue-float")]
        public IActionResult IssueFloat([FromBody] IssueFloatRequest request) =>
            StatusCode(403, new { success = false, message = "Float issuance is pending central authentication security review." });

        [HttpPost("finalise")]
        public IActionResult FinaliseCashup([FromBody] CashupFinaliseRequest request) =>
            StatusCode(403, new { success = false, message = "Cashup finalisation is pending central authentication security review." });
    }
}
