using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/parameters")]
    [Authorize]
    public sealed class POSParametersController : ControllerBase
    {
        private readonly ILogger<POSParametersController> _logger;

        public POSParametersController(
            ILogger<POSParametersController> logger)
        {
            _logger = logger;
        }

        // Explicit schema allowlist: new columns are not exposed automatically.
        private static readonly HashSet<string> PublicColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            "ID", "CashVariance", "Store", "InvoiceMsg1", "InvoiceMsg2", "InvoiceMsg3",
            "CompanyName", "Address1", "Address2", "Address3", "Address4", "Address5",
            "Info1", "Info2", "Info3", "Info4", "Info5", "QuoteValidFor",
            "CashCustomer", "CashAcc", "VoucherAcc", "CreditCardAcc", "DebitCardAcc", "ChequeAcc",
            "CashupVarianceAcc", "StockVarianceAcc", "OrderCustomer", "CashDropAcc", "SupplierControlAcc", "AccrualAcc",
            "SalesAcc", "AdjustementAcc", "COSAcc", "InventoryAcc", "SupplierCBAcc", "CustomerControlAcc",
            "CustomerCBAcc", "CustomerInterestAcc", "TaxControlAcc", "TaxProvisionAcc", "AccuralAcc", "code1",
            "code2", "code3", "code4", "code5", "code6", "code7",
            "code8", "code9", "code10", "code11", "OrderCust", "AllowLaybye",
            "AllowProfoma", "AllowCancel", "AllowPayoutIn", "AllowAccountPayment", "AllowSuspend", "AllowResume",
            "AllowReturn", "AllowQuoteList", "AllowDel", "AllowCashup", "AllowPLU", "CreditCard",
            "DebitCard", "Cheque", "Voucher", "CurrencySymbol", "DiscountTax", "StatementComment",
            "StatementMsg", "DiscountAcc", "POSEmail", "AutoGenCusCodes", "AutoGenInvCodes", "AutoGenSupCodes",
            "culture_info", "com_logo", "zapper_acc", "snapscan_acc", "fnb_qr_acc", "ubereats_acc",
            "delivery_acc", "save_inoives", "negative_stock", "emailsender", "emailsubject", "emailbody",
            "cus_invoice_incl", "sup_invoice_excl", "SupPrefix", "InvPrefix", "CusPrefix", "PayoutPrefix",
            "max_windows", "def_color", "alt_color", "store_first", "NegStockMan", "branch_store",
            "cashup_type", "defult_vat", "approve_first", "activate_back_orders", "change_pop_up", "show_item_code",
            "PrintDeliveryNote", "SyncPO", "show_plu", "other_pos", "email_body", "user_multicurrency",
            "ho_trans", "gross_salary", "loan", "medical_aid", "iou", "uniform",
            "rental", "union", "tax", "net_salary", "cc_uif", "cc_sdl",
            "cc_meibc", "misc", "cellphone", "subsistance", "deduct_meibc", "non_tax_income",
            "backpay", "bargaining_council", "funeral_fund", "incentive", "incentive_payout", "bonus",
            "voids", "cashup_shortages", "promo_slips", "breakages", "balance", "subsistance_deduct",
            "funeral_fund_cc", "enhanced_leave_pay", "AddAttributes", "otima_codes", "payroll_contra", "trading_date",
            "default_remarks", "print_supporting_doc", "use_smart_invoice", "use_grn_price", "direct_smart", "normal_statement",
            "use_br", "use_inclusive", "update_db", "show_cost_price_ibt", "tender_sell",
        };

        private CompanyScope? Scope => CompanyAssignedStores.Resolve(HttpContext);

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        [HttpGet]
        [CompanyOperation("GET", "company-parameters-read")]
        public async Task<IActionResult> GetParameters(CancellationToken cancellationToken = default)
        {
            if (Scope is null) return StatusCode(403);

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(
                    "SELECT * FROM tblparameters ORDER BY ID LIMIT 1;", connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "No system parameters record was found in tblparameters."
                    });
                }

                var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var columnName = reader.GetName(i);

                    // Unknown and sensitive columns are never returned.
                    if (!PublicColumns.Contains(columnName))
                        continue;

                    var value = await reader.IsDBNullAsync(i, cancellationToken)
                        ? null
                        : reader.GetValue(i);

                    // Keep the full company logo available without returning raw byte[] JSON.
                    if (string.Equals(columnName, "com_logo", StringComparison.OrdinalIgnoreCase))
                    {
                        parameters[columnName] = value is byte[] logo && logo.Length > 0
                            ? Convert.ToBase64String(logo)
                            : null;
                    }
                    else
                    {
                        parameters[columnName] = value;
                    }
                }

                await reader.DisposeAsync();
                var storeCode = User.FindFirst("bo_pos_store")?.Value;
                if (string.IsNullOrWhiteSpace(storeCode) || !CompanyAssignedStores.Allows(Scope, storeCode))
                    return StatusCode(403);
                // Store 001 is the company-wide receipt identity, not the till's operational store.
                await using var footerCommand = new MySqlCommand(
                    "SELECT * FROM tblmultistore WHERE code='001';", connection);
                await using var footerReader = await footerCommand.ExecuteReaderAsync(cancellationToken);
                if (!await footerReader.ReadAsync(cancellationToken)) return NotFound(new { message = "Receipt configuration store 001 was not found." });
                var receiptColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "code", "description", "alias", "address_1", "address_2", "address_3", "address_4",
                    "address_5", "address_6", "address_7", "address_8", "tel", "cell", "email",
                    "Info1", "Info2", "Info3", "Info4", "Info5", "Message1", "Message2", "Message3",
                    "CurrencySymbol", "BaseCurrency", "systemCulture", "WhatsAppNumber", "country",
                    "cnpj_number", "ie_number"
                };
                var receiptStore = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < footerReader.FieldCount; i++)
                {
                    var name = footerReader.GetName(i);
                    if (receiptColumns.Contains(name))
                        receiptStore[name] = await footerReader.IsDBNullAsync(i, cancellationToken) ? null : footerReader.GetValue(i);
                }
                if (await footerReader.ReadAsync(cancellationToken)) return Conflict(new { message = "Duplicate receipt configuration store 001." });
                parameters["ReceiptStore"] = receiptStore;
                parameters["ReceiptFooter"] = receiptStore.TryGetValue("Message3", out var footer) ? footer?.ToString() ?? "" : "";

                return Ok(new
                {
                    success = true,
                    message = "System parameters loaded successfully.",
                    data = parameters
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading system parameters from tblparameters.");
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading system parameters."
                });
            }
        }

        // PUT: api/parameters/use-smart-invoice
        // Updates only the Quick Scan / Smart Invoice setting.
        // All existing POSParametersController endpoints and behavior remain unchanged.
        [HttpPut("use-smart-invoice")]
        [CompanyOperation("PUT", "ERPParameters", MaxBodyBytes = 65536)]
        [RequestSizeLimit(65536)]
        public async Task<IActionResult> UpdateUseSmartInvoice(
            [FromBody] UpdateUseSmartInvoiceRequest request,
            CancellationToken cancellationToken = default)
        {
            var scope = Scope;
            if (scope is null || !scope.ErpAdministrator ||
                !scope.Permissions.TryGetValue("ERPParameters", out var permission) || permission != 1)
                return StatusCode(403);

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(
                    "UPDATE tblparameters SET use_smart_invoice = @value WHERE ID = (SELECT ID FROM (SELECT ID FROM tblparameters ORDER BY ID LIMIT 1) AS first_parameter);",
                    connection);

                command.Parameters.AddWithValue("@value", request.UseSmartInvoice ? 1 : 0);

                var affectedRows = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affectedRows == 0)
                {
                    await using var check = new MySqlCommand("SELECT ID FROM tblparameters ORDER BY ID LIMIT 1;", connection);
                    if (await check.ExecuteScalarAsync(cancellationToken) is null)
                        return NotFound(new
                        {
                            success = false,
                            message = "No system parameters record was found in tblparameters."
                        });
                }

                return Ok(new
                {
                    success = true,
                    message = "Quick Scan setting saved successfully.",
                    data = new
                    {
                        use_smart_invoice = request.UseSmartInvoice ? 1 : 0
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating use_smart_invoice in tblparameters.");
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while saving the Quick Scan setting."
                });
            }
        }
    }

    public sealed class UpdateUseSmartInvoiceRequest
    {
        public bool UseSmartInvoice { get; set; }
    }
}
