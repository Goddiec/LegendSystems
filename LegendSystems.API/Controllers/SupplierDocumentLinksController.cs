using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/supplierdocumentlinks")]
    [Authorize]
    public sealed class SupplierDocumentLinksController : ControllerBase
    {
        private readonly ILogger<SupplierDocumentLinksController> _logger;

        public SupplierDocumentLinksController(
            ILogger<SupplierDocumentLinksController> logger)
        {
            _logger = logger;
        }

        // GET api/supplierdocumentlinks/documents?documentType=Purchase Order&supplierCode=S001&storeCode=001
        [HttpGet("documents")]
        [CompanyOperation("GET", "purchase-document-read", "documentType", "supplierCode", "storeCode", "search", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetDocuments(
            [FromQuery] string documentType,
            [FromQuery] string supplierCode,
            [FromQuery] string storeCode,
            [FromQuery] string? search,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return StatusCode(403);

            documentType = (documentType ?? string.Empty).Trim();
            supplierCode = (supplierCode ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();
            search = (search ?? string.Empty).Trim();

            int docType = GetSourceDocType(documentType);
            if (docType == 0)
                return BadRequest(new { success = false, message = "Only Purchase Order and Goods Received Voucher source documents are supported." });

            if (string.IsNullOrWhiteSpace(supplierCode))
                return BadRequest(new { success = false, message = "A supplier code is required." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!CompanyAssignedStores.Allows(scope, storeCode) ||
                !(docType == 12 ? Allowed(scope, "ERPPurchaseOrder") || Allowed(scope, "ERPGRN")
                                : Allowed(scope, "ERPGRN") || Allowed(scope, "ERPSupplierInvoice") || Allowed(scope, "ERPReturnDebit")))
                return StatusCode(403);



            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateCompanyConnection, cancellationToken);

                string searchFilter = string.IsNullOrWhiteSpace(search)
                    ? string.Empty
                    : @" AND (
                            h.doc_number LIKE @search
                            OR COALESCE(h.reference_1, '') LIKE @search
                            OR COALESCE(h.reference_2, '') LIKE @search
                        ) ";

                string sql = $@"
                    SELECT
                        h.doc_number,
                        h.sale_date,
                        COALESCE(h.supplier_num, '') AS supplier_code,
                        COALESCE(h.reference_1, '') AS reference,
                        COALESCE(h.total_incl, 0) AS total,
                        COALESCE(h.status, '') AS status
                    FROM tblsalesheader h
                    WHERE h.doc_type = @docType
                      AND h.supplier_num = @supplierCode
                      AND h.store = @storeCode
                      AND (@docType NOT IN (12, 13) OR COALESCE(h.invoice_used, 0) = 0)
                      {searchFilter}
                    ORDER BY h.sale_date DESC, h.ID DESC
                    LIMIT 250;";

                var documents = new List<object>();
                await using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@docType", docType);
                    command.Parameters.AddWithValue("@supplierCode", supplierCode);
                    command.Parameters.AddWithValue("@storeCode", storeCode);
                    if (!string.IsNullOrWhiteSpace(search))
                        command.Parameters.AddWithValue("@search", "%" + search + "%");

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        documents.Add(new
                        {
                            documentNumber = Convert.ToString(reader["doc_number"]) ?? string.Empty,
                            documentType,
                            date = reader["sale_date"] == DBNull.Value
                                ? string.Empty
                                : Convert.ToDateTime(reader["sale_date"]).ToString("yyyy-MM-dd"),
                            supplierCode = Convert.ToString(reader["supplier_code"]) ?? string.Empty,
                            reference = Convert.ToString(reader["reference"]) ?? string.Empty,
                            total = Convert.ToDecimal(reader["total"]),
                            status = Convert.ToString(reader["status"]) ?? string.Empty
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    documentType,
                    count = documents.Count,
                    data = documents
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to search supplier source documents of type {DocumentType} for supplier {SupplierCode} and store {StoreCode}.",
                    documentType, supplierCode, storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to search supplier documents. Check the API log for details."
                });
            }
        }

        // GET api/supplierdocumentlinks/{documentNumber}/lines?documentType=Goods Received Voucher&supplierCode=S001&storeCode=001
        [HttpGet("{documentNumber}/lines")]
        [CompanyOperation("GET", "purchase-document-read", "documentType", "supplierCode", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetDocumentLines(
            string documentNumber,
            [FromQuery] string documentType,
            [FromQuery] string supplierCode,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return StatusCode(403);

            documentNumber = (documentNumber ?? string.Empty).Trim();
            documentType = (documentType ?? string.Empty).Trim();
            supplierCode = (supplierCode ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            int docType = GetSourceDocType(documentType);
            if (docType == 0)
                return BadRequest(new { success = false, message = "Only Purchase Order and Goods Received Voucher source documents are supported." });

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "A document number is required." });

            if (string.IsNullOrWhiteSpace(supplierCode))
                return BadRequest(new { success = false, message = "A supplier code is required." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!CompanyAssignedStores.Allows(scope, storeCode) ||
                !(docType == 12 ? Allowed(scope, "ERPPurchaseOrder") || Allowed(scope, "ERPGRN")
                                : Allowed(scope, "ERPGRN") || Allowed(scope, "ERPSupplierInvoice") || Allowed(scope, "ERPReturnDebit")))
                return StatusCode(403);



            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateCompanyConnection, cancellationToken);

                const string headerSql = @"
                    SELECT doc_number
                    FROM tblsalesheader
                    WHERE doc_number = @documentNumber
                      AND doc_type = @docType
                      AND supplier_num = @supplierCode
                      AND store = @storeCode
                      AND (@docType NOT IN (12, 13) OR COALESCE(invoice_used, 0) = 0)
                    LIMIT 2;";

                await using (var headerCommand = new MySqlCommand(headerSql, connection))
                {
                    headerCommand.Parameters.AddWithValue("@documentNumber", documentNumber);
                    headerCommand.Parameters.AddWithValue("@docType", docType);
                    headerCommand.Parameters.AddWithValue("@supplierCode", supplierCode);
                    headerCommand.Parameters.AddWithValue("@storeCode", storeCode);

                    await using var headerReader = await headerCommand.ExecuteReaderAsync(cancellationToken);
                    if (!await headerReader.ReadAsync(cancellationToken))
                        return NotFound(new { success = false, message = "The selected source document was not found for this supplier and store." });
                    if (await headerReader.ReadAsync(cancellationToken)) return Conflict(new { success = false, message = "Duplicate source documents found." });
                }

                const string linesSql = @"
                    SELECT
                        ID AS line_id,
                        COALESCE(item_code, '') AS item_code,
                        COALESCE(description, '') AS description,
                        COALESCE(unit, 'EA') AS unit,
                        ABS(COALESCE(quantity, 0)) AS quantity,
                        ABS(COALESCE(excl_price, 0)) AS excl_price,
                        ABS(COALESCE(incl_price, 0)) AS incl_price,
                        COALESCE(tax_per, 0) AS tax_percent,
                        COALESCE(discount_perc, 0) AS discount_percent,
                        ABS(COALESCE(cost_price, 0)) AS cost_price,
                        COALESCE(tax_type, '') AS tax_code,
                        COALESCE(type, 'I') AS line_type,
                        ABS(COALESCE(link_qty, 0)) AS previously_linked,
                        ABS(COALESCE(qty_left, 0)) AS stored_outstanding
                    FROM tblsaleslines
                    WHERE doc_number = @documentNumber AND store = @storeCode
                      AND doc_type = @docType AND supplier = @supplierCode
                    ORDER BY ID;";

                var lines = new List<object>();
                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.AddWithValue("@documentNumber", documentNumber);
                    command.Parameters.AddWithValue("@storeCode", storeCode);
                    command.Parameters.AddWithValue("@docType", docType);
                    command.Parameters.AddWithValue("@supplierCode", supplierCode);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        decimal quantity = Convert.ToDecimal(reader["quantity"]);
                        decimal previouslyLinked = Convert.ToDecimal(reader["previously_linked"]);
                        decimal storedOutstanding = Convert.ToDecimal(reader["stored_outstanding"]);
                        decimal outstanding = storedOutstanding > 0m
                            ? Math.Min(storedOutstanding, quantity)
                            : Math.Max(0m, quantity - previouslyLinked);

                        lines.Add(new
                        {
                            lineId = Convert.ToInt32(reader["line_id"]),
                            itemCode = Convert.ToString(reader["item_code"]) ?? string.Empty,
                            description = Convert.ToString(reader["description"]) ?? string.Empty,
                            unit = Convert.ToString(reader["unit"]) ?? "EA",
                            quantity,
                            previouslyLinked,
                            outstandingQty = outstanding,
                            unitPrice = Convert.ToDecimal(reader["excl_price"]),
                            inclPrice = Convert.ToDecimal(reader["incl_price"]),
                            taxPercent = Convert.ToDecimal(reader["tax_percent"]),
                            discountPercent = Convert.ToDecimal(reader["discount_percent"]),
                            costPrice = Convert.ToDecimal(reader["cost_price"]),
                            taxCode = Convert.ToString(reader["tax_code"]) ?? string.Empty,
                            lineType = Convert.ToString(reader["line_type"]) ?? "I"
                        });
                    }
                }

                return Ok(new { success = true, documentNumber, documentType, lines });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to load supplier source document {DocumentNumber} for supplier {SupplierCode} and store {StoreCode}.",
                    documentNumber, supplierCode, storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load supplier document lines. Check the API log for details."
                });
            }
        }


        // POST api/supplierdocumentlinks/purchase-order/complete
        // Call this only after the GRV has been saved successfully.
        // The PO is marked invoice_used = 1 only when all its quantities have been received.
        [HttpPost("purchase-order/complete")]
        public IActionResult CompletePurchaseOrder([FromBody] CompletePurchaseOrderRequest request, CancellationToken cancellationToken)
            => StatusCode(403, new { success = false, message = "Purchase order completion is restricted pending GRV transaction validation." });

        private async Task<IActionResult> CompletePurchaseOrderCore(
            [FromBody] CompletePurchaseOrderRequest request,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return StatusCode(403);

            string documentNumber = (request.DocumentNumber ?? string.Empty).Trim();
            string supplierCode = (request.SupplierCode ?? string.Empty).Trim();
            string storeCode = (request.StoreCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber) ||
                string.IsNullOrWhiteSpace(supplierCode) ||
                storeCode.Length != 3)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A purchase order number, supplier code and valid store code are required."
                });
            }



            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateCompanyConnection, cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                // Use the same outstanding-quantity fallback as the document-lines endpoint.
                const string outstandingSql = @"
                    SELECT COUNT(*)
                    FROM tblsaleslines l
                    INNER JOIN tblsalesheader h ON h.doc_number = l.doc_number
                    WHERE l.doc_number = @documentNumber
                      AND h.doc_type = 12
                      AND h.supplier_num = @supplierCode
                      AND h.store = @storeCode
                      AND (
                          CASE
                              WHEN COALESCE(l.qty_left, 0) > 0
                                  THEN COALESCE(l.qty_left, 0)
                              ELSE GREATEST(0, ABS(COALESCE(l.quantity, 0)) - ABS(COALESCE(l.link_qty, 0)))
                          END
                      ) > 0;";

                await using var outstandingCommand = new MySqlCommand(outstandingSql, connection, transaction);
                outstandingCommand.Parameters.AddWithValue("@documentNumber", documentNumber);
                outstandingCommand.Parameters.AddWithValue("@supplierCode", supplierCode);
                outstandingCommand.Parameters.AddWithValue("@storeCode", storeCode);
                int backOrderLines = Convert.ToInt32(await outstandingCommand.ExecuteScalarAsync(cancellationToken));

                if (backOrderLines > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Ok(new
                    {
                        success = true,
                        invoiceUsed = false,
                        hasBackOrder = true,
                        message = "The purchase order still has outstanding quantities and remains available for further goods receipts."
                    });
                }

                const string updateSql = @"
                    UPDATE tblsalesheader
                    SET invoice_used = 1
                    WHERE doc_number = @documentNumber;";

                await using var updateCommand = new MySqlCommand(updateSql, connection, transaction);
                updateCommand.Parameters.AddWithValue("@documentNumber", documentNumber);
                updateCommand.Parameters.AddWithValue("@supplierCode", supplierCode);
                updateCommand.Parameters.AddWithValue("@storeCode", storeCode);
                int updated = await updateCommand.ExecuteNonQueryAsync(cancellationToken);

                if (updated == 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return NotFound(new
                    {
                        success = false,
                        message = "The open purchase order could not be found for this supplier and store, or it has already been completed."
                    });
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    invoiceUsed = true,
                    hasBackOrder = false,
                    message = "The purchase order has been fully received and marked as used."
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to complete purchase order {DocumentNumber} for supplier {SupplierCode} and store {StoreCode}.",
                    documentNumber, supplierCode, storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to update the purchase order status. Check the API log for details."
                });
            }
        }

        public sealed class CompletePurchaseOrderRequest
        {
            public string? DocumentNumber { get; set; }
            public string? SupplierCode { get; set; }
            public string? StoreCode { get; set; }
        }

        private static int GetSourceDocType(string documentType)
        {
            return documentType.Trim().ToLowerInvariant() switch
            {
                "purchase order" => 12,
                "goods received voucher" => 13,
                "grv" => 13,
                _ => 0
            };
        }


        private static bool Allowed(CompanyScope scope, string permission) =>
            scope.Permissions.TryGetValue(permission, out var value) && value == 1;

        private MySqlConnection CreateCompanyConnection() =>
            throw new InvalidOperationException("A central company session is required.");
    }
}
