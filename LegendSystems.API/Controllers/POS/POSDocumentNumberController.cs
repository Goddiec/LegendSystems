using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/documents")]
    [Authorize]
    public sealed class POSDocumentNumberController : ControllerBase
    {
        private readonly ILogger<POSDocumentNumberController> _logger;

        public POSDocumentNumberController(
            ILogger<POSDocumentNumberController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? CurrentScope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private bool HasPermission(params string[] permissions) => CurrentScope is { } scope &&
            permissions.Any(p => scope.Permissions.TryGetValue(p, out var value) && value == 1);

        // GET api/documents/next-number?storeCode=001&documentType=Quotation\n        // Customer types: Quotation, Tax Invoice, Credit Note, Sales Order, Payment/Receipt. Supplier types: Purchase Order, Supplier Invoice, Supplier Credit Note, Goods Received Voucher
        [HttpGet("next-number")]
        [CompanyOperation("GET", "document-number-lookup", "storeCode", "documentType", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetNextDocumentNumber(
            [FromQuery] string storeCode,
            [FromQuery] string documentType,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(storeCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });
            }

            if (string.IsNullOrWhiteSpace(documentType))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Document type is required."
                });
            }

            // Only allow predefined document types and database columns.
            string prefixColumn;
            string counterColumn;

            switch (documentType.Trim().ToLowerInvariant())
            {
                case "quotation":
                    prefixColumn = "quotation";
                    counterColumn = "code_1";
                    documentType = "Quotation";
                    break;

                case "tax invoice":
                    prefixColumn = "tax_invoice";
                    counterColumn = "code_2";
                    documentType = "Tax Invoice";
                    break;

                case "credit note":
                    prefixColumn = "credit_note";
                    counterColumn = "code_3";
                    documentType = "Credit Note";
                    break;

                case "sales order":
                    prefixColumn = "sales_order";
                    counterColumn = "code_4";
                    documentType = "Sales Order";
                    break;

                // Customer account payment receipts
                // Uses tblmultistore.proforma as the prefix and tblmultistore.code_5 as the counter.
                case "payment":
                case "receipt":
                case "account payment":
                case "account receipt":
                    prefixColumn = "proforma";
                    counterColumn = "code_5";
                    documentType = "Receipt";
                    break;

                // Supplier documents
                case "purchase order":
                    prefixColumn = "purchase_order";
                    counterColumn = "code_6";
                    documentType = "Purchase Order";
                    break;

                case "supplier invoice":
                    prefixColumn = "supplier_invoice";
                    counterColumn = "code_7";
                    documentType = "Supplier Invoice";
                    break;

                case "supplier credit note":
                case "return debit":
                case "returndebit":
                    prefixColumn = "returndebit";
                    counterColumn = "code_8";
                    documentType = "Supplier Credit Note";
                    break;

                case "goods received voucher":
                case "grn":
                    prefixColumn = "grn";
                    counterColumn = "code_9";
                    documentType = "Goods Received Voucher";
                    break;

                // POS payout and payin documents use tblmultistore.payout / code_10.
                case "payout":
                case "payin":
                    prefixColumn = "payout";
                    counterColumn = "code_10";
                    documentType = "Payout";
                    break;

                default:
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid document type."
                    });
            }

            storeCode = storeCode.Trim();
            if (CurrentScope is not { } scope || !scope.Stores.Contains(storeCode, StringComparer.Ordinal))
                return Forbid();

            bool permitted = documentType switch
            {
                "Quotation" => HasPermission("ERPQuotation"),
                "Tax Invoice" => HasPermission("ERPTaxinvoice", "POSCashSales", "POSCardSales", "POSAccountSales"),
                "Credit Note" => HasPermission("ERPCreditNote", "POSCreditNote"),
                "Sales Order" => HasPermission("ERPSalesOrder"),
                "Receipt" => HasPermission("ERPProcessCashbook", "ERPPOS"),
                "Purchase Order" => HasPermission("ERPPurchaseOrder"),
                "Supplier Invoice" => HasPermission("ERPSupplierInvoice"),
                "Supplier Credit Note" => HasPermission("ERPReturnDebit"),
                "Goods Received Voucher" => HasPermission("ERPGRN"),
                "Payout" => HasPermission("POSPayout"),
                _ => false
            };
            if (!permitted) return Forbid();

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                string sql = $@"
                    SELECT
                        `{prefixColumn}` AS Prefix,
                        `{counterColumn}` AS Counter
                    FROM tblmultistore
                    WHERE code = @storeCode
                    LIMIT 1;";

                await using var command =
                    new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue(
                    "@storeCode", storeCode.Trim());

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = $"Store {storeCode} was not found."
                    });
                }

                string prefix = reader.IsDBNull(reader.GetOrdinal("Prefix"))
                    ? string.Empty
                    : reader.GetString("Prefix").Trim();

                long currentCounter =
                    reader.IsDBNull(reader.GetOrdinal("Counter"))
                    ? 0
                    : Convert.ToInt64(reader["Counter"]);

                if (string.IsNullOrWhiteSpace(prefix))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = $"The {documentType} prefix is not configured for this store."
                    });
                }

                long nextCounter = currentCounter + 1;

                string documentNumber =
                    prefix + nextCounter.ToString("D5");

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        storeCode,
                        documentType,
                        prefix,
                        counter = nextCounter,
                        documentNumber
                    }
                });
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to generate document number for store {StoreCode}.",
                    storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to generate document number."
                });
            }
        }
    }
}
