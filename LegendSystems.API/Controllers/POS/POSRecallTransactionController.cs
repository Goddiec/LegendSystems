using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Data;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/recalltransaction")]
    [Authorize]
    public sealed class POSRecallTransactionController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<POSRecallTransactionController> _logger;

        public POSRecallTransactionController(
            ILogger<POSRecallTransactionController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context,
            ActionExecutionDelegate next)
        {
            if (CompanyAssignedStores.Resolve(context.HttpContext) is null)
            {
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        private static bool Allowed(CompanyScope scope, string permission) =>
            scope.Permissions.TryGetValue(permission, out var value) && value == 1;

        private static bool CanReprint(CompanyScope scope, int type) => type switch
        {
            1 => Allowed(scope, "ERPCopyInvoice") || Allowed(scope, "POSCopyInvoice") ||
                 Allowed(scope, "POSReprintInvoice") || Allowed(scope, "POSReprintDocument"),
            2 => Allowed(scope, "POSReprintDocument") && Allowed(scope, "POSCreditNote"),
            3 => Allowed(scope, "ERPQuotation"),
            4 => Allowed(scope, "ERPSalesOrder"),
            10 => Allowed(scope, "ERPSupplierInvoice"),
            11 => Allowed(scope, "ERPReturnDebit"),
            12 => Allowed(scope, "ERPPurchaseOrder"),
            13 => Allowed(scope, "ERPGRN"),
            _ => false
        };

        /// <summary>
        /// Loads the remaining refundable lines for a complete Tax Invoice reversal.
        /// GET api/RecallTransaction/{documentNumber}?storeCode=001
        /// </summary>
        [HttpGet("{documentNumber}")]
        [CompanyOperation("GET", "transaction-recall", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> Recall(
            string documentNumber,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken)
        {
            documentNumber = (documentNumber ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "A document number is required." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !CompanyAssignedStores.Allows(scope, storeCode))
                return Forbid();
            if (!Allowed(scope, "ERPCreditNote") && !Allowed(scope, "POSCreditNote"))
                return Forbid();
            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string headerSql = @"
                    SELECT
                        doc_number,
                        doc_type,
                        store,
                        COALESCE(customer, '') AS customer,
                        COALESCE(sales_code, '') AS sales_code,
                        sale_date,
                        COALESCE(total_incl, 0) AS total_incl,
                        COALESCE(discount, 0) AS document_discount,
                        COALESCE(disc_percent, 0) AS document_discount_percent,
                        COALESCE(status, '') AS status
                    FROM tblsalesheader
                    WHERE doc_number = @docNumber
                      AND store = @store
                      AND doc_type = 1
                    LIMIT 2;";

                object? invoice = null;
                string customerCode = string.Empty;
                string salesCode = string.Empty;
                decimal documentDiscount = 0m;
                decimal documentDiscountPercent = 0m;

                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    command.Parameters.AddWithValue("@docNumber", documentNumber);
                    command.Parameters.AddWithValue("@store", storeCode);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        customerCode = Convert.ToString(reader["customer"]) ?? string.Empty;
                        salesCode = Convert.ToString(reader["sales_code"]) ?? string.Empty;
                        documentDiscount = Math.Abs(Convert.ToDecimal(reader["document_discount"]));
                        documentDiscountPercent = Math.Abs(Convert.ToDecimal(reader["document_discount_percent"]));

                        invoice = new
                        {
                            documentNumber = Convert.ToString(reader["doc_number"]) ?? documentNumber,
                            storeCode = Convert.ToString(reader["store"]) ?? storeCode,
                            customerCode,
                            salesCode,
                            saleDate = reader["sale_date"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["sale_date"]),
                            total = Math.Abs(Convert.ToDecimal(reader["total_incl"])),
                            documentDiscount,
                            documentDiscountPercent,
                            status = Convert.ToString(reader["status"]) ?? string.Empty
                        };
                        if (await reader.ReadAsync(cancellationToken))
                            return Conflict(new { success = false, message = "Duplicate document headers found." });
                    }
                }

                if (invoice == null)
                    return NotFound(new { success = false, message = "The selected document is not a Tax Invoice for this store." });

                // Do not allow a second full reversal. If a previous Credit Note exists,
                // the invoice must be handled through the partial-return workflow instead.
                const string priorCreditSql = @"
                    SELECT COUNT(*)
                    FROM tblsalesheader
                    WHERE doc_type = 2
                      AND store = @store
                      AND reference_1 = @docNumber;";

                await using (var command = new MySqlCommand(priorCreditSql, connection))
                {
                    command.Parameters.AddWithValue("@store", storeCode);
                    command.Parameters.AddWithValue("@docNumber", documentNumber);
                    int priorCredits = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
                    if (priorCredits > 0)
                        return Conflict(new { success = false, message = "This invoice already has a Credit Note. Use the partial-return process for any remaining items." });
                }

                const string linesSql = @"
                    SELECT
                        COALESCE(item_code, '') AS item_code,
                        COALESCE(description, '') AS description,
                        ABS(COALESCE(quantity, 0)) AS quantity,
                        ABS(COALESCE(excl_price, 0)) AS excl_price,
                        ABS(COALESCE(incl_price, 0)) AS incl_price,
                        ABS(COALESCE(tax, 0)) AS tax_amount,
                        COALESCE(tax_per, 0) AS tax_per,
                        COALESCE(discount_perc, 0) AS discount_perc,
                        ABS(COALESCE(discount, 0)) AS line_discount,
                        ABS(COALESCE(cost_price, 0)) AS cost_price,
                        COALESCE(unit, 'EA') AS unit,
                        COALESCE(tax_type, '') AS tax_type,
                        COALESCE(type, 'I') AS line_type
                    FROM tblsaleslines
                    WHERE doc_number = @docNumber AND store = @store AND doc_type = @docType
                    ORDER BY ID;";

                var lines = new List<object>();
                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.AddWithValue("@docNumber", documentNumber);
                    command.Parameters.AddWithValue("@store", storeCode);
                    command.Parameters.AddWithValue("@docType", 1);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        string itemCode = Convert.ToString(reader["item_code"]) ?? string.Empty;
                        decimal quantity = Convert.ToDecimal(reader["quantity"]);
                        if (string.IsNullOrWhiteSpace(itemCode) || quantity <= 0m)
                            continue;

                        lines.Add(new
                        {
                            itemCode,
                            description = Convert.ToString(reader["description"]) ?? string.Empty,
                            quantity,
                            exclPrice = Convert.ToDecimal(reader["excl_price"]),
                            inclusivePrice = Convert.ToDecimal(reader["incl_price"]),
                            taxAmount = Convert.ToDecimal(reader["tax_amount"]),
                            taxPercent = Convert.ToDecimal(reader["tax_per"]),
                            discountPercent = Convert.ToDecimal(reader["discount_perc"]),
                            lineDiscount = Convert.ToDecimal(reader["line_discount"]),
                            costPrice = Allowed(scope, "ERPHideCostPrice") ? 0m : Convert.ToDecimal(reader["cost_price"]),
                            unit = Convert.ToString(reader["unit"]) ?? "EA",
                            taxCode = Convert.ToString(reader["tax_type"]) ?? string.Empty,
                            lineType = Convert.ToString(reader["line_type"]) ?? "I"
                        });
                    }
                }

                if (lines.Count == 0)
                    return Conflict(new { success = false, message = "The selected invoice has no refundable item lines." });

                return Ok(new
                {
                    success = true,
                    invoice,
                    lines
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to recall Tax Invoice {DocumentNumber} for store {StoreCode}.", documentNumber, storeCode);
                return StatusCode(500, new { success = false, message = "Unable to recall the selected invoice. Check the API log for details." });
            }
        }

        /// <summary>
        /// Returns the saved header and lines for reprinting any document type.
        /// GET api/RecallTransaction/print/{documentNumber}?storeCode=001
        /// </summary>
        [HttpGet("print/{documentNumber}")]
        [CompanyOperation("GET", "transaction-reprint", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetDocumentForReprint(
            string documentNumber,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken)
        {
            documentNumber = (documentNumber ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "A document number is required." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });


            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !CompanyAssignedStores.Allows(scope, storeCode))
                return Forbid();

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string headerSql = @"
                    SELECT
                        doc_number, doc_type, COALESCE(doc_desc, '') AS doc_desc,
                        COALESCE(store, @store) AS store, COALESCE(till_num, '') AS till_num,
                        COALESCE(user_id, '') AS user_id, sale_date, sale_time,
                        COALESCE(total_incl, 0) AS total_incl,
                        COALESCE(discount, 0) AS discount,
                        COALESCE(disc_percent, 0) AS disc_percent,
                        COALESCE(total_tax, 0) AS total_tax,
                        COALESCE(customer, '') AS customer,
                        COALESCE(sales_code, '') AS sales_code,
                        COALESCE(total_tender, 0) AS total_tender,
                        COALESCE(cash, 0) AS cash,
                        COALESCE(credit_card, 0) AS credit_card,
                        COALESCE(eft, 0) AS eft,
                        COALESCE(debit_card, 0) AS debit_card,
                        COALESCE(cheque, 0) AS cheque,
                        COALESCE(voucher, 0) AS voucher,
                        COALESCE(account, 0) AS account,
                        COALESCE(change_amnt, 0) AS change_amnt,
                        COALESCE(reference_1, '') AS reference_1
                    FROM tblsalesheader
                    WHERE doc_number = @docNumber AND store = @store
                    LIMIT 2;";

                object? header = null;
                int documentType = -1;
                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    command.Parameters.AddWithValue("@docNumber", documentNumber);
                    command.Parameters.AddWithValue("@store", storeCode);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        documentType = reader["doc_type"] == DBNull.Value ? -1 : Convert.ToInt32(reader["doc_type"]);
                        if (!CanReprint(scope, documentType)) return Forbid();
                        header = new
                        {
                            documentNumber = Convert.ToString(reader["doc_number"]) ?? documentNumber,
                            documentTypeCode = reader["doc_type"] == DBNull.Value ? 0 : Convert.ToInt32(reader["doc_type"]),
                            documentType = Convert.ToString(reader["doc_desc"]) ?? string.Empty,
                            storeCode = Convert.ToString(reader["store"]) ?? storeCode,
                            tillNumber = Convert.ToString(reader["till_num"]) ?? string.Empty,
                            cashier = Convert.ToString(reader["user_id"]) ?? string.Empty,
                            saleDate = reader["sale_date"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(reader["sale_date"]),
                            saleTime = reader["sale_time"] == DBNull.Value ? string.Empty : Convert.ToString(reader["sale_time"]),
                            total = Convert.ToDecimal(reader["total_incl"]),
                            discount = Convert.ToDecimal(reader["discount"]),
                            discountPercent = Convert.ToDecimal(reader["disc_percent"]),
                            tax = Convert.ToDecimal(reader["total_tax"]),
                            customer = Convert.ToString(reader["customer"]) ?? string.Empty,
                            salesRep = Convert.ToString(reader["sales_code"]) ?? string.Empty,
                            totalTender = Convert.ToDecimal(reader["total_tender"]),
                            cash = Convert.ToDecimal(reader["cash"]),
                            creditCard = Convert.ToDecimal(reader["credit_card"]),
                            eft = Convert.ToDecimal(reader["eft"]),
                            debitCard = Convert.ToDecimal(reader["debit_card"]),
                            cheque = Convert.ToDecimal(reader["cheque"]),
                            voucher = Convert.ToDecimal(reader["voucher"]),
                            account = Convert.ToDecimal(reader["account"]),
                            change = Convert.ToDecimal(reader["change_amnt"]),
                            reference = Convert.ToString(reader["reference_1"]) ?? string.Empty
                        };
                        if (await reader.ReadAsync(cancellationToken))
                            return Conflict(new { success = false, message = "Duplicate document headers found." });
                    }
                }

                if (header == null)
                    return NotFound(new { success = false, message = "The selected document was not found for this store." });

                const string linesSql = @"
                    SELECT
                        COALESCE(item_code, '') AS item_code,
                        COALESCE(description, '') AS description,
                        COALESCE(quantity, 0) AS quantity,
                        COALESCE(incl_price, 0) AS incl_price,
                        COALESCE(excl_price, 0) AS excl_price,
                        COALESCE(tax, 0) AS tax_amount,
                        COALESCE(tax_per, 0) AS tax_percent,
                        COALESCE(discount, 0) AS line_discount,
                        COALESCE(discount_perc, 0) AS discount_percent,
                        COALESCE(incl_line_total, 0) AS line_total,
                        COALESCE(unit, 'EA') AS unit
                    FROM tblsaleslines
                    WHERE doc_number = @docNumber AND store = @store AND doc_type = @docType
                    ORDER BY ID;";

                var lines = new List<object>();
                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.AddWithValue("@docNumber", documentNumber);
                    command.Parameters.AddWithValue("@store", storeCode);
                    command.Parameters.AddWithValue("@docType", documentType);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        lines.Add(new
                        {
                            itemCode = Convert.ToString(reader["item_code"]) ?? string.Empty,
                            description = Convert.ToString(reader["description"]) ?? string.Empty,
                            quantity = Convert.ToDecimal(reader["quantity"]),
                            inclusivePrice = Convert.ToDecimal(reader["incl_price"]),
                            exclusivePrice = Convert.ToDecimal(reader["excl_price"]),
                            tax = Convert.ToDecimal(reader["tax_amount"]),
                            taxPercent = Convert.ToDecimal(reader["tax_percent"]),
                            discount = Convert.ToDecimal(reader["line_discount"]),
                            discountPercent = Convert.ToDecimal(reader["discount_percent"]),
                            lineTotal = Convert.ToDecimal(reader["line_total"]),
                            unit = Convert.ToString(reader["unit"]) ?? "EA"
                        });
                    }
                }

                return Ok(new { success = true, header, lines });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load document {DocumentNumber} for reprinting in store {StoreCode}.", documentNumber, storeCode);
                return StatusCode(500, new { success = false, message = "Unable to load the selected document for reprinting. Check the API log for details." });
            }
        }

    }
}
