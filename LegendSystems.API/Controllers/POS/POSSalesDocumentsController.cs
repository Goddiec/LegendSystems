using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Data;



namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/sales-documents")]
    [Authorize]
    public sealed class POSSalesDocumentsController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<POSSalesDocumentsController> _logger;

        public POSSalesDocumentsController(
            ILogger<POSSalesDocumentsController> logger)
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
                context.Result = new StatusCodeResult(403);
                return;
            }
            await next();
        }

        private CompanyScope Scope => CompanyAssignedStores.Resolve(HttpContext)
            ?? throw new UnauthorizedAccessException("A central company session is required.");

        private bool Allowed(string permission) =>
            Scope.Permissions.TryGetValue(permission, out var value) && value == 1;

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        /// <summary>
        /// Loads a completed tax invoice for POS returns/exchanges, including quantities
        /// already credited on Credit Notes linked through tblsalesheader.reference_1.
        /// GET api/sales-documents/original-invoice/{documentNumber}?storeCode=001
        /// </summary>
        [HttpGet("original-invoice/{documentNumber}")]
        [CompanyOperation("GET", "transaction-recall", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetOriginalInvoice(
            string documentNumber,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken)
        {
            documentNumber = (documentNumber ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "Enter the original invoice number." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });


            if ((!Allowed("ERPCreditNote") && !Allowed("POSCreditNote")) ||
                !CompanyAssignedStores.Allows(Scope, storeCode))
                return StatusCode(403);

            await using var connection = await OpenConnectionAsync(cancellationToken);

            const string headerSql = @"
                SELECT doc_number, doc_type, store, customer, sale_date,
                       COALESCE(total_incl, 0) AS total_incl,
                       COALESCE(status, '') AS status
                FROM tblsalesheader
                WHERE doc_number = @docNumber
                  AND store = @store
                  AND doc_type = 1
                LIMIT 2;";

            object? invoice = null;
            string customerCode = string.Empty;
            await using (var command = new MySqlCommand(headerSql, connection))
            {
                command.Parameters.AddWithValue("@docNumber", documentNumber);
                command.Parameters.AddWithValue("@store", storeCode);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    customerCode = Convert.ToString(reader["customer"]) ?? string.Empty;
                    invoice = new
                    {
                        documentNumber = Convert.ToString(reader["doc_number"]) ?? documentNumber,
                        storeCode = Convert.ToString(reader["store"]) ?? storeCode,
                        customerCode,
                        saleDate = Convert.ToDateTime(reader["sale_date"]),
                        total = Convert.ToDecimal(reader["total_incl"]),
                        status = Convert.ToString(reader["status"]) ?? string.Empty
                    };
                    if (await reader.ReadAsync(cancellationToken)) return Conflict(new { success = false, message = "Duplicate invoice headers." });
                }
            }

            if (invoice == null)
                return NotFound(new { success = false, message = "The original Tax Invoice was not found for this store. Only a valid Tax Invoice can be used for returns." });

            const string invoiceScope = " AND l.store = @store AND l.doc_type = 1 AND l.customer = @customer";
            const string returnScope = " AND rl.store = rh.store AND rl.doc_type = rh.doc_type AND rl.customer = rh.customer";
            var linesSql = $@"
                SELECT
                    l.item_code,
                    COALESCE(l.description, '') AS description,
                    ABS(COALESCE(l.quantity, 0)) AS quantity,
                    ABS(COALESCE(l.incl_price, 0)) AS incl_price,
                    COALESCE(l.tax_per, 0) AS tax_per,
                    COALESCE(l.discount_perc, 0) AS discount_perc,
                    COALESCE(l.cost_price, 0) AS cost_price,
                    COALESCE(l.unit, 'EA') AS unit,
                    COALESCE(l.tax_type, '') AS tax_type,
                    COALESCE((
                        SELECT SUM(ABS(COALESCE(rl.quantity, 0)))
                        FROM tblsalesheader rh
                        INNER JOIN tblsaleslines rl ON rl.doc_number = rh.doc_number{returnScope}
                        WHERE rh.doc_type = 2
                          AND rh.store = @store
                          AND rh.reference_1 = @docNumber
                          AND rh.customer = @customer
                          AND rl.item_code = l.item_code
                    ), 0) AS returned_quantity
                FROM tblsaleslines l
                WHERE l.doc_number = @docNumber
                  AND COALESCE(l.type, 'I') = 'I'{invoiceScope}
                ORDER BY l.item_code;";

            var lines = new List<object>();
            await using (var command = new MySqlCommand(linesSql, connection))
            {
                command.Parameters.AddWithValue("@docNumber", documentNumber);
                command.Parameters.AddWithValue("@store", storeCode);
                command.Parameters.AddWithValue("@customer", customerCode);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    decimal sold = Convert.ToDecimal(reader["quantity"]);
                    decimal returned = Convert.ToDecimal(reader["returned_quantity"]);
                    lines.Add(new
                    {
                        itemCode = Convert.ToString(reader["item_code"]) ?? string.Empty,
                        description = Convert.ToString(reader["description"]) ?? string.Empty,
                        quantity = sold,
                        returnedQuantity = returned,
                        returnableQuantity = Math.Max(0m, sold - returned),
                        inclusivePrice = Convert.ToDecimal(reader["incl_price"]),
                        taxPercent = Convert.ToDecimal(reader["tax_per"]),
                        discountPercent = Convert.ToDecimal(reader["discount_perc"]),
                        costPrice = Allowed("ERPHideCostPrice") ? 0m : Convert.ToDecimal(reader["cost_price"]),
                        unit = Convert.ToString(reader["unit"]) ?? "EA",
                        taxCode = Convert.ToString(reader["tax_type"]) ?? string.Empty
                    });
                }
            }

            return Ok(new { success = true, invoice, lines });
        }

        /// <summary>Loads exactly one saved sales document and its lines for printing.
        /// GET api/sales-documents/print/{documentNumber}?docType=1&amp;storeCode=001
        /// </summary>
        [HttpGet("print/{documentNumber}")]
        [CompanyOperation("GET", "sales-document-pdf", "docType", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetDocumentForPrint(
            string documentNumber,
            [FromQuery] int docType,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken)
        {
            documentNumber = (documentNumber ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "A document number is required." });
            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!DocumentTypes.ContainsKey(docType))
                return BadRequest(new { success = false, message = "Unsupported document type." });

            // Final document type values are 1, 2, 3 and 4. Tax invoices may
            // also be stored as 210 while pending; do not match other document types.
            string allowedTypes = docType switch
            {
                1 => "1,110,210",
                2 => "2,120,220",
                3 => "3",
                4 => "4",
                _ => "-1"
            };

            if (!LegendSystems.API.Reports.PrintingDocuments.CanPrint(Scope, docType) ||
                !CompanyAssignedStores.Allows(Scope, storeCode))
                return StatusCode(403);

            await using var connection = await OpenConnectionAsync(cancellationToken);

            object? header = null;
            int persistedType = 0;
            string printCustomer = string.Empty;
            const string headerSql = @"SELECT * FROM tblsalesheader
                WHERE doc_number = @docNumber AND store = @store
                  AND FIND_IN_SET(CAST(doc_type AS CHAR), @allowedTypes) > 0
                LIMIT 2;";
            await using (var command = new MySqlCommand(headerSql, connection))
            {
                command.Parameters.AddWithValue("@docNumber", documentNumber);
                command.Parameters.AddWithValue("@store", storeCode);
                command.Parameters.AddWithValue("@allowedTypes", allowedTypes);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    var values = new Dictionary<string, object?>();
                    for (int i = 0; i < reader.FieldCount; i++)
                        values[reader.GetName(i)] = await reader.IsDBNullAsync(i, cancellationToken) ? null : reader.GetValue(i);
                    persistedType = Convert.ToInt32(reader["doc_type"]);
                    printCustomer = Convert.ToString(reader["customer"]) ?? string.Empty;
                    if (Allowed("ERPHideCostPrice")) values["total_cost"] = 0m;
                    header = values;
                    if (await reader.ReadAsync(cancellationToken)) return Conflict(new { success = false, message = "Duplicate document headers." });
                }
            }

            if (header == null)
                return NotFound(new { success = false, message = "The requested document was not found for this store and document type." });

            var lines = new List<Dictionary<string, object?>>();
            const string linesSql = @"SELECT * FROM tblsaleslines
                WHERE doc_number = @docNumber
                  AND store = @store
                  AND doc_type = @persistedType AND COALESCE(customer, '') = @customer
                ORDER BY ID;";
            await using (var command = new MySqlCommand(linesSql, connection))
            {
                command.Parameters.AddWithValue("@docNumber", documentNumber);
                command.Parameters.AddWithValue("@store", storeCode);
                command.Parameters.AddWithValue("@persistedType", persistedType);
                command.Parameters.AddWithValue("@customer", printCustomer);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var values = new Dictionary<string, object?>();
                    for (int i = 0; i < reader.FieldCount; i++)
                        values[reader.GetName(i)] = await reader.IsDBNullAsync(i, cancellationToken) ? null : reader.GetValue(i);
                    if (Allowed("ERPHideCostPrice")) values["cost_price"] = 0m;
                    lines.Add(values);
                }
            }

            return Ok(new { success = true, documentNumber, documentType = docType, storeCode, header, lines });
        }

        /// <summary>
        /// Creates a new quotation / tax invoice / credit note / sales order,
        /// or replaces the lines of an existing pending document.
        /// POST api/sales-documents/save
        /// </summary>
        [HttpPost("save")]
        [CompanyOperation("POST", "sales-document-save", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public async Task<IActionResult> Save([FromBody] SaveSalesDocumentRequest request, CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "A document payload is required." });
            string permission = request.DocType switch
            {
                1 => "ERPTaxinvoice",
                2 => "ERPCreditNote",
                3 => "ERPQuotation",
                4 => "ERPSalesOrder",
                _ => string.Empty
            };
            if (permission.Length == 0)
                return BadRequest(new { success = false, message = "Unsupported document type." });
            if (!Allowed(permission))
                return StatusCode(403, new { success = false, message = "You do not have permission to save this document type." });

            request.StoreCode = (request.StoreCode ?? string.Empty).Trim();
            if (request.StoreCode.Length != 3 || !CompanyAssignedStores.Allows(Scope, request.StoreCode))
                return StatusCode(403, new { success = false, message = "You do not have access to the selected store." });

            if (request.Lines == null || request.Lines.Count == 0)
                return BadRequest(new { success = false, message = "Add at least one item before saving." });

            foreach (var line in request.Lines)
            {
                if (line == null)
                    return BadRequest(new { success = false, message = "Invalid document line." });
                line.StoreCode = string.IsNullOrWhiteSpace(line.StoreCode) ? request.StoreCode : line.StoreCode.Trim();
                if (!string.Equals(line.StoreCode, request.StoreCode, StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = "Document lines must belong to the selected store." });
                if (request.DocType == 3 && (!string.IsNullOrWhiteSpace(line.SourceDocumentNumber) || line.SourceDocumentLineId != 0 ||
                    !string.IsNullOrWhiteSpace(line.SourceDocumentType)))
                    return BadRequest(new { success = false, message = "Source document allocations are not supported on quotations." });
            }

            if (request.DocType == 3) request.ChangeAmount = 0m;
            return await SaveCore(request, cancellationToken);
        }

        private async Task<IActionResult> SaveCore(
            [FromBody] SaveSalesDocumentRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "A document payload is required." });

            request.StoreCode = (request.StoreCode ?? string.Empty).Trim();
            request.CustomerCode = (request.CustomerCode ?? string.Empty).Trim();
            request.ExistingDocumentNumber = (request.ExistingDocumentNumber ?? string.Empty).Trim();

            if (request.StoreCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });

            if (string.IsNullOrWhiteSpace(request.CustomerCode))
                return BadRequest(new { success = false, message = "Select a customer before saving this document." });

            if (!DocumentTypes.TryGetValue(request.DocType, out var docInfo))
                return BadRequest(new { success = false, message = "Unsupported document type. Use 1=Tax Invoice, 2=Credit Note, 3=Quotation or 4=Sales Order." });

            if (request.Lines == null || request.Lines.Count == 0)
                return BadRequest(new { success = false, message = "Add at least one item before saving." });

            // tblsaleslines.type stores the line category:
            // I = Inventory Item, G = General Ledger, R = Remark.
            foreach (var line in request.Lines)
            {
                line.LineType = (line.LineType ?? "I").Trim().ToUpperInvariant();
                if (line.LineType != "I" && line.LineType != "G" && line.LineType != "R")
                    return BadRequest(new { success = false, message = "Invalid line type. Use I=Inventory Item, G=General Ledger or R=Remark." });
            }

            // Mixed Tax Invoices may contain normal sale lines (positive quantity/price)
            // and return lines (negative quantity/price). The signs must match so the
            // returned unit prices are stored as negative values without reversing the
            // signed line totals.
            if (request.Lines.Any(x =>
                string.IsNullOrWhiteSpace(x.ItemCode) ||
                x.Quantity == 0 ||
                (x.Quantity > 0 && x.ExclPrice < 0) ||
                (x.Quantity < 0 && x.ExclPrice > 0) ||
                x.TaxPercent < 0 ||
                x.DiscountPercent < 0 ||
                x.DiscountPercent > 100))
                return BadRequest(new { success = false, message = "One or more invoice lines contain invalid item, quantity, price, VAT or discount values." });


            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            try
            {
                string documentNumber;

                // Credit Notes are created directly when Update [F3] is pressed.
                // They are not first saved as pending documents, so they must not
                // enter the existing-document update/verification path. The API
                // allocates a fresh Credit Note number and inserts its header below.
                bool isCreditNote = request.DocType == 2;
                bool isUpdate = !isCreditNote &&
                                !string.IsNullOrWhiteSpace(request.ExistingDocumentNumber);

                // When a pending Tax Invoice is reopened, the browser may not have
                // the hidden quotation-link data in its grid. Restore that metadata
                // from the pending document before its lines are replaced.
                if (isUpdate && request.DocType == 1)
                {
                    await RestoreSourceLinksForPendingDocumentAsync(
                        connection, transaction, request.ExistingDocumentNumber,
                        request.Lines, request.StoreCode, request.CustomerCode, cancellationToken);
                }

                // New Tax Invoices remain pending as 210. Credit Notes are never
                // newly inserted; Update finalises an existing pending Credit Note as 2.
                int persistedDocType = (isCreditNote || request.FinaliseDocument)
                    ? docInfo.FinalDocType
                    : docInfo.StoredDocType;

                var now = DateTime.Now;
                var saleDate = request.SaleDate?.Date ?? now.Date;
                var saleTime = now.TimeOfDay;
                var userId = GetUserId(request.UserId);

                // The totals are calculated by the API from the actual line values being saved.
                var calculatedLines = request.Lines.Select(line => CalculateLine(line)).ToList();
                decimal linesExcl = calculatedLines.Sum(x => x.LineExclAfterDiscount);
                decimal linesTax = calculatedLines.Sum(x => x.TaxAmount);
                decimal linesIncl = calculatedLines.Sum(x => x.LineInclAfterDiscount);
                decimal totalCost = calculatedLines.Sum(x => x.CostPrice * x.Quantity);
                decimal documentDiscount = Math.Max(0m, request.DocumentDiscount);
                decimal documentDiscountPercent = Math.Max(0m, request.DocumentDiscountPercent);

                if (documentDiscount > linesIncl)
                    return BadRequest(new { success = false, message = "Document discount cannot exceed the document total." });

                // Apply document-level discount proportionally to VAT and inclusive total.
                decimal discountRatio = linesIncl > 0 ? (linesIncl - documentDiscount) / linesIncl : 1m;
                decimal finalTax = Math.Round(linesTax * discountRatio, 3, MidpointRounding.AwayFromZero);
                decimal finalIncl = Math.Round(linesIncl - documentDiscount, 3, MidpointRounding.AwayFromZero);
                decimal finalExcl = Math.Round(finalIncl - finalTax, 3, MidpointRounding.AwayFromZero);

                // Credit Note values are stored as negative amounts. The request/grid
                // continues to send positive quantities and prices.
                decimal documentSign = request.DocType == 2 ? -1m : 1m;
                decimal storedTotalIncl = finalIncl * documentSign;
                decimal storedTotalTax = finalTax * documentSign;
                decimal storedTotalCost = totalCost * documentSign;

                decimal paymentCash = 0m, paymentCard = 0m, paymentEft = 0m;
                decimal paymentDebit = 0m, paymentCheque = 0m, paymentVoucher = 0m;
                decimal paymentAccount = 0m;

                string paymentType = (request.PaymentType ?? string.Empty)
                    .Trim()
                    .Replace(" ", string.Empty)
                    .Replace("_", string.Empty)
                    .Replace("-", string.Empty)
                    .ToUpperInvariant();

                // Quotations are non-payment documents. Keep all payment buckets at zero
                // and do not require a tender method when saving DocType 3.
                if (request.DocType == 3)
                {
                    // No payment is collected for a quotation.
                }
                else if (paymentType == "SPLIT")
                {
                    if (request.SplitPayments == null || request.SplitPayments.Count < 2)
                        return BadRequest(new { success = false, message = "Split payment requires at least two payment entries." });

                    foreach (var split in request.SplitPayments)
                    {
                        if (split.Amount <= 0)
                            return BadRequest(new { success = false, message = "Split payment amounts must be greater than zero." });

                        switch ((split.Method ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty).ToUpperInvariant())
                        {
                            case "CASH": paymentCash += split.Amount; break;
                            case "CARD":
                            case "CREDIT":
                            case "CREDITCARD": paymentCard += split.Amount; break;
                            case "EFT":
                            case "ELECTRONICFUNDSTRANSFER": paymentEft += split.Amount; break;
                            case "DEBIT":
                            case "DEBITCARD": paymentDebit += split.Amount; break;
                            case "CHEQUE":
                            case "CHECK": paymentCheque += split.Amount; break;
                            case "VOUCHER": paymentVoucher += split.Amount; break;
                            case "ONACCOUNT":
                            case "ACCOUNT": paymentAccount += split.Amount; break;
                            default: return BadRequest(new { success = false, message = $"Unsupported split payment method: {split.Method}" });
                        }
                    }

                    decimal splitTotal = paymentCash + paymentCard + paymentEft + paymentDebit + paymentCheque + paymentVoucher + paymentAccount;
                    if (Math.Round(splitTotal, 2) != Math.Round(Math.Abs(storedTotalIncl), 2))
                        return BadRequest(new { success = false, message = "Split payment total must equal the document total." });
                }
                else
                {
                    // Record the selected payment method in the corresponding sales-header field.
                    // This is what Cashup uses to calculate Cash, Credit Card and EFT totals.
                    switch (paymentType)
                    {
                        case "CASH":
                            paymentCash = storedTotalIncl;
                            break;
                        case "CARD":
                        case "CREDIT":
                        case "CREDITCARD":
                            paymentCard = storedTotalIncl;
                            break;
                        case "EFT":
                        case "ELECTRONICFUNDSTRANSFER":
                            paymentEft = storedTotalIncl;
                            break;
                        case "DEBIT":
                        case "DEBITCARD":
                            paymentDebit = storedTotalIncl;
                            break;
                        case "CHEQUE":
                        case "CHECK":
                            paymentCheque = storedTotalIncl;
                            break;
                        case "VOUCHER":
                            paymentVoucher = storedTotalIncl;
                            break;
                        case "ONACCOUNT":
                        case "ACCOUNT":
                            paymentAccount = storedTotalIncl;
                            break;
                        default:
                            return BadRequest(new { success = false, message = $"Unsupported payment method: {request.PaymentType}" });
                    }
                }

                if (isUpdate)
                {
                    documentNumber = request.ExistingDocumentNumber;

                    // Credit Notes are saved directly using the document number supplied by
                    // the page. Do not require an existing header, matching doc_type/store,
                    // or pending status. The UPSERT creates the header if it is absent and
                    // refreshes it if it already exists.
                    if (request.DocType == 2)
                    {
                        const string creditNoteUpsertSql = @"
                            INSERT INTO tblsalesheader
                            (
                                doc_number, till_num, user_id, doc_type, doc_desc,
                                sale_date, sale_time, total_incl, disc_percent, discount,
                                total_tax, customer, sales_code, store,
                                delivery_1, delivery_2, delivery_3, delivery_4, delivery_5,
                                reference_1, total_cost, weight_total, items_total, status,
                                import_status, total_tender, cash, credit_card, eft,
                                debit_card, cheque, voucher, account
                            )
                            VALUES
                            (
                                @docNumber, @tillNum, @userId, 2, @docDesc,
                                @saleDate, @saleTime, @totalIncl, @discPercent, @discount,
                                @totalTax, @customer, @salesCode, @store,
                                @delivery1, @delivery2, @delivery3, @delivery4, @delivery5,
                                @reference, @totalCost, @weightTotal, @itemsTotal, 'pending',
                                0, @totalTender, 0, 0, 0, 0, 0, 0, @totalIncl
                            )
                            ON DUPLICATE KEY UPDATE
                                user_id = VALUES(user_id),
                                doc_type = 2,
                                doc_desc = VALUES(doc_desc),
                                sale_date = VALUES(sale_date),
                                sale_time = VALUES(sale_time),
                                total_incl = VALUES(total_incl),
                                disc_percent = VALUES(disc_percent),
                                discount = VALUES(discount),
                                total_tax = VALUES(total_tax),
                                customer = VALUES(customer),
                                sales_code = VALUES(sales_code),
                                store = VALUES(store),
                                delivery_1 = VALUES(delivery_1),
                                delivery_2 = VALUES(delivery_2),
                                delivery_3 = VALUES(delivery_3),
                                delivery_4 = VALUES(delivery_4),
                                delivery_5 = VALUES(delivery_5),
                                reference_1 = VALUES(reference_1),
                                total_cost = VALUES(total_cost),
                                weight_total = VALUES(weight_total),
                                items_total = VALUES(items_total),
                                status = 'pending',
                                total_tender = VALUES(total_tender),
                                account = VALUES(account);";

                        await using var creditNoteHeader = new MySqlCommand(creditNoteUpsertSql, connection, transaction);
                        AddHeaderParameters(creditNoteHeader, request, documentNumber, userId, saleDate, storedTotalIncl, storedTotalTax, totalCost, documentDiscount, documentDiscountPercent);
                        creditNoteHeader.Parameters.AddWithValue("@totalTender", storedTotalIncl);
                        creditNoteHeader.Parameters.AddWithValue("@saleTime", saleTime);
                        creditNoteHeader.Parameters.AddWithValue("@tillNum", string.IsNullOrWhiteSpace(request.TillNumber) ? "001" : request.TillNumber.Trim());
                        creditNoteHeader.Parameters.AddWithValue("@docDesc", docInfo.Description.ToUpperInvariant());
                        creditNoteHeader.Parameters.AddWithValue("@itemsTotal", linesExcl);
                        await creditNoteHeader.ExecuteNonQueryAsync(cancellationToken);
                    }
                    else
                    {
                        // Non-Credit-Note updates retain the existing validation checks.
                        const string verifySql = @"
                            SELECT doc_type, store, status, COALESCE(invoice_used, 0) AS invoice_used
                            FROM tblsalesheader
                            WHERE doc_number = @docNumber
                            LIMIT 2
                            FOR UPDATE;";

                        await using var verify = new MySqlCommand(verifySql, connection, transaction);
                        verify.Parameters.AddWithValue("@docNumber", documentNumber);
                        await using var reader = await verify.ExecuteReaderAsync(cancellationToken);
                        if (!await reader.ReadAsync(cancellationToken))
                            return NotFound(new { success = false, message = "The document to update was not found." });

                        int existingDocType = Convert.ToInt32(reader["doc_type"]);
                        string existingStore = Convert.ToString(reader["store"]) ?? string.Empty;
                        string existingStatus = Convert.ToString(reader["status"]) ?? string.Empty;
                        bool alreadyUsed = Convert.ToInt32(reader["invoice_used"]) != 0;
                        if (await reader.ReadAsync(cancellationToken))
                            return Conflict(new { success = false, message = "Duplicate document headers." });
                        await reader.CloseAsync();

                        if (request.DocType == 3)
                        {
                            if (alreadyUsed)
                                return Conflict(new { success = false, message = "This quotation has already been used." });
                            await using var linked = new MySqlCommand(
                                "SELECT COUNT(*) FROM tblsaleslines WHERE doc_number = @docNumber AND (COALESCE(link_qty, 0) <> 0 OR store <> @store OR doc_type <> 3);",
                                connection, transaction);
                            linked.Parameters.AddWithValue("@docNumber", documentNumber);
                            linked.Parameters.AddWithValue("@store", request.StoreCode);
                            if (Convert.ToInt64(await linked.ExecuteScalarAsync(cancellationToken)) > 0)
                                return Conflict(new { success = false, message = "This quotation has linked or conflicting lines." });
                        }

                        int normalizedExistingDocType = existingDocType switch
                        {
                            210 => 210,
                            2 or 102 or 120 or 220 => 2,
                            _ => existingDocType
                        };

                        if (normalizedExistingDocType != docInfo.StoredDocType ||
                            !string.Equals(existingStore, request.StoreCode, StringComparison.OrdinalIgnoreCase))
                            return BadRequest(new { success = false, message = "The existing document type or store does not match the document being edited." });

                        if (!string.Equals(existingStatus, "pending", StringComparison.OrdinalIgnoreCase))
                            return Conflict(new { success = false, message = "Only pending documents can be edited here." });

                        const string updateHeaderSql = @"
                        UPDATE tblsalesheader SET
                            sale_date = @saleDate,
                            sale_time = CURTIME(),
                            user_id = @userId,
                            doc_desc = @docDesc,
                            customer = @customer,
                            sales_code = @salesCode,
                            total_incl = @totalIncl,
                            total_tender = @totalTender,
                            cash = @cash, credit_card = @creditCard, eft = @eft,
                            debit_card = @debitCard, cheque = @cheque, voucher = @voucher,
                            disc_percent = @discPercent,
                            discount = @discount,
                            total_tax = @totalTax,
                            total_cost = @totalCost,
                            items_total = @itemsTotal,
                            store = @store,
                            delivery_1 = @delivery1,
                            delivery_2 = @delivery2,
                            delivery_3 = @delivery3,
                            delivery_4 = @delivery4,
                            delivery_5 = @delivery5,
                            reference_1 = @reference,
                            weight_total = @weightTotal,
                            status = 'pending',
                            doc_type = @docType,
                            account = @accountAmount
                        WHERE doc_number = @docNumber AND store = @store;";

                        await using var updateHeader = new MySqlCommand(updateHeaderSql, connection, transaction);
                        AddHeaderParameters(updateHeader, request, documentNumber, userId, saleDate, storedTotalIncl, storedTotalTax, totalCost, documentDiscount, documentDiscountPercent);
                        updateHeader.Parameters.AddWithValue("@totalTender", request.DocType == 3 ? 0m : storedTotalIncl);
                        AddPaymentParameters(updateHeader, paymentCash, paymentCard, paymentEft, paymentDebit, paymentCheque, paymentVoucher, paymentAccount);
                        updateHeader.Parameters.AddWithValue("@docType", persistedDocType);
                        updateHeader.Parameters.AddWithValue("@docDesc", docInfo.Description.ToUpperInvariant());
                        updateHeader.Parameters.AddWithValue("@itemsTotal", linesExcl);
                        await updateHeader.ExecuteNonQueryAsync(cancellationToken);
                    }

                    // Replace the lines for the supplied document number.
                    await using var deleteLines = new MySqlCommand(
                        "DELETE FROM tblsaleslines WHERE doc_number = @docNumber AND store = @store AND doc_type = @docType;", connection, transaction);
                    deleteLines.Parameters.AddWithValue("@docNumber", documentNumber);
                    deleteLines.Parameters.AddWithValue("@store", request.StoreCode);
                    deleteLines.Parameters.AddWithValue("@docType", docInfo.StoredDocType);
                    await deleteLines.ExecuteNonQueryAsync(cancellationToken);
                }
                else
                {
                    // Lock the store row so simultaneous users cannot allocate the same number.
                    var prefixColumn = docInfo.PrefixColumn;
                    var counterColumn = docInfo.CounterColumn;
                    string numberSql = $@"
                        SELECT COALESCE({prefixColumn}, '') AS Prefix,
                               COALESCE({counterColumn}, 0) AS CurrentCounter
                        FROM tblmultistore
                        WHERE code = @store
                        LIMIT 1
                        FOR UPDATE;";

                    string prefix;
                    long nextCounter;
                    await using (var numberCommand = new MySqlCommand(numberSql, connection, transaction))
                    {
                        numberCommand.Parameters.AddWithValue("@store", request.StoreCode);
                        await using var numberReader = await numberCommand.ExecuteReaderAsync(cancellationToken);
                        if (!await numberReader.ReadAsync(cancellationToken))
                            return NotFound(new { success = false, message = "The selected store was not found in tblmultistore." });
                        prefix = Convert.ToString(numberReader["Prefix"]) ?? string.Empty;
                        nextCounter = Convert.ToInt64(numberReader["CurrentCounter"]) + 1;
                    }

                    if (string.IsNullOrWhiteSpace(prefix))
                        return Conflict(new { success = false, message = $"The {docInfo.Description} number prefix is not configured for store {request.StoreCode}." });

                    documentNumber = prefix.Trim() + nextCounter.ToString("D5");

                    await using (var duplicate = new MySqlCommand("SELECT COUNT(*) FROM tblsalesheader WHERE doc_number = @number;", connection, transaction))
                    {
                        duplicate.Parameters.AddWithValue("@number", documentNumber);
                        if (Convert.ToInt64(await duplicate.ExecuteScalarAsync(cancellationToken)) != 0)
                            return Conflict(new { success = false, message = "Document number already exists. Check the store sequence." });
                    }

                    // Reserve the number in the same transaction as the document insert.
                    string incrementSql = $"UPDATE tblmultistore SET {counterColumn} = @nextCounter WHERE code = @store;";
                    await using (var increment = new MySqlCommand(incrementSql, connection, transaction))
                    {
                        increment.Parameters.AddWithValue("@nextCounter", nextCounter);
                        increment.Parameters.AddWithValue("@store", request.StoreCode);
                        if (await increment.ExecuteNonQueryAsync(cancellationToken) != 1)
                            throw new InvalidOperationException("Unable to reserve the next document number.");
                    }

                    const string insertHeaderSql = @"
                        INSERT INTO tblsalesheader
                        (
                            doc_number, till_num, user_id, doc_type, doc_desc,
                            sale_date, sale_time, total_incl, disc_percent, discount,
                            total_tax, customer, sales_code, store,
                            delivery_1, delivery_2, delivery_3, delivery_4, delivery_5,
                            reference_1, total_cost, weight_total, items_total, status,
                            import_status, total_tender, cash, credit_card, eft,
                            debit_card, cheque, voucher, account, change_amnt
                        )
                        VALUES
                        (
                            @docNumber, @tillNum, @userId, @docType, @docDesc,
                            @saleDate, @saleTime, @totalIncl, @discPercent, @discount,
                            @totalTax, @customer, @salesCode, @store,
                            @delivery1, @delivery2, @delivery3, @delivery4, @delivery5,
                            @reference, @totalCost, @weightTotal, @itemsTotal, 'pending',
                            0, @totalTender, @cash, @creditCard, @eft, @debitCard, @cheque, @voucher, @accountAmount, @changeAmount
                        );";

                    await using var insertHeader = new MySqlCommand(insertHeaderSql, connection, transaction);
                    AddHeaderParameters(insertHeader, request, documentNumber, userId, saleDate, storedTotalIncl, storedTotalTax, totalCost, documentDiscount, documentDiscountPercent);
                    insertHeader.Parameters.AddWithValue("@totalTender", request.DocType == 3 ? 0m : storedTotalIncl);
                    AddPaymentParameters(insertHeader, paymentCash, paymentCard, paymentEft, paymentDebit, paymentCheque, paymentVoucher, paymentAccount);
                    insertHeader.Parameters.AddWithValue("@changeAmount", request.ChangeAmount);
                    insertHeader.Parameters.AddWithValue("@saleTime", saleTime);
                    insertHeader.Parameters.AddWithValue("@docType", persistedDocType);
                    insertHeader.Parameters.AddWithValue("@docDesc", docInfo.Description.ToUpperInvariant());
                    insertHeader.Parameters.AddWithValue("@tillNum", string.IsNullOrWhiteSpace(request.TillNumber) ? "001" : request.TillNumber.Trim());
                    insertHeader.Parameters.AddWithValue("@itemsTotal", linesExcl);
                    await insertHeader.ExecuteNonQueryAsync(cancellationToken);
                }

                // Insert the current grid rows. All line values (including hidden cost and VAT)
                // are persisted so they remain available for posting and GP calculations later.
                const string insertLineSql = @"
                    INSERT INTO tblsaleslines
                    (
                        doc_number, item_code, description, quantity,
                        excl_price, incl_price, tax, tax_per, incl_line_total,
                        store, total_incl_disc, sale_date, sale_time, customer,
                        cost_price, tax_type, rep_code, doc_type, unit, category,
                        discount, discount_perc, period, type, status,
                        int_line_excl, int_line_incl, int_line_tax, int_line_total,
                        source_document_number, source_document_line_id, source_document_type
                    )
                    VALUES
                    (
                        @docNumber, @itemCode, @description, @quantity,
                        @exclPrice, @inclPrice, @tax, @taxPercent, @lineIncl,
                        @store, @discountPer, @saleDate, @saleTime, @customer,
                        @costPrice, @taxType, @repCode, @docType, @unit, @category,
                        @lineDiscount, @discountPercent, @period, @lineType, -1,
                        @lineExcl, @lineIncl, @tax, @lineIncl,
                        @sourceDocumentNumber, @sourceDocumentLineId, @sourceDocumentType
                    );";

                foreach (var line in calculatedLines)
                {
                    await using var insertLine = new MySqlCommand(insertLineSql, connection, transaction);
                    insertLine.Parameters.AddWithValue("@docNumber", documentNumber);
                    insertLine.Parameters.AddWithValue("@itemCode", line.ItemCode);
                    insertLine.Parameters.AddWithValue("@description", line.Description);
                    decimal lineSign = request.DocType == 2 ? -1m : 1m;
                    insertLine.Parameters.AddWithValue("@quantity", line.Quantity * lineSign);
                    insertLine.Parameters.AddWithValue("@exclPrice", line.ExclPrice * lineSign);
                    insertLine.Parameters.AddWithValue("@inclPrice", line.InclUnitPrice * lineSign);
                    insertLine.Parameters.AddWithValue("@tax", line.TaxAmount * lineSign);
                    insertLine.Parameters.AddWithValue("@taxPercent", line.TaxPercent);
                    insertLine.Parameters.AddWithValue("@lineIncl", line.LineInclAfterDiscount * lineSign);
                    insertLine.Parameters.AddWithValue("@store", string.IsNullOrWhiteSpace(line.StoreCode) ? request.StoreCode : line.StoreCode.Trim());
                    insertLine.Parameters.AddWithValue("@saleDate", saleDate);
                    insertLine.Parameters.AddWithValue("@saleTime", saleTime);
                    insertLine.Parameters.AddWithValue("@customer", request.CustomerCode);
                    insertLine.Parameters.AddWithValue("@costPrice", line.CostPrice * lineSign);
                    insertLine.Parameters.AddWithValue("@taxType", line.TaxCode ?? string.Empty);
                    insertLine.Parameters.AddWithValue("@repCode", request.SalesCode ?? string.Empty);
                    insertLine.Parameters.AddWithValue("@docType", persistedDocType.ToString());
                    insertLine.Parameters.AddWithValue("@unit", string.IsNullOrWhiteSpace(line.Unit) ? "EA" : line.Unit.Trim());
                    insertLine.Parameters.AddWithValue("@discountPer", line.DiscountPercent);
                    // Inventory category description is sourced from tblinventory.category_main
                    // and tblinventorycategory.description. Non-inventory lines have no category.
                    string categoryDescription = await GetInventoryCategoryDescriptionAsync(
                        connection, transaction, line.ItemCode, line.LineType, cancellationToken);
                    insertLine.Parameters.AddWithValue("@category", categoryDescription);

                    insertLine.Parameters.AddWithValue("@lineDiscount", line.LineDiscountAmount);
                    insertLine.Parameters.AddWithValue("@discountPercent", line.DiscountPercent);
                    insertLine.Parameters.AddWithValue("@period", string.IsNullOrWhiteSpace(request.Period) ? "01" : request.Period.Trim());
                    insertLine.Parameters.AddWithValue("@lineType", line.LineType);
                    insertLine.Parameters.AddWithValue("@lineExcl", line.LineExclAfterDiscount);
                    insertLine.Parameters.AddWithValue("@sourceDocumentNumber",
                        string.IsNullOrWhiteSpace(line.SourceDocumentNumber) ? DBNull.Value : line.SourceDocumentNumber.Trim());
                    insertLine.Parameters.AddWithValue("@sourceDocumentLineId",
                        line.SourceDocumentLineId > 0 ? line.SourceDocumentLineId : DBNull.Value);
                    insertLine.Parameters.AddWithValue("@sourceDocumentType",
                        string.IsNullOrWhiteSpace(line.SourceDocumentType) ? DBNull.Value : line.SourceDocumentType.Trim());
                    await insertLine.ExecuteNonQueryAsync(cancellationToken);
                }

                // A quotation is consumed only when a Tax Invoice is finalised.
                // Draft saves retain the source-line references but do not change quotation balances.
                if (request.DocType == 1 && request.FinaliseDocument)
                {
                    await ApplyQuotationAllocationsAsync(
                        connection, transaction, calculatedLines,
                        request.CustomerCode, request.StoreCode, cancellationToken);
                }

                // Maintain the unposted stock ledger in the same transaction as the
                // sales document. Only physical inventory lines participate.
                bool allocateTaxInvoice = request.DocType == 1 && request.FinaliseDocument;
                bool allocateCreditNote = request.DocType == 2;
                bool allocateSalesOrder = request.DocType == 4;

                if (allocateTaxInvoice || allocateSalesOrder)
                {
                    int negativeStockSetting = await GetNegativeStockSettingAsync(
                        connection, transaction, cancellationToken);

                    // negative_stock = 1 means negative stock is allowed.
                    // Only validate available stock when the setting is OFF (0).
                    if (negativeStockSetting == 0)
                    {
                        string? stockError = await ValidateAvailableStockAsync(
                            connection, transaction, calculatedLines, request.StoreCode,
                            documentNumber, cancellationToken);
                        if (!string.IsNullOrWhiteSpace(stockError))
                        {
                            await transaction.RollbackAsync(CancellationToken.None);
                            return Conflict(new { success = false, message = stockError });
                        }
                    }
                }

                if (allocateTaxInvoice || allocateCreditNote || allocateSalesOrder)
                {
                    await ReplaceUnpostedAllocationsAsync(
                        connection, transaction, documentNumber, calculatedLines,
                        request.StoreCode,
                        allocateTaxInvoice ? -1m : allocateCreditNote ? 1m : 0m,
                        allocateSalesOrder,
                        cancellationToken);
                }
                else if (isUpdate && request.DocType != 3)
                {
                    // A pending Tax Invoice/Quotation edit must not retain a stale allocation.
                    await DeleteUnpostedAllocationsAsync(connection, transaction, documentNumber, request.StoreCode, cancellationToken);
                }

                await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(connection, transaction,
                    HttpContext, request.StoreCode, documentNumber, "Sales", isUpdate ? "Modified" : "Created",
                    "Sales document", $"Sales document saved (type {request.DocType})", cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = isUpdate ? "Pending document updated successfully." : "Document saved successfully.",
                    documentNumber,
                    docDesc = docInfo.Description.ToUpperInvariant(),
                    isUpdate,
                    totals = new
                    {
                        linesExclusive = Math.Round(linesExcl, 3),
                        documentDiscount,
                        exclusive = Math.Round(finalExcl, 3),
                        vat = Math.Round(finalTax, 3),
                        total = Math.Round(finalIncl, 3),
                        totalCost = Allowed("ERPHideCostPrice") ? 0m : Math.Round(totalCost, 3),
                        grossProfit = Allowed("ERPHideCostPrice") ? 0m : Math.Round(finalExcl - totalCost, 3),
                        grossProfitPercent = !Allowed("ERPHideCostPrice") && finalExcl > 0 ? Math.Round(((finalExcl - totalCost) / finalExcl) * 100m, 2) : 0m
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return StatusCode(499);
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _logger.LogWarning(ex, "Duplicate sales document number while saving for store {Store}.", request.StoreCode);
                return Conflict(new { success = false, message = "The generated document number already exists. Please retry the save." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Failed to save sales document for store {Store}.", request.StoreCode);
                return StatusCode(500, new { success = false, message = "Unable to save the document. The transaction was rolled back. Check the API log for details." });
            }
        }

        private static readonly IReadOnlyDictionary<int, DocumentTypeInfo> DocumentTypes =
            new Dictionary<int, DocumentTypeInfo>
            {
                // DocType received from the page remains 1, 2, 3 or 4.
                // New F4/F7 saves use StoredDocType; Update finalises using FinalDocType.
                [1] = new("Tax Invoice", 210, 1, "tax_invoice", "code_2"),
                [2] = new("Credit Note", 2, 2, "credit_note", "code_3"),
                [3] = new("Quotation", 3, 3, "quotation", "code_1"),
                [4] = new("Sales Order", 4, 4, "sales_order", "code_4")
            };

        private static async Task RestoreSourceLinksForPendingDocumentAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string pendingDocumentNumber,
            IList<SalesDocumentLineRequest> requestLines,
            string storeCode, string customerCode,
            CancellationToken cancellationToken)
        {
            const string sql = @"
                SELECT item_code, source_document_number, source_document_line_id, source_document_type
                FROM tblsaleslines
                WHERE doc_number = @documentNumber AND store = @store AND customer = @customer AND doc_type = 210
                ORDER BY ID;";

            var savedLines = new List<(string ItemCode, string? DocumentNumber, int LineId, string? DocumentType)>();

            await using (var command = new MySqlCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@documentNumber", pendingDocumentNumber);
                command.Parameters.AddWithValue("@store", storeCode);
                command.Parameters.AddWithValue("@customer", customerCode);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    string itemCode = Convert.ToString(reader["item_code"]) ?? string.Empty;
                    string? sourceNumber = reader["source_document_number"] == DBNull.Value
                        ? null : Convert.ToString(reader["source_document_number"]);
                    int sourceLineId = reader["source_document_line_id"] == DBNull.Value
                        ? 0 : Convert.ToInt32(reader["source_document_line_id"]);
                    string? sourceType = reader["source_document_type"] == DBNull.Value
                        ? null : Convert.ToString(reader["source_document_type"]);

                    savedLines.Add((itemCode, sourceNumber, sourceLineId, sourceType));
                }
            }

            // Match by original row position AND item code. This avoids attaching a
            // source quotation line to a different repeated item-code row.
            int count = Math.Min(savedLines.Count, requestLines.Count);
            for (int i = 0; i < count; i++)
            {
                var saved = savedLines[i];
                var current = requestLines[i];

                if (current.SourceDocumentLineId > 0 ||
                    saved.LineId <= 0 ||
                    string.IsNullOrWhiteSpace(saved.DocumentNumber) ||
                    !string.Equals(saved.ItemCode, current.ItemCode?.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                current.SourceDocumentNumber = saved.DocumentNumber;
                current.SourceDocumentLineId = saved.LineId;
                current.SourceDocumentType = saved.DocumentType;
            }
        }

        private static async Task ApplyQuotationAllocationsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            IReadOnlyCollection<CalculatedSalesLine> lines,
            string customerCode,
            string storeCode,
            CancellationToken cancellationToken)
        {
            var allocations = lines
                .Where(x => !string.IsNullOrWhiteSpace(x.SourceDocumentNumber) &&
                            x.SourceDocumentLineId > 0 &&
                            string.Equals(x.SourceDocumentType, "Quotation", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => new { DocumentNumber = x.SourceDocumentNumber!.Trim(), LineId = x.SourceDocumentLineId })
                .Select(g => new { g.Key.DocumentNumber, g.Key.LineId, Quantity = g.Sum(x => x.Quantity) })
                .ToList();

            foreach (var allocation in allocations)
            {
                if (allocation.Quantity <= 0m)
                    throw new InvalidOperationException("The quantity linked to a quotation must be greater than zero.");

                const string lockSql = @"
                    SELECT
                        sl.item_code,
                        ABS(COALESCE(sl.quantity, 0)) AS quoted_quantity,
                        ABS(COALESCE(sl.link_qty, 0)) AS linked_quantity
                    FROM tblsaleslines sl
                    INNER JOIN tblsalesheader sh ON sh.doc_number = sl.doc_number AND sh.store = sl.store AND sh.customer = sl.customer AND sh.doc_type = sl.doc_type
                    WHERE sl.ID = @lineId
                      AND sl.doc_number = @quotationNumber
                      AND sh.doc_type = 3
                      AND sh.customer = @customer
                      AND sh.store = @store
                    LIMIT 1
                    FOR UPDATE;";

                decimal quotedQuantity;
                decimal linkedQuantity;
                string sourceItemCode;

                await using (var lockCommand = new MySqlCommand(lockSql, connection, transaction))
                {
                    lockCommand.Parameters.AddWithValue("@lineId", allocation.LineId);
                    lockCommand.Parameters.AddWithValue("@quotationNumber", allocation.DocumentNumber);
                    lockCommand.Parameters.AddWithValue("@customer", customerCode);
                    lockCommand.Parameters.AddWithValue("@store", storeCode);

                    await using var reader = await lockCommand.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        throw new InvalidOperationException(
                            $"The source quotation line {allocation.LineId} on {allocation.DocumentNumber} could not be found for this customer and store.");

                    sourceItemCode = Convert.ToString(reader["item_code"]) ?? string.Empty;
                    quotedQuantity = Convert.ToDecimal(reader["quoted_quantity"]);
                    linkedQuantity = Convert.ToDecimal(reader["linked_quantity"]);
                }

                var matchingInvoiceLine = lines.First(x =>
                    x.SourceDocumentLineId == allocation.LineId &&
                    string.Equals(x.SourceDocumentNumber?.Trim(), allocation.DocumentNumber, StringComparison.OrdinalIgnoreCase));

                if (!string.Equals(sourceItemCode, matchingInvoiceLine.ItemCode, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"The item on quotation {allocation.DocumentNumber}, line {allocation.LineId}, does not match the invoice item.");

                decimal outstanding = Math.Max(0m, quotedQuantity - linkedQuantity);
                if (allocation.Quantity > outstanding)
                    throw new InvalidOperationException(
                        $"Quotation {allocation.DocumentNumber}, item {sourceItemCode}: requested {allocation.Quantity:0.###}, but only {outstanding:0.###} remains.");

                const string updateLineSql = @"
                    UPDATE tblsaleslines
                    SET qty_left = GREATEST(ABS(COALESCE(quantity, 0)) - (COALESCE(link_qty, 0) + @quantity), 0),
                        link_qty = COALESCE(link_qty, 0) + @quantity
                    WHERE ID = @lineId
                      AND doc_number = @quotationNumber;";

                await using (var updateLine = new MySqlCommand(updateLineSql, connection, transaction))
                {
                    updateLine.Parameters.AddWithValue("@quantity", allocation.Quantity);
                    updateLine.Parameters.AddWithValue("@lineId", allocation.LineId);
                    updateLine.Parameters.AddWithValue("@quotationNumber", allocation.DocumentNumber);
                    await updateLine.ExecuteNonQueryAsync(cancellationToken);
                }

                const string updateHeaderSql = @"
                    UPDATE tblsalesheader
                    SET invoice_used = CASE
                        WHEN NOT EXISTS (
                            SELECT 1
                            FROM tblsaleslines ql
                            WHERE ql.doc_number = @quotationNumber AND ql.store = @store AND ql.customer = @customer AND ql.doc_type = 3
                              AND GREATEST(ABS(COALESCE(ql.quantity, 0)) - ABS(COALESCE(ql.link_qty, 0)), 0) > 0
                        ) THEN 1
                        ELSE 0
                    END
                    WHERE doc_number = @quotationNumber
                      AND doc_type = 3
                      AND customer = @customer
                      AND store = @store;";

                await using (var updateHeader = new MySqlCommand(updateHeaderSql, connection, transaction))
                {
                    updateHeader.Parameters.AddWithValue("@quotationNumber", allocation.DocumentNumber);
                    updateHeader.Parameters.AddWithValue("@customer", customerCode);
                    updateHeader.Parameters.AddWithValue("@store", storeCode);
                    await updateHeader.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }

        private static async Task<int> GetNegativeStockSettingAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            CancellationToken cancellationToken)
        {
            const string sql = "SELECT COALESCE(negative_stock, 0) FROM tblparameters LIMIT 1;";
            await using var command = new MySqlCommand(sql, connection, transaction);
            object? value = await command.ExecuteScalarAsync(cancellationToken);
            return value == null || value == DBNull.Value ? 0 : Convert.ToInt32(value);
        }

        private static async Task<string?> ValidateAvailableStockAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            IReadOnlyCollection<CalculatedSalesLine> lines,
            string defaultStore,
            string documentNumber,
            CancellationToken cancellationToken)
        {
            var requested = lines
                // Returned lines add stock back later; they must never reduce the
                // quantity being checked for the positive sale lines in this invoice.
                .Where(x => x.LineType == "I" && x.Quantity > 0)
                .GroupBy(x => new { Item = x.ItemCode.Trim(), Store = string.IsNullOrWhiteSpace(x.StoreCode) ? defaultStore : x.StoreCode!.Trim() })
                .Select(g => new { g.Key.Item, g.Key.Store, Quantity = g.Sum(x => x.Quantity) })
                .OrderBy(x => x.Store, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Item, StringComparer.OrdinalIgnoreCase)
                .ToList();

            const string lockSql = @"SELECT m.item_code
                FROM tblmultistoretrn m
                INNER JOIN tblinventory i ON i.item_code = m.item_code
                WHERE m.item_code = @itemCode AND m.store_code = @storeCode
                  AND COALESCE(i.physical_item, 0) = 1
                LIMIT 1 FOR UPDATE;";

            const string stockSql = @"
                SELECT
                    COALESCE(i.physical_item, 0) AS PhysicalItem,
                    CASE WHEN COALESCE(i.physical_item, 0) = 0 THEN 0
                         ELSE (
                            (COALESCE(m.opening_qty, 0)
                        + COALESCE(m.qty_buy_this_01, 0)
                        + COALESCE(m.qty_buy_this_02, 0)
                        + COALESCE(m.qty_buy_this_03, 0)
                        + COALESCE(m.qty_buy_this_04, 0)
                        + COALESCE(m.qty_buy_this_05, 0)
                        + COALESCE(m.qty_buy_this_06, 0)
                        + COALESCE(m.qty_buy_this_07, 0)
                        + COALESCE(m.qty_buy_this_08, 0)
                        + COALESCE(m.qty_buy_this_09, 0)
                        + COALESCE(m.qty_buy_this_10, 0)
                        + COALESCE(m.qty_buy_this_11, 0)
                        + COALESCE(m.qty_buy_this_12, 0)
                        + COALESCE(m.qty_buy_this_13, 0)
                        + COALESCE(m.qty_buy_last, 0)
                        + COALESCE(m.qty_adjust_this_01, 0)
                        + COALESCE(m.qty_adjust_this_02, 0)
                        + COALESCE(m.qty_adjust_this_03, 0)
                        + COALESCE(m.qty_adjust_this_04, 0)
                        + COALESCE(m.qty_adjust_this_05, 0)
                        + COALESCE(m.qty_adjust_this_06, 0)
                        + COALESCE(m.qty_adjust_this_07, 0)
                        + COALESCE(m.qty_adjust_this_08, 0)
                        + COALESCE(m.qty_adjust_this_09, 0)
                        + COALESCE(m.qty_adjust_this_10, 0)
                        + COALESCE(m.qty_adjust_this_11, 0)
                        + COALESCE(m.qty_adjust_this_12, 0)
                        + COALESCE(m.qty_adjust_this_13, 0)
                        + COALESCE(m.qty_adjust_last, 0)
                        - COALESCE(m.qty_sell_this_01, 0)
                        - COALESCE(m.qty_sell_this_02, 0)
                        - COALESCE(m.qty_sell_this_03, 0)
                        - COALESCE(m.qty_sell_this_04, 0)
                        - COALESCE(m.qty_sell_this_05, 0)
                        - COALESCE(m.qty_sell_this_06, 0)
                        - COALESCE(m.qty_sell_this_07, 0)
                        - COALESCE(m.qty_sell_this_08, 0)
                        - COALESCE(m.qty_sell_this_09, 0)
                        - COALESCE(m.qty_sell_this_10, 0)
                        - COALESCE(m.qty_sell_this_11, 0)
                        - COALESCE(m.qty_sell_this_12, 0)
                        - COALESCE(m.qty_sell_this_13, 0)
                        - COALESCE(m.qty_sell_last, 0))
                            + COALESCE((SELECT SUM(u.batch_qty) FROM tblunposted u
                                WHERE u.item_code = m.item_code AND u.store_code = m.store_code
                                  AND u.number <> @documentNumber), 0)
                            - COALESCE((SELECT SUM(u.sales_order) FROM tblunposted u
                                WHERE u.item_code = m.item_code AND u.store_code = m.store_code
                                  AND u.number <> @documentNumber), 0)
                         ) END AS AvailableQty,
                    COALESCE(i.description_1, '') AS ItemDescription
                FROM tblmultistoretrn m
                INNER JOIN tblinventory i ON i.item_code = m.item_code
                WHERE m.item_code = @itemCode AND m.store_code = @storeCode
                LIMIT 1;";

            foreach (var item in requested)
            {
                // Lock the store/item stock row first, serialising competing allocations
                // for the same physical item and store.
                await using (var lockCommand = new MySqlCommand(lockSql, connection, transaction))
                {
                    lockCommand.Parameters.AddWithValue("@itemCode", item.Item);
                    lockCommand.Parameters.AddWithValue("@storeCode", item.Store);
                    await lockCommand.ExecuteScalarAsync(cancellationToken);
                }

                await using var command = new MySqlCommand(stockSql, connection, transaction);
                command.Parameters.AddWithValue("@itemCode", item.Item);
                command.Parameters.AddWithValue("@storeCode", item.Store);
                command.Parameters.AddWithValue("@documentNumber", documentNumber);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return $"Item '{item.Item}' is not configured for store '{item.Store}'. Stock cannot be validated.";

                if (Convert.ToInt32(reader["PhysicalItem"]) == 0)
                    continue;

                decimal available = Convert.ToDecimal(reader["AvailableQty"]);
                string description = Convert.ToString(reader["ItemDescription"]) ?? item.Item;
                if (item.Quantity > available)
                    return $"Insufficient stock for {description} ({item.Item}) in store {item.Store}. Available: {available:N2}, requested: {item.Quantity:N2}.";
            }

            return null;
        }

        private static async Task DeleteUnpostedAllocationsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string documentNumber,
            string storeCode,
            CancellationToken cancellationToken)
        {
            await using var command = new MySqlCommand(
                "DELETE FROM tblunposted WHERE number = @number AND store_code = @store AND COALESCE(purch_order, 0) = 0;", connection, transaction);
            command.Parameters.AddWithValue("@number", documentNumber);
            command.Parameters.AddWithValue("@store", storeCode);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private static async Task ReplaceUnpostedAllocationsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string documentNumber,
            IReadOnlyCollection<CalculatedSalesLine> lines,
            string defaultStore,
            decimal batchSign,
            bool salesOrderAllocation,
            CancellationToken cancellationToken)
        {
            await DeleteUnpostedAllocationsAsync(connection, transaction, documentNumber, defaultStore, cancellationToken);

            var allocations = lines
                .Where(x => x.LineType == "I")
                .GroupBy(x => new { Item = x.ItemCode.Trim(), Store = string.IsNullOrWhiteSpace(x.StoreCode) ? defaultStore : x.StoreCode!.Trim() })
                .Select(g => new { g.Key.Item, g.Key.Store, Quantity = g.Sum(x => x.Quantity) })
                .ToList();

            const string physicalSql = @"SELECT COALESCE(physical_item, 0)
                FROM tblinventory WHERE item_code = @itemCode LIMIT 1;";
            const string insertSql = @"INSERT INTO tblunposted
                (number, item_code, store_code, batch_qty, sales_order)
                VALUES (@number, @itemCode, @storeCode, @batchQty, @salesOrder);";

            foreach (var item in allocations)
            {
                await using var physicalCommand = new MySqlCommand(physicalSql, connection, transaction);
                physicalCommand.Parameters.AddWithValue("@itemCode", item.Item);
                object? physicalValue = await physicalCommand.ExecuteScalarAsync(cancellationToken);
                if (physicalValue == null || physicalValue == DBNull.Value || Convert.ToInt32(physicalValue) == 0)
                    continue;

                await using var insert = new MySqlCommand(insertSql, connection, transaction);
                insert.Parameters.AddWithValue("@number", documentNumber);
                insert.Parameters.AddWithValue("@itemCode", item.Item);
                insert.Parameters.AddWithValue("@storeCode", item.Store);
                insert.Parameters.AddWithValue("@batchQty", batchSign == 0m ? 0m : item.Quantity * batchSign);
                insert.Parameters.AddWithValue("@salesOrder", salesOrderAllocation ? item.Quantity : 0m);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        private static async Task<string> GetInventoryCategoryDescriptionAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string itemCode,
            string lineType,
            CancellationToken cancellationToken)
        {
            if (!string.Equals(lineType, "I", StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            const string sql = @"
                SELECT COALESCE(c.description, '')
                FROM tblinventory i
                LEFT JOIN tblinventorycategory c
                    ON c.code = i.category_main
                WHERE i.item_code = @itemCode
                LIMIT 1;";

            await using var command = new MySqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("@itemCode", itemCode.Trim());

            object? result = await command.ExecuteScalarAsync(cancellationToken);
            return result == null || result == DBNull.Value
                ? string.Empty
                : Convert.ToString(result) ?? string.Empty;
        }

        private static CalculatedSalesLine CalculateLine(SalesDocumentLineRequest line)
        {
            decimal quantity = line.Quantity;
            decimal discountPercent = line.DiscountPercent;

            // Quantity determines the sign of the extended line values. Unit prices
            // retain that same sign in the database, but use their absolute value
            // when extending the line so a negative quantity and negative unit price
            // still produce a negative return amount (not a positive amount).
            decimal priceSign = quantity < 0 ? -1m : 1m;
            decimal absoluteExclPrice = Math.Abs(line.ExclPrice);
            decimal lineExclBeforeDiscount = quantity * absoluteExclPrice;
            decimal lineDiscount = Math.Round(lineExclBeforeDiscount * discountPercent / 100m, 3, MidpointRounding.AwayFromZero);
            decimal lineExcl = Math.Round(lineExclBeforeDiscount - lineDiscount, 3, MidpointRounding.AwayFromZero);
            decimal tax = Math.Round(lineExcl * line.TaxPercent / 100m, 3, MidpointRounding.AwayFromZero);
            decimal lineIncl = Math.Round(lineExcl + tax, 3, MidpointRounding.AwayFromZero);
            decimal inclUnit = Math.Round(absoluteExclPrice * (1m + line.TaxPercent / 100m) * priceSign, 3, MidpointRounding.AwayFromZero);

            return new CalculatedSalesLine
            {
                ItemCode = line.ItemCode.Trim(),
                LineType = (line.LineType ?? "I").Trim().ToUpperInvariant(),
                Description = line.Description ?? string.Empty,
                Quantity = quantity,
                ExclPrice = line.ExclPrice,
                InclUnitPrice = inclUnit,
                TaxPercent = line.TaxPercent,
                TaxAmount = tax,
                LineExclAfterDiscount = lineExcl,
                LineInclAfterDiscount = lineIncl,
                CostPrice = line.CostPrice,
                TaxCode = line.TaxCode ?? string.Empty,
                DiscountPercent = discountPercent,
                LineDiscountAmount = lineDiscount,
                StoreCode = line.StoreCode,
                Unit = line.Unit,
                SourceDocumentNumber = line.SourceDocumentNumber,
                SourceDocumentLineId = line.SourceDocumentLineId,
                SourceDocumentType = line.SourceDocumentType
            };
        }

        private static void AddHeaderParameters(
            MySqlCommand command,
            SaveSalesDocumentRequest request,
            string documentNumber,
            string userId,
            DateTime saleDate,
            decimal totalIncl,
            decimal totalTax,
            decimal totalCost,
            decimal discount,
            decimal discountPercent)
        {
            command.Parameters.AddWithValue("@docNumber", documentNumber);
            command.Parameters.AddWithValue("@userId", userId);
            command.Parameters.AddWithValue("@saleDate", saleDate);
            command.Parameters.AddWithValue("@totalIncl", totalIncl);
            command.Parameters.AddWithValue("@discPercent", discountPercent);
            command.Parameters.AddWithValue("@discount", discount);
            command.Parameters.AddWithValue("@totalTax", totalTax);
            command.Parameters.AddWithValue("@customer", request.CustomerCode);
            command.Parameters.AddWithValue("@salesCode", request.SalesCode ?? string.Empty);
            command.Parameters.AddWithValue("@store", request.StoreCode);
            command.Parameters.AddWithValue("@delivery1", request.Delivery1 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery2", request.Delivery2 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery3", request.Delivery3 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery4", request.Delivery4 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery5", request.Delivery5 ?? string.Empty);
            command.Parameters.AddWithValue("@reference", request.Reference ?? string.Empty);
            command.Parameters.AddWithValue("@totalCost", totalCost);
            command.Parameters.AddWithValue("@weightTotal", request.TotalWeight);
        }

        private string GetUserId(string? requestedUserId) => Scope.Username;

        private sealed record DocumentTypeInfo(
            string Description,
            int StoredDocType,
            int FinalDocType,
            string PrefixColumn,
            string CounterColumn);

        private sealed class CalculatedSalesLine
        {
            public string ItemCode { get; set; } = string.Empty;
            public string LineType { get; set; } = "I";
            public string Description { get; set; } = string.Empty;
            public decimal Quantity { get; set; }
            public decimal ExclPrice { get; set; }
            public decimal InclUnitPrice { get; set; }
            public decimal TaxPercent { get; set; }
            public decimal TaxAmount { get; set; }
            public decimal LineExclAfterDiscount { get; set; }
            public decimal LineInclAfterDiscount { get; set; }
            public decimal CostPrice { get; set; }
            public string TaxCode { get; set; } = string.Empty;
            public decimal DiscountPercent { get; set; }
            public decimal LineDiscountAmount { get; set; }
            public string? StoreCode { get; set; }
            public string? Unit { get; set; }
            public string? SourceDocumentNumber { get; set; }
            public int SourceDocumentLineId { get; set; }
            public string? SourceDocumentType { get; set; }
        }
        private static void AddPaymentParameters(
            MySqlCommand command, decimal cash, decimal card, decimal eft,
            decimal debitCard, decimal cheque, decimal voucher, decimal account)
        {
            command.Parameters.AddWithValue("@cash", cash);
            command.Parameters.AddWithValue("@creditCard", card);
            command.Parameters.AddWithValue("@eft", eft);
            command.Parameters.AddWithValue("@debitCard", debitCard);
            command.Parameters.AddWithValue("@cheque", cheque);
            command.Parameters.AddWithValue("@voucher", voucher);
            command.Parameters.AddWithValue("@accountAmount", account);
        }

    }

    public sealed class SaveSalesDocumentRequest
    {
        /// <summary>
        /// Normal document selection value from the page:
        /// 1=Tax Invoice, 2=Credit Note, 3=Quotation, 4=Sales Order.
        /// New saves use pending values 110, 120, 3 and 4. Updating a reloaded pending
        /// Tax Invoice/Credit Note finalises it to normal values 1/2.
        /// </summary>
        public int DocType { get; set; }
        /// <summary>True when Update [F3] is used to create/finalise the document immediately.</summary>
        public bool FinaliseDocument { get; set; }
        /// <summary>Leave blank for a new document; provide the existing number to update a pending document.</summary>
        public string? ExistingDocumentNumber { get; set; }
        public string StoreCode { get; set; } = string.Empty;
        public string CustomerCode { get; set; } = string.Empty;
        public string? UserId { get; set; }
        public string? TillNumber { get; set; }
        public string? SalesCode { get; set; }
        public DateTime? SaleDate { get; set; }
        public string? Reference { get; set; }
        public string? Period { get; set; }
        public decimal DocumentDiscount { get; set; }
        public decimal DocumentDiscountPercent { get; set; }
        public decimal TotalWeight { get; set; }
        public decimal ChangeAmount { get; set; }
        public string? PaymentType { get; set; }
        public List<SplitPaymentRequest>? SplitPayments { get; set; }
        public string? Delivery1 { get; set; }
        public string? Delivery2 { get; set; }
        public string? Delivery3 { get; set; }
        public string? Delivery4 { get; set; }
        public string? Delivery5 { get; set; }
        public List<SalesDocumentLineRequest> Lines { get; set; } = new();
    }

    public sealed class SplitPaymentRequest
    {
        public string? Method { get; set; }
        public decimal Amount { get; set; }
    }

    public sealed class SalesDocumentLineRequest
    {
        public string ItemCode { get; set; } = string.Empty;
        /// <summary>I=Inventory Item, G=General Ledger, R=Remark. Defaults to I for older clients.</summary>
        public string LineType { get; set; } = "I";
        public string? Description { get; set; }
        public decimal Quantity { get; set; }
        public decimal ExclPrice { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal TaxPercent { get; set; }
        public string? TaxCode { get; set; }
        public decimal CostPrice { get; set; }
        public string? StoreCode { get; set; }
        public string? Unit { get; set; }
        public string? SourceDocumentNumber { get; set; }
        public int SourceDocumentLineId { get; set; }
        public string? SourceDocumentType { get; set; }
        public decimal SourceQuantity { get; set; }
    }
}
