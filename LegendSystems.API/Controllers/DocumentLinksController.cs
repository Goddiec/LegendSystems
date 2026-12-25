using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public sealed class DocumentLinksController : ControllerBase
    {
        private readonly ILogger<DocumentLinksController> _logger;

        public DocumentLinksController(
            ILogger<DocumentLinksController> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Returns unused quotations (doc_type = 3) for the selected customer and store.
        /// GET api/documentlinks/quotations?customerCode=C001&storeCode=001&search=
        /// </summary>
        [HttpGet("quotations")]
        [CompanyOperation("GET", "document-link-lookup", "customerCode", "storeCode", "search", StoreQuery = "storeCode")]
        public Task<IActionResult> GetQuotations(
            [FromQuery] string customerCode,
            [FromQuery] string storeCode,
            [FromQuery] string? search,
            CancellationToken cancellationToken)
        {
            return GetDocuments(3, true, customerCode, storeCode, search, cancellationToken);
        }

        /// <summary>
        /// Returns Tax Invoices (doc_type = 1) for the selected customer and store.
        /// GET api/documentlinks/invoices?customerCode=C001&storeCode=001&search=
        /// </summary>
        [HttpGet("invoices")]
        [CompanyOperation("GET", "document-link-lookup", "customerCode", "storeCode", "search", StoreQuery = "storeCode")]
        public Task<IActionResult> GetInvoices(
            [FromQuery] string customerCode,
            [FromQuery] string storeCode,
            [FromQuery] string? search,
            CancellationToken cancellationToken)
        {
            return GetDocuments(1, false, customerCode, storeCode, search, cancellationToken);
        }

        /// <summary>
        /// Returns the header and lines for a quotation or Tax Invoice.
        /// documentType must be "quotation" or "invoice".
        /// GET api/documentlinks/{documentNumber}/lines?documentType=quotation&customerCode=C001&storeCode=001
        /// </summary>
        [HttpGet("{documentNumber}/lines")]
        [CompanyOperation("GET", "document-link-lookup", "documentType", "customerCode", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetDocumentLines(
            string documentNumber,
            [FromQuery] string documentType,
            [FromQuery] string customerCode,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken)
        {
            documentNumber = (documentNumber ?? string.Empty).Trim();
            documentType = (documentType ?? string.Empty).Trim().ToLowerInvariant();
            customerCode = (customerCode ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "A document number is required." });

            if (string.IsNullOrWhiteSpace(customerCode))
                return BadRequest(new { success = false, message = "A customer code is required." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });

            int docType = documentType switch
            {
                "quotation" => 3,
                "invoice" => 1,
                _ => 0
            };

            if (docType == 0)
                return BadRequest(new { success = false, message = "Document type must be quotation or invoice." });

            if (!CanReadDocument(docType, storeCode))
                return Forbid();

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                const string headerSql = @"
                    SELECT
                        h.doc_number,
                        h.doc_type,
                        h.store,
                        COALESCE(h.customer, '') AS customer_code,
                        COALESCE(c.Description, '') AS customer_name,
                        h.sale_date,
                        COALESCE(h.reference_1, '') AS reference,
                        COALESCE(h.total_incl, 0) AS total,
                        COALESCE(h.invoice_used, 0) AS invoice_used,
                        COALESCE(h.status, '') AS status
                    FROM tblsalesheader h
                    LEFT JOIN tblcustomers c ON c.Code = h.customer AND c.Store = h.store
                    WHERE h.doc_number = @documentNumber
                      AND h.doc_type = @docType
                      AND h.customer = @customerCode
                      AND h.store = @storeCode
                    LIMIT 1;";

                object? header = null;
                int invoiceUsed = 0;

                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    command.Parameters.AddWithValue("@documentNumber", documentNumber);
                    command.Parameters.AddWithValue("@docType", docType);
                    command.Parameters.AddWithValue("@customerCode", customerCode);
                    command.Parameters.AddWithValue("@storeCode", storeCode);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        invoiceUsed = Convert.ToInt32(reader["invoice_used"]);
                        header = new
                        {
                            documentNumber = Convert.ToString(reader["doc_number"]) ?? documentNumber,
                            documentType = docType == 3 ? "Quotation" : "Tax Invoice",
                            customerCode = Convert.ToString(reader["customer_code"]) ?? string.Empty,
                            customerName = Convert.ToString(reader["customer_name"]) ?? string.Empty,
                            storeCode = Convert.ToString(reader["store"]) ?? storeCode,
                            date = reader["sale_date"] == DBNull.Value
                                ? (DateTime?)null
                                : Convert.ToDateTime(reader["sale_date"]),
                            reference = Convert.ToString(reader["reference"]) ?? string.Empty,
                            total = Convert.ToDecimal(reader["total"]),
                            invoiceUsed,
                            status = Convert.ToString(reader["status"]) ?? string.Empty
                        };
                    }
                }

                if (header == null)
                    return NotFound(new { success = false, message = "The selected document was not found for this customer and store." });

                const string linesSql = @"
                    SELECT
                        ID AS line_id,
                        COALESCE(item_code, '') AS item_code,
                        COALESCE(description, '') AS description,
                        COALESCE(unit, 'EA') AS unit,
                        ABS(COALESCE(quantity, 0)) AS quantity,
                        ABS(COALESCE(excl_price, 0)) AS excl_price,
                        ABS(COALESCE(incl_price, 0)) AS incl_price,
                        ABS(COALESCE(tax, 0)) AS tax_amount,
                        COALESCE(tax_per, 0) AS tax_percent,
                        COALESCE(discount_perc, 0) AS discount_percent,
                        ABS(COALESCE(discount, 0)) AS line_discount,
                        ABS(COALESCE(cost_price, 0)) AS cost_price,
                        COALESCE(tax_type, '') AS tax_code,
                        COALESCE(type, 'I') AS line_type,
                        ABS(COALESCE(link_qty, 0)) AS previously_linked,
                        ABS(COALESCE(qty_left, 0)) AS stored_outstanding
                    FROM tblsaleslines
                    WHERE doc_number = @documentNumber
                      AND store = @storeCode
                      AND doc_type = @docType
                      AND customer = @customerCode
                    ORDER BY ID;";

                var lines = new List<object>();

                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.AddWithValue("@documentNumber", documentNumber);
                    command.Parameters.AddWithValue("@storeCode", storeCode);
                    command.Parameters.AddWithValue("@docType", docType);
                    command.Parameters.AddWithValue("@customerCode", customerCode);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        decimal quantity = Convert.ToDecimal(reader["quantity"]);
                        decimal previouslyLinked = Convert.ToDecimal(reader["previously_linked"]);
                        decimal storedOutstanding = Convert.ToDecimal(reader["stored_outstanding"]);
                        decimal outstanding = docType == 3
                            ? Math.Max(0m, quantity - previouslyLinked)
                            : quantity;

                        lines.Add(new
                        {
                            lineId = Convert.ToInt32(reader["line_id"]),
                            itemCode = Convert.ToString(reader["item_code"]) ?? string.Empty,
                            description = Convert.ToString(reader["description"]) ?? string.Empty,
                            unit = Convert.ToString(reader["unit"]) ?? "EA",
                            quantity,
                            quotedQty = quantity,
                            previouslyInvoiced = previouslyLinked,
                            outstandingQty = outstanding,
                            exclPrice = Convert.ToDecimal(reader["excl_price"]),
                            inclPrice = Convert.ToDecimal(reader["incl_price"]),
                            taxAmount = Convert.ToDecimal(reader["tax_amount"]),
                            taxPercent = Convert.ToDecimal(reader["tax_percent"]),
                            discountPercent = Convert.ToDecimal(reader["discount_percent"]),
                            lineDiscount = Convert.ToDecimal(reader["line_discount"]),
                            costPrice = Convert.ToDecimal(reader["cost_price"]),
                            taxCode = Convert.ToString(reader["tax_code"]) ?? string.Empty,
                            lineType = Convert.ToString(reader["line_type"]) ?? "I"
                        });
                    }
                }

                return Ok(new { success = true, document = header, lines });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to load linked document {DocumentNumber} for customer {CustomerCode} and store {StoreCode}.",
                    documentNumber,
                    customerCode,
                    storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load the selected document. Check the API log for details."
                });
            }
        }

        private async Task<IActionResult> GetDocuments(
            int docType,
            bool unusedQuotationsOnly,
            string customerCode,
            string storeCode,
            string? search,
            CancellationToken cancellationToken)
        {
            customerCode = (customerCode ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();
            search = (search ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(customerCode))
                return BadRequest(new { success = false, message = "A customer code is required." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });

            if (!CanReadDocument(docType, storeCode))
                return Forbid();

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                // Keep partially invoiced quotations searchable. Fully processed
                // quotations are excluded by their calculated outstanding quantity below.
                string quotationFilter = unusedQuotationsOnly
                    ? @" AND EXISTS (
                            SELECT 1
                            FROM tblsaleslines ql
                            WHERE ql.doc_number = h.doc_number
                                  AND ql.store = h.store
                                  AND ql.doc_type = h.doc_type
                                  AND ql.customer = h.customer
                              AND GREATEST(ABS(COALESCE(ql.quantity, 0)) - ABS(COALESCE(ql.link_qty, 0)), 0) > 0
                        ) "
                    : string.Empty;

                string searchFilter = string.IsNullOrWhiteSpace(search)
                    ? string.Empty
                    : @" AND (
                            h.doc_number LIKE @search
                            OR COALESCE(h.reference_1, '') LIKE @search
                            OR COALESCE(h.reference_2, '') LIKE @search
                            OR COALESCE(c.Description, '') LIKE @search
                        ) ";

                string sql = $@"
                    SELECT
                        h.doc_number,
                        h.doc_type,
                        h.sale_date,
                        COALESCE(h.customer, '') AS customer_code,
                        COALESCE(c.Description, '') AS customer_name,
                        COALESCE(h.reference_1, '') AS reference,
                        COALESCE(h.total_incl, 0) AS total,
                        CASE
                            WHEN @docType = 3 THEN COALESCE((
                                SELECT SUM(
                                    (
                                        CASE
                                            WHEN COALESCE(sl.qty_left, 0) > 0
                                                THEN LEAST(ABS(sl.qty_left), ABS(sl.quantity))
                                            ELSE GREATEST(ABS(sl.quantity) - ABS(COALESCE(sl.link_qty, 0)), 0)
                                        END
                                    ) * ABS(COALESCE(sl.incl_price, 0))
                                )
                                FROM tblsaleslines sl
                                WHERE sl.doc_number = h.doc_number
                                  AND sl.store = h.store
                                  AND sl.doc_type = h.doc_type
                                  AND sl.customer = h.customer
                            ), 0)
                            ELSE COALESCE(h.total_incl, 0)
                        END AS outstanding,
                        COALESCE(h.status, '') AS status,
                        COALESCE(h.invoice_used, 0) AS invoice_used
                    FROM tblsalesheader h
                    LEFT JOIN tblcustomers c ON c.Code = h.customer AND c.Store = h.store
                    WHERE h.doc_type = @docType
                      AND h.customer = @customerCode
                      AND h.store = @storeCode
                      {quotationFilter}
                      {searchFilter}
                    ORDER BY h.sale_date DESC, h.ID DESC
                    LIMIT 250;";

                var documents = new List<object>();

                await using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@docType", docType);
                    command.Parameters.AddWithValue("@customerCode", customerCode);
                    command.Parameters.AddWithValue("@storeCode", storeCode);

                    if (!string.IsNullOrWhiteSpace(search))
                        command.Parameters.AddWithValue("@search", "%" + search + "%");

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        documents.Add(new
                        {
                            id = Convert.ToString(reader["doc_number"]) ?? string.Empty,
                            documentNumber = Convert.ToString(reader["doc_number"]) ?? string.Empty,
                            documentType = docType == 3 ? "Quotation" : "Tax Invoice",
                            date = reader["sale_date"] == DBNull.Value
                                ? string.Empty
                                : Convert.ToDateTime(reader["sale_date"]).ToString("yyyy-MM-dd"),
                            customerCode = Convert.ToString(reader["customer_code"]) ?? string.Empty,
                            customerName = Convert.ToString(reader["customer_name"]) ?? string.Empty,
                            reference = Convert.ToString(reader["reference"]) ?? string.Empty,
                            total = Convert.ToDecimal(reader["total"]),
                            outstanding = Convert.ToDecimal(reader["outstanding"]),
                            status = Convert.ToString(reader["status"]) ?? string.Empty,
                            invoiceUsed = Convert.ToInt32(reader["invoice_used"])
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    documentType = docType == 3 ? "Quotation" : "Tax Invoice",
                    count = documents.Count,
                    data = documents
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to search linked documents of type {DocumentType} for customer {CustomerCode} and store {StoreCode}.",
                    docType,
                    customerCode,
                    storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to search documents. Check the API log for details."
                });
            }
        }

        private bool CanReadDocument(int docType, string storeCode)
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope ||
                !scope.Stores.Contains(storeCode, StringComparer.Ordinal)) return false;
            bool Allowed(string name) => scope.Permissions.TryGetValue(name, out var value) && value == 1;
            return docType switch
            {
                3 => Allowed("ERPTaxinvoice") || Allowed("ERPSalesOrder") || Allowed("ERPQuotation"),
                1 => Allowed("ERPCreditNote") || Allowed("ERPCopyInvoice") || Allowed("ERPEditTaxInvoice"),
                _ => false
            };
        }
    }
}
