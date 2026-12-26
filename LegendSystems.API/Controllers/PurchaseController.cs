using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Data;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/purchases")]
    [Authorize]
    public sealed class PurchaseController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<PurchaseController> _logger;
        public PurchaseController(ILogger<PurchaseController> logger) => _logger = logger;

        private CompanyScope? Scope => CompanyAssignedStores.Resolve(HttpContext);

        [NonAction]
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (Scope is null)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }
            await next();
        }

        private bool CanAccessType(int type)
        {
            var permission = type switch
            {
                10 => "ERPSupplierInvoice",
                11 => "ERPReturnDebit",
                12 => "ERPPurchaseOrder",
                13 => "ERPGRN",
                _ => ""
            };
            return Scope is not null && permission.Length > 0 &&
                Scope.Permissions.TryGetValue(permission, out var allowed) && allowed == 1;
        }

        private MySqlConnection CreateCompanyConnection() =>
            throw new InvalidOperationException("A central company session is required.");

        // POST api/purchases/save
        // 10 = Supplier Invoice, 11 = Return & Debit,
        // 12 = Purchase Order, 13 = Goods Received Note.
        [HttpPost("save")]
        [CompanyOperation("POST", "purchase-document-read", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public Task<IActionResult> Save([FromBody] SavePurchaseDocumentRequest request, CancellationToken cancellationToken)
            => SaveCore(request, cancellationToken);

        private async Task<IActionResult> SaveCore(
            [FromBody] SavePurchaseDocumentRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "A supplier document payload is required." });

            request.StoreCode = (request.StoreCode ?? string.Empty).Trim();
            request.SupplierCode = (request.SupplierCode ?? string.Empty).Trim();
            request.ExistingDocumentNumber = (request.ExistingDocumentNumber ?? string.Empty).Trim();

            if (request.StoreCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });

            if (!CanAccessType(request.DocType) || !CompanyAssignedStores.Allows(Scope, request.StoreCode))
                return StatusCode(403);
            if (request.Lines?.Any(x => !string.IsNullOrWhiteSpace(x.StoreCode) &&
                !string.Equals(x.StoreCode.Trim(), request.StoreCode, StringComparison.OrdinalIgnoreCase)) == true)
                return BadRequest(new { success = false, message = "All lines must belong to the document store." });

            if (string.IsNullOrWhiteSpace(request.SupplierCode))
                return BadRequest(new { success = false, message = "Select a supplier before saving this document." });

            if (!DocumentTypes.TryGetValue(request.DocType, out var docInfo))
                return BadRequest(new { success = false, message = "Unsupported supplier document type. Use 10, 11, 12 or 13." });

            if (request.Lines == null || request.Lines.Count == 0)
                return BadRequest(new { success = false, message = "Add at least one item before saving." });

            if (request.Lines.Any(x =>
                string.IsNullOrWhiteSpace(x.ItemCode) ||
                x.Quantity <= 0 ||
                x.ExclPrice < 0 ||
                x.DiscountPercent < 0 ||
                x.DiscountPercent > 100 ||
                x.TaxPercent < 0))
            {
                return BadRequest(new { success = false, message = "One or more supplier lines contain invalid item, quantity, price, VAT or discount values." });
            }

            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateCompanyConnection, cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            string currentStage = "Starting supplier document save";

            try
            {
                _logger.LogInformation(
                    "PURCHASE SAVE STARTED | DocType={DocType} | Store={Store} | Supplier={Supplier} | Lines={LineCount}",
                    request.DocType, request.StoreCode, request.SupplierCode, request.Lines.Count);

                Console.WriteLine(
                    $"[PURCHASE SAVE] Started | DocType={request.DocType} | Store={request.StoreCode} | Supplier={request.SupplierCode} | Lines={request.Lines.Count}");

                bool isUpdate = !string.IsNullOrWhiteSpace(request.ExistingDocumentNumber);
                string documentNumber;
                DateTime documentDate = request.DocumentDate?.Date ?? DateTime.Today;
                DateTime deliveryDate = request.DeliveryDate?.Date ?? documentDate;
                TimeSpan documentTime = DateTime.Now.TimeOfDay;
                string userId = GetLoggedInUsername();

                var calculatedLines = request.Lines.Select(CalculateLine).ToList();
                decimal linesExcl = calculatedLines.Sum(x => x.LineExcl);
                decimal linesTax = calculatedLines.Sum(x => x.Tax);
                decimal linesIncl = linesExcl + linesTax;
                decimal documentDiscount = Math.Max(0m, request.DocumentDiscount);
                decimal documentDiscountPercent = Math.Max(0m, request.DocumentDiscountPercent);

                if (documentDiscount > linesIncl)
                    return BadRequest(new { success = false, message = "Document discount cannot exceed the document total." });

                decimal discountRatio = linesIncl > 0m ? (linesIncl - documentDiscount) / linesIncl : 1m;
                decimal finalTax = Math.Round(linesTax * discountRatio, 3, MidpointRounding.AwayFromZero);
                decimal finalIncl = Math.Round(linesIncl - documentDiscount, 3, MidpointRounding.AwayFromZero);
                decimal finalExcl = Math.Round(finalIncl - finalTax, 3, MidpointRounding.AwayFromZero);

                _logger.LogInformation(
                    "PURCHASE HEADER TOTALS | DocType={DocType} | LinesExcl={LinesExcl} | LinesTax={LinesTax} | DocumentDiscount={DocumentDiscount} | FinalExcl={FinalExcl} | FinalTax={FinalTax} | FinalIncl={FinalIncl}",
                    request.DocType, linesExcl, linesTax, documentDiscount,
                    finalExcl, finalTax, finalIncl);

                if (isUpdate)
                {
                    currentStage = "Verifying existing supplier document";
                    documentNumber = request.ExistingDocumentNumber;

                    const string verifySql = @"
                        SELECT doc_type, store, supplier_num, status
                        FROM tblsalesheader
                        WHERE doc_number = @docNumber
                        LIMIT 2
                        FOR UPDATE;";

                    await using var verify = new MySqlCommand(verifySql, connection, transaction);
                    verify.Parameters.AddWithValue("@docNumber", documentNumber);
                    await using var reader = await verify.ExecuteReaderAsync(cancellationToken);

                    if (!await reader.ReadAsync(cancellationToken))
                        return NotFound(new { success = false, message = "The supplier document to update was not found." });

                    int existingType = Convert.ToInt32(reader["doc_type"]);
                    string existingStore = Convert.ToString(reader["store"]) ?? string.Empty;
                    string existingSupplier = Convert.ToString(reader["supplier_num"]) ?? string.Empty;
                    string existingStatus = Convert.ToString(reader["status"]) ?? string.Empty;
                    if (await reader.ReadAsync(cancellationToken))
                        return Conflict(new { success = false, message = "Duplicate document numbers found." });
                    await reader.CloseAsync();

                    if (existingType != request.DocType ||
                        !string.Equals(existingStore, request.StoreCode, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(existingSupplier, request.SupplierCode, StringComparison.OrdinalIgnoreCase))
                    {
                        return BadRequest(new { success = false, message = "The existing document type, store or supplier does not match this document." });
                    }

                    if (!string.Equals(existingStatus, "pending", StringComparison.OrdinalIgnoreCase))
                        return Conflict(new { success = false, message = "Only pending supplier documents can be edited." });

                    const string updateHeaderSql = @"
                        UPDATE tblsalesheader SET
                            sale_date = @saleDate,
                            sale_time = CURTIME(),
                            user_id = @userId,
                            doc_desc = @docDesc,
                            supplier_num = @supplier,
                            total_incl = @totalIncl,
                            disc_percent = @discPercent,
                            discount = @discount,
                            total_tax = @totalTax,
                            items_total = @itemsTotal,
                            store = @store,
                            delivery_1 = @delivery1,
                            delivery_2 = @delivery2,
                            delivery_3 = @delivery3,
                            delivery_4 = @delivery4,
                            delivery_5 = @delivery5,
                            reference_1 = @reference,
                            delivery_date = @deliveryDate,
                            weight_total = @weightTotal,
                            on_hold = @onHold,
                            status = 'pending'
                        WHERE doc_number = @docNumber AND store = @store AND doc_type = @docType AND supplier_num = @supplier;";

                    await using var updateHeader = new MySqlCommand(updateHeaderSql, connection, transaction);
                    AddHeaderParameters(updateHeader, request, documentNumber, userId, documentDate,
                        finalIncl, finalTax, linesExcl, documentDiscount, documentDiscountPercent,
                        deliveryDate, docInfo.Description);
                    updateHeader.Parameters.AddWithValue("@docType", request.DocType);
                    await updateHeader.ExecuteNonQueryAsync(cancellationToken);

                    await using var deleteLines = new MySqlCommand(
                        "DELETE FROM tblsaleslines WHERE doc_number = @docNumber AND store = @store AND doc_type = @docType AND supplier = @supplier;", connection, transaction);
                    deleteLines.Parameters.AddWithValue("@docNumber", documentNumber);
                    deleteLines.Parameters.AddWithValue("@store", request.StoreCode);
                    deleteLines.Parameters.AddWithValue("@docType", request.DocType);
                    deleteLines.Parameters.AddWithValue("@supplier", request.SupplierCode);
                    await deleteLines.ExecuteNonQueryAsync(cancellationToken);
                }
                else
                {
                    currentStage = $"Reading document number prefix/counter ({docInfo.PrefixColumn}, {docInfo.CounterColumn})";
                    _logger.LogInformation("PURCHASE SAVE | Stage: {Stage}", currentStage);
                    Console.WriteLine($"[PURCHASE SAVE] Stage: {currentStage}");

                    // Lock the store row to prevent two users allocating the same supplier document number.
                    string numberSql = $@"
                        SELECT COALESCE(`{docInfo.PrefixColumn}`, '') AS Prefix,
                               COALESCE(`{docInfo.CounterColumn}`, 0) AS CurrentCounter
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
                    _logger.LogInformation("PURCHASE SAVE | Generated document number: {DocumentNumber}", documentNumber);
                    Console.WriteLine($"[PURCHASE SAVE] Generated document number: {documentNumber}");

                    currentStage = "Updating document number counter";
                    string incrementSql = $"UPDATE tblmultistore SET `{docInfo.CounterColumn}` = @nextCounter WHERE code = @store;";
                    await using (var increment = new MySqlCommand(incrementSql, connection, transaction))
                    {
                        increment.Parameters.AddWithValue("@nextCounter", nextCounter);
                        increment.Parameters.AddWithValue("@store", request.StoreCode);
                        if (await increment.ExecuteNonQueryAsync(cancellationToken) != 1)
                            throw new InvalidOperationException("Unable to reserve the next supplier document number.");
                    }

                    currentStage = "Inserting supplier document header into tblsalesheader";
                    const string insertHeaderSql = @"
                        INSERT INTO tblsalesheader
                        (
                            doc_number, till_num, user_id, doc_type, doc_desc,
                            sale_date, sale_time, total_incl, disc_percent, discount,
                            total_tax, customer, sales_code, store, supplier_num,
                            delivery_1, delivery_2, delivery_3, delivery_4, delivery_5,
                            reference_1, total_cost, weight_total, items_total,
                            delivery_date, on_hold, status, import_status,
                            total_tender, cash, credit_card, eft, debit_card,
                            cheque, voucher, account
                        )
                        VALUES
                        (
                            @docNumber, @tillNum, @userId, @docType, @docDesc,
                            @saleDate, @saleTime, @totalIncl, @discPercent, @discount,
                            @totalTax, '', '', @store, @supplier,
                            @delivery1, @delivery2, @delivery3, @delivery4, @delivery5,
                            @reference, 0, @weightTotal, @itemsTotal,
                            @deliveryDate, @onHold, 'pending', 0,
                            0, 0, 0, 0, 0, 0, 0, 0
                        );";

                    await using var insertHeader = new MySqlCommand(insertHeaderSql, connection, transaction);
                    AddHeaderParameters(insertHeader, request, documentNumber, userId, documentDate,
                        finalIncl, finalTax, linesExcl, documentDiscount, documentDiscountPercent,
                        deliveryDate, docInfo.Description);
                    insertHeader.Parameters.AddWithValue("@saleTime", documentTime);
                    insertHeader.Parameters.AddWithValue("@docType", request.DocType);
                    insertHeader.Parameters.AddWithValue("@tillNum", string.IsNullOrWhiteSpace(request.TillNumber) ? "001" : request.TillNumber.Trim());
                    await insertHeader.ExecuteNonQueryAsync(cancellationToken);
                }

                currentStage = "Preparing supplier document lines for tblsaleslines";
                const string insertLineSql = @"
                    INSERT INTO tblsaleslines
                    (
                        doc_number, item_code, description, quantity,
                        excl_price, incl_price, tax, tax_per, incl_line_total,
                        store, total_incl_disc, sale_date, sale_time, customer,
                        supplier, cost_price, tax_type, doc_type, unit,
                        discount, discount_perc, period, type, status,
                        int_line_excl, int_line_incl, int_line_tax, int_line_total
                    )
                    VALUES
                    (
                        @docNumber, @itemCode, @description, @quantity,
                        @exclPrice, @inclPrice, @tax, @taxPercent, @lineIncl,
                        @store, @lineIncl, @saleDate, @saleTime, '',
                        @supplier, @costPrice, @taxType, @docType, @unit,
                        @lineDiscount, @discountPercent, @period, 'I', -1,
                        @lineExcl, @lineIncl, @tax, @lineIncl
                    );";

                int lineNumber = 0;
                foreach (var line in calculatedLines)
                {
                    lineNumber++;
                    currentStage = $"Inserting line {lineNumber}/{calculatedLines.Count} (item {line.ItemCode}) into tblsaleslines";
                    await using var insertLine = new MySqlCommand(insertLineSql, connection, transaction);
                    insertLine.Parameters.AddWithValue("@docNumber", documentNumber);
                    insertLine.Parameters.AddWithValue("@itemCode", line.ItemCode);
                    insertLine.Parameters.AddWithValue("@description", line.Description);
                    insertLine.Parameters.AddWithValue("@quantity", line.Quantity);
                    insertLine.Parameters.AddWithValue("@exclPrice", line.ExclPrice);
                    insertLine.Parameters.AddWithValue("@inclPrice", line.InclPrice);
                    insertLine.Parameters.AddWithValue("@tax", line.Tax);
                    insertLine.Parameters.AddWithValue("@taxPercent", line.TaxPercent);
                    insertLine.Parameters.AddWithValue("@lineIncl", line.LineIncl);
                    insertLine.Parameters.AddWithValue("@store", string.IsNullOrWhiteSpace(line.StoreCode) ? request.StoreCode : line.StoreCode.Trim());
                    insertLine.Parameters.AddWithValue("@saleDate", documentDate);
                    insertLine.Parameters.AddWithValue("@saleTime", documentTime);
                    insertLine.Parameters.AddWithValue("@supplier", request.SupplierCode);
                    insertLine.Parameters.AddWithValue("@costPrice", line.ExclPrice);
                    insertLine.Parameters.AddWithValue("@taxType", line.TaxCode);
                    insertLine.Parameters.AddWithValue("@docType", request.DocType.ToString());
                    insertLine.Parameters.AddWithValue("@unit", string.IsNullOrWhiteSpace(line.Unit) ? "EA" : line.Unit.Trim());
                    insertLine.Parameters.AddWithValue("@lineDiscount", line.DiscountAmount);
                    insertLine.Parameters.AddWithValue("@discountPercent", line.DiscountPercent);
                    insertLine.Parameters.AddWithValue("@period", string.IsNullOrWhiteSpace(request.Period) ? "01" : request.Period.Trim());
                    insertLine.Parameters.AddWithValue("@lineExcl", line.LineExcl);

                    _logger.LogInformation(
                        "PURCHASE LINE VALUES | Doc={DocumentNumber} | Item={ItemCode} | Qty={Quantity} | ExclPrice={ExclPrice} | InclPrice={InclPrice} | TaxPercent={TaxPercent} | Tax={Tax} | LineExcl={LineExcl} | LineIncl={LineIncl} | Discount={Discount}",
                        documentNumber, line.ItemCode, line.Quantity, line.ExclPrice,
                        line.InclPrice, line.TaxPercent, line.Tax, line.LineExcl,
                        line.LineIncl, line.DiscountAmount);

                    await insertLine.ExecuteNonQueryAsync(cancellationToken);
                }

                // When a GRV is created from a Purchase Order, update the source PO line
                // quantities in the same transaction. A PO is marked used only when every
                // line has zero outstanding quantity (no back order remains).
                if (request.DocType == 13 && !isUpdate)
                {
                    currentStage = "Updating linked Purchase Order quantities";
                    var linkedLines = request.Lines
                        .Where(x => !string.IsNullOrWhiteSpace(x.SourceDocumentNumber) &&
                                    x.SourceDocumentLineId.HasValue &&
                                    x.SourceDocumentLineId.Value > 0)
                        .GroupBy(x => new
                        {
                            DocumentNumber = x.SourceDocumentNumber!.Trim(),
                            LineId = x.SourceDocumentLineId!.Value
                        })
                        .Select(g => new
                        {
                            g.Key.DocumentNumber,
                            g.Key.LineId,
                            Quantity = g.Sum(x => x.Quantity)
                        })
                        .ToList();

                    foreach (var linkedLine in linkedLines)
                    {
                        const string sourceLineSql = @"
                            SELECT
                                ABS(COALESCE(l.quantity, 0)) AS source_quantity,
                                ABS(COALESCE(l.link_qty, 0)) AS previously_linked,
                                ABS(COALESCE(l.qty_left, 0)) AS stored_outstanding
                            FROM tblsaleslines l
                            INNER JOIN tblsalesheader h ON h.doc_number = l.doc_number
                            WHERE l.ID = @lineId
                              AND l.doc_number = @sourceDocumentNumber
                              AND h.doc_type = 12
                              AND h.supplier_num = @supplierCode
                              AND h.store = @storeCode
                            LIMIT 1
                            FOR UPDATE;";

                        decimal sourceQuantity;
                        decimal previouslyLinked;
                        decimal storedOutstanding;

                        await using (var sourceCommand = new MySqlCommand(sourceLineSql, connection, transaction))
                        {
                            sourceCommand.Parameters.AddWithValue("@lineId", linkedLine.LineId);
                            sourceCommand.Parameters.AddWithValue("@sourceDocumentNumber", linkedLine.DocumentNumber);
                            sourceCommand.Parameters.AddWithValue("@supplierCode", request.SupplierCode);
                            sourceCommand.Parameters.AddWithValue("@storeCode", request.StoreCode);

                            await using var sourceReader = await sourceCommand.ExecuteReaderAsync(cancellationToken);
                            if (!await sourceReader.ReadAsync(cancellationToken))
                                throw new InvalidOperationException(
                                    $"The linked Purchase Order line {linkedLine.LineId} could not be found for PO {linkedLine.DocumentNumber}, this supplier and store.");

                            sourceQuantity = Convert.ToDecimal(sourceReader["source_quantity"]);
                            previouslyLinked = Convert.ToDecimal(sourceReader["previously_linked"]);
                            storedOutstanding = Convert.ToDecimal(sourceReader["stored_outstanding"]);
                        }

                        decimal outstanding = storedOutstanding > 0m
                            ? Math.Min(storedOutstanding, sourceQuantity)
                            : Math.Max(0m, sourceQuantity - previouslyLinked);

                        if (linkedLine.Quantity > outstanding)
                            throw new InvalidOperationException(
                                $"The received quantity for PO {linkedLine.DocumentNumber}, line {linkedLine.LineId} exceeds its outstanding quantity ({outstanding:0.###}).");

                        decimal newLinked = previouslyLinked + linkedLine.Quantity;
                        decimal newOutstanding = Math.Max(0m, sourceQuantity - newLinked);

                        const string updateSourceLineSql = @"
                            UPDATE tblsaleslines
                            SET link_qty = @linkedQuantity,
                                qty_left = @outstandingQuantity
                            WHERE ID = @lineId
                              AND doc_number = @sourceDocumentNumber;";

                        await using var updateSourceLine = new MySqlCommand(updateSourceLineSql, connection, transaction);
                        updateSourceLine.Parameters.AddWithValue("@linkedQuantity", newLinked);
                        updateSourceLine.Parameters.AddWithValue("@outstandingQuantity", newOutstanding);
                        updateSourceLine.Parameters.AddWithValue("@lineId", linkedLine.LineId);
                        updateSourceLine.Parameters.AddWithValue("@sourceDocumentNumber", linkedLine.DocumentNumber);
                        await updateSourceLine.ExecuteNonQueryAsync(cancellationToken);
                    }

                    foreach (string sourcePoNumber in linkedLines
                        .Select(x => x.DocumentNumber)
                        .Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        const string hasBackOrderSql = @"
                            SELECT COUNT(*)
                            FROM tblsaleslines
                            WHERE doc_number = @sourceDocumentNumber
                              AND (
                                  CASE
                                      WHEN COALESCE(qty_left, 0) > 0
                                          THEN ABS(COALESCE(qty_left, 0))
                                      ELSE GREATEST(0, ABS(COALESCE(quantity, 0)) - ABS(COALESCE(link_qty, 0)))
                                  END
                              ) > 0;";

                        int outstandingLines;
                        await using (var outstandingCommand = new MySqlCommand(hasBackOrderSql, connection, transaction))
                        {
                            outstandingCommand.Parameters.AddWithValue("@sourceDocumentNumber", sourcePoNumber);
                            outstandingLines = Convert.ToInt32(
                                await outstandingCommand.ExecuteScalarAsync(cancellationToken));
                        }

                        const string updatePoStatusSql = @"
                            UPDATE tblsalesheader
                            SET invoice_used = @invoiceUsed
                            WHERE doc_number = @sourceDocumentNumber
                              AND doc_type = 12
                              AND supplier_num = @supplierCode
                              AND store = @storeCode;";

                        await using var updatePoStatus = new MySqlCommand(updatePoStatusSql, connection, transaction);
                        updatePoStatus.Parameters.AddWithValue("@invoiceUsed", outstandingLines == 0 ? 1 : 0);
                        updatePoStatus.Parameters.AddWithValue("@sourceDocumentNumber", sourcePoNumber);
                        updatePoStatus.Parameters.AddWithValue("@supplierCode", request.SupplierCode);
                        updatePoStatus.Parameters.AddWithValue("@storeCode", request.StoreCode);
                        await updatePoStatus.ExecuteNonQueryAsync(cancellationToken);
                    }
                }

                // When a Supplier Invoice is saved from a Goods Received Voucher,
                // mark each linked GRV as invoiced. This is deliberately done here,
                // inside the save transaction, rather than when the user merely
                // selects/links the GRV in the UI.
                if (request.DocType == 10 && !isUpdate)
                {
                    currentStage = "Marking linked Goods Received Vouchers as invoiced";

                    var linkedGrvNumbers = request.Lines
                        .Where(x => !string.IsNullOrWhiteSpace(x.SourceDocumentNumber))
                        .Select(x => x.SourceDocumentNumber!.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    foreach (string grvNumber in linkedGrvNumbers)
                    {
                        const string verifyGrvSql = @"
                            SELECT doc_number
                            FROM tblsalesheader
                            WHERE doc_number = @grvNumber
                              AND doc_type = 13
                              AND supplier_num = @supplierCode
                              AND store = @storeCode
                            LIMIT 1
                            FOR UPDATE;";

                        await using (var verifyGrv = new MySqlCommand(verifyGrvSql, connection, transaction))
                        {
                            verifyGrv.Parameters.AddWithValue("@grvNumber", grvNumber);
                            verifyGrv.Parameters.AddWithValue("@supplierCode", request.SupplierCode);
                            verifyGrv.Parameters.AddWithValue("@storeCode", request.StoreCode);

                            var matchedGrv = await verifyGrv.ExecuteScalarAsync(cancellationToken);
                            if (matchedGrv == null || matchedGrv == DBNull.Value)
                            {
                                throw new InvalidOperationException(
                                    $"The linked Goods Received Voucher {grvNumber} was not found for the selected supplier and store.");
                            }
                        }

                        const string updateGrvSql = @"
                            UPDATE tblsalesheader
                            SET invoice_used = 1
                            WHERE doc_number = @grvNumber
                              AND doc_type = 13
                              AND supplier_num = @supplierCode
                              AND store = @storeCode;";

                        await using var updateGrv = new MySqlCommand(updateGrvSql, connection, transaction);
                        updateGrv.Parameters.AddWithValue("@grvNumber", grvNumber);
                        updateGrv.Parameters.AddWithValue("@supplierCode", request.SupplierCode);
                        updateGrv.Parameters.AddWithValue("@storeCode", request.StoreCode);
                        await updateGrv.ExecuteNonQueryAsync(cancellationToken);
                    }
                }

                // Commit every successfully saved supplier document, not only Supplier Invoices.
                currentStage = "Committing supplier document transaction";
                await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(connection, transaction,
                    HttpContext, request.StoreCode, documentNumber, "Purchases", "Saved", "Supplier document",
                    $"Supplier document saved (type {request.DocType})", cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation("PURCHASE SAVE SUCCESS | DocType={DocType} | DocumentNumber={DocumentNumber} | Store={Store}",
                    request.DocType, documentNumber, request.StoreCode);
                Console.WriteLine($"[PURCHASE SAVE] SUCCESS | DocType={request.DocType} | DocumentNumber={documentNumber} | Store={request.StoreCode}");

                return Ok(new
                {
                    success = true,
                    message = isUpdate ? "Pending supplier document updated successfully." : "Supplier document saved successfully.",
                    documentNumber,
                    isUpdate,
                    docType = request.DocType,
                    totals = new
                    {
                        linesExclusive = Math.Round(linesExcl, 3),
                        documentDiscount,
                        exclusive = Math.Round(finalExcl, 3),
                        vat = Math.Round(finalTax, 3),
                        total = Math.Round(finalIncl, 3)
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
                _logger.LogWarning(ex,
                    "PURCHASE SAVE FAILED | Duplicate document number | DocType={DocType} | Store={Store} | MySQL={MySqlError}",
                    request.DocType, request.StoreCode, ex.Message);
                Console.Error.WriteLine($"[PURCHASE SAVE] DUPLICATE NUMBER | DocType={request.DocType} | Store={request.StoreCode}");
                Console.Error.WriteLine(ex.ToString());
                return Conflict(new { success = false, message = "The generated supplier document number already exists. Please retry the save." });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex,
                    "PURCHASE SAVE FAILED | Stage={Stage} | DocType={DocType} | Store={Store} | Supplier={Supplier} | Exception={Exception}",
                    currentStage, request.DocType, request.StoreCode, request.SupplierCode, ex.ToString());

                // Explicit console output is useful when running the API from Visual Studio.
                Console.Error.WriteLine();
                Console.Error.WriteLine("========== PURCHASE SAVE ERROR ==========");
                Console.Error.WriteLine($"Stage: {currentStage}");
                Console.Error.WriteLine($"Document type: {request.DocType}");
                Console.Error.WriteLine($"Store: {request.StoreCode}");
                Console.Error.WriteLine($"Supplier: {request.SupplierCode}");
                Console.Error.WriteLine(ex.ToString());
                Console.Error.WriteLine("==========================================");
                Console.Error.WriteLine();

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to save the supplier document. The transaction was rolled back. Check the API console/output for the detailed error."
                });
            }
        }


        // GET api/purchases/pending
        // Returns pending supplier documents. Pagination defaults to 20 records per page.
        [HttpGet("pending")]
        [CompanyOperation("GET", "purchase-document-read", "docType", "supplierCode", "storeCode", "search", "page", "pageSize")]
        public async Task<IActionResult> GetPendingSupplierDocuments(
            [FromQuery] int? docType,
            [FromQuery] string? supplierCode = null,
            [FromQuery] string? storeCode = null,
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            if (!docType.HasValue || !DocumentTypes.ContainsKey(docType.Value))
                return BadRequest(new { success = false, message = "A valid supplier document type is required. Use 10, 11, 12 or 13." });

            if (!CanAccessType(docType.Value)) return StatusCode(403);
            if (!string.IsNullOrWhiteSpace(storeCode) && !CompanyAssignedStores.Allows(Scope, storeCode.Trim()))
                return StatusCode(403);
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            supplierCode = supplierCode?.Trim();
            storeCode = storeCode?.Trim();
            search = search?.Trim();

            try
            {
                var scope = CompanyAssignedStores.Resolve(HttpContext);
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, CreateCompanyConnection, cancellationToken);

                // Each supplier document type has its own pending flag. Do not combine
                // PO eligibility (invoice_used) with the import_status documents.
                var conditions = new List<string>
                {
                    "((h.doc_type = 12 AND COALESCE(h.invoice_used, 0) = 0) OR " +
                    "(h.doc_type IN (10, 11, 13) AND COALESCE(h.import_status, 0) = 0))"
                };
                await using var countCommand = new MySqlCommand();
                countCommand.Connection = connection;

                conditions.Add("h.doc_type = @docType");
                countCommand.Parameters.AddWithValue("@docType", docType.Value);
                if (!string.IsNullOrWhiteSpace(supplierCode))
                {
                    conditions.Add("h.supplier_num = @supplierCode");
                    countCommand.Parameters.AddWithValue("@supplierCode", supplierCode);
                }
                if (!string.IsNullOrWhiteSpace(storeCode))
                {
                    conditions.Add("h.store = @storeCode");
                    countCommand.Parameters.AddWithValue("@storeCode", storeCode);
                }
                if (!string.IsNullOrWhiteSpace(search))
                {
                    conditions.Add("(h.doc_number LIKE @search OR h.doc_desc LIKE @search OR h.reference_1 LIKE @search)");
                    countCommand.Parameters.AddWithValue("@search", $"%{search}%");
                }

                string whereSql = string.Join(" AND ", conditions) + CompanyAssignedStores.Filter(scope, "h.store");
                CompanyAssignedStores.Bind(countCommand, scope);
                countCommand.CommandText = $"SELECT COUNT(*) FROM tblsalesheader h WHERE {whereSql};";
                int totalRecords = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken));
                int totalPages = totalRecords == 0 ? 0 : (int)Math.Ceiling(totalRecords / (double)pageSize);
                long offset = ((long)page - 1) * pageSize;

                string listSql = $@"
                    SELECT h.doc_number AS documentNumber,
                           h.doc_type AS docType,
                           h.doc_desc AS description,
                           h.sale_date AS documentDate,
                           h.sale_time AS documentTime,
                           h.total_incl AS totalAmount,
                           h.supplier_num AS supplierCode,
                           h.store AS storeCode,
                           h.reference_1 AS reference,
                           h.status
                    FROM tblsalesheader h
                    WHERE {whereSql}
                    ORDER BY h.sale_date DESC, h.sale_time DESC, h.doc_number DESC
                    LIMIT @limit OFFSET @offset;";

                await using var listCommand = new MySqlCommand(listSql, connection);
                foreach (MySqlParameter parameter in countCommand.Parameters)
                    listCommand.Parameters.AddWithValue(parameter.ParameterName, parameter.Value);
                listCommand.Parameters.AddWithValue("@limit", pageSize);
                listCommand.Parameters.AddWithValue("@offset", offset);

                var data = new List<object>();
                await using (var reader = await listCommand.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        data.Add(new
                        {
                            documentNumber = Convert.ToString(reader["documentNumber"]) ?? string.Empty,
                            docType = Convert.ToInt32(reader["docType"]),
                            description = Convert.ToString(reader["description"]) ?? string.Empty,
                            documentDate = reader["documentDate"] == DBNull.Value ? null : reader["documentDate"],
                            documentTime = reader["documentTime"] == DBNull.Value ? null : reader["documentTime"],
                            totalAmount = reader["totalAmount"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["totalAmount"]),
                            supplierCode = Convert.ToString(reader["supplierCode"]) ?? string.Empty,
                            storeCode = Convert.ToString(reader["storeCode"]) ?? string.Empty,
                            reference = Convert.ToString(reader["reference"]) ?? string.Empty,
                            status = Convert.ToString(reader["status"]) ?? string.Empty
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    message = "Pending supplier documents loaded.",
                    page,
                    pageSize,
                    totalRecords,
                    totalPages,
                    hasPreviousPage = page > 1,
                    hasNextPage = page < totalPages,
                    data
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load pending supplier documents.");
                return StatusCode(500, new { success = false, message = "Unable to load pending supplier documents." });
            }
        }

        // GET api/purchases/pending/{documentNumber}?docType=10
        // Retrieves the complete pending supplier document for recall/amendment.
        [HttpGet("pending/{documentNumber}")]
        [CompanyOperation("GET", "purchase-document-read", "docType", "storeCode")]
        public async Task<IActionResult> GetPendingSupplierDocument(
            string documentNumber,
            [FromQuery] int docType,
            CancellationToken cancellationToken,
            [FromQuery] string? storeCode = null)
        {
            if (string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { success = false, message = "A document number is required." });
            if (!DocumentTypes.ContainsKey(docType))
                return BadRequest(new { success = false, message = "Unsupported supplier document type. Use 10, 11, 12 or 13." });

            if (!CanAccessType(docType)) return StatusCode(403);
            if (string.IsNullOrWhiteSpace(storeCode) || storeCode.Trim().Length != 3)
                return BadRequest(new { success = false, message = "A valid storeCode is required." });
            if (!CompanyAssignedStores.Allows(Scope, storeCode.Trim())) return StatusCode(403);

            try
            {
                var scope = CompanyAssignedStores.Resolve(HttpContext);
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, CreateCompanyConnection, cancellationToken);

                var scopedStore = " AND store = @storeCode";
                var headerSql = $@"
                    SELECT doc_number, doc_type, doc_desc, sale_date, sale_time,
                           total_incl, disc_percent, discount, total_tax, items_total,
                           supplier_num, store, delivery_1, delivery_2, delivery_3,
                           delivery_4, delivery_5, reference_1, delivery_date,
                           weight_total, on_hold, status
                    FROM tblsalesheader
                    WHERE doc_number = @documentNumber
                      AND doc_type = @docType{scopedStore}
                      AND ((doc_type = 12 AND COALESCE(invoice_used, 0) = 0)
                           OR (doc_type IN (10, 11, 13) AND COALESCE(import_status, 0) = 0))
                    LIMIT 2;";

                Dictionary<string, object?>? header = null;
                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    command.Parameters.AddWithValue("@documentNumber", documentNumber.Trim());
                    command.Parameters.AddWithValue("@docType", docType);
                    if (scope is not null) command.Parameters.AddWithValue("@storeCode", storeCode!.Trim());
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        header = new Dictionary<string, object?>();
                        for (int i = 0; i < reader.FieldCount; i++)
                            header[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        if (await reader.ReadAsync(cancellationToken)) return Conflict(new { success = false, message = "Duplicate supplier documents found." });
                    }
                }

                if (header == null)
                    return NotFound(new { success = false, message = "The pending supplier document was not found." });

                var lineScope = " AND store = @storeCode AND doc_type = @docType AND supplier = @supplierCode";
                var linesSql = $@"
                    SELECT ID AS lineId, item_code AS itemCode, description,
                           quantity, excl_price AS exclPrice, incl_price AS inclPrice,
                           tax, tax_per AS taxPercent, incl_line_total AS inclLineTotal,
                           store, cost_price AS costPrice, tax_type AS taxType,
                           unit, discount, discount_perc AS discountPercent,
                           type AS lineType
                    FROM tblsaleslines
                    WHERE doc_number = @documentNumber{lineScope}
                    ORDER BY ID;";

                var lines = new List<Dictionary<string, object?>>();
                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    if (scope is not null)
                    {
                        command.Parameters.AddWithValue("@storeCode", storeCode!.Trim());
                        command.Parameters.AddWithValue("@docType", docType);
                        command.Parameters.AddWithValue("@supplierCode", header["supplier_num"]);
                    }
                    command.Parameters.AddWithValue("@documentNumber", documentNumber.Trim());
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var line = new Dictionary<string, object?>();
                        for (int i = 0; i < reader.FieldCount; i++)
                            line[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        lines.Add(line);
                    }
                }

                return Ok(new
                {
                    success = true,
                    message = "Pending supplier document retrieved.",
                    data = new { header, lines }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to recall pending supplier document {DocumentNumber}.", documentNumber);
                return StatusCode(500, new { success = false, message = "Unable to retrieve the selected supplier document." });
            }
        }

        private static readonly IReadOnlyDictionary<int, PurchaseDocumentTypeInfo> DocumentTypes =
            new Dictionary<int, PurchaseDocumentTypeInfo>
            {
                [10] = new("Supplier Invoice", "supplier_invoice", "code_7"),
                [11] = new("Supplier Credit Note", "returndebit", "code_8"),
                [12] = new("Purchase Order", "purchase_order", "code_6"),
                [13] = new("Goods Received Note", "grn", "code_9")
            };

        private static CalculatedPurchaseLine CalculateLine(PurchaseDocumentLineRequest line)
        {
            decimal grossExcl = line.Quantity * line.ExclPrice;
            decimal discountAmount = Math.Round(grossExcl * line.DiscountPercent / 100m, 3, MidpointRounding.AwayFromZero);
            decimal lineExcl = Math.Round(grossExcl - discountAmount, 3, MidpointRounding.AwayFromZero);
            decimal tax = Math.Round(lineExcl * line.TaxPercent / 100m, 3, MidpointRounding.AwayFromZero);
            decimal lineIncl = Math.Round(lineExcl + tax, 3, MidpointRounding.AwayFromZero);
            decimal inclPrice = Math.Round(line.ExclPrice * (1m + line.TaxPercent / 100m), 3, MidpointRounding.AwayFromZero);

            return new CalculatedPurchaseLine
            {
                ItemCode = line.ItemCode.Trim(),
                Description = line.Description ?? string.Empty,
                Quantity = line.Quantity,
                ExclPrice = line.ExclPrice,
                InclPrice = inclPrice,
                TaxPercent = line.TaxPercent,
                Tax = tax,
                LineExcl = lineExcl,
                LineIncl = lineIncl,
                DiscountPercent = line.DiscountPercent,
                DiscountAmount = discountAmount,
                TaxCode = line.TaxCode ?? "001",
                StoreCode = line.StoreCode,
                Unit = line.Unit
            };
        }

        private static void AddHeaderParameters(
            MySqlCommand command,
            SavePurchaseDocumentRequest request,
            string documentNumber,
            string userId,
            DateTime documentDate,
            decimal totalIncl,
            decimal totalTax,
            decimal itemsTotal,
            decimal discount,
            decimal discountPercent,
            DateTime deliveryDate,
            string description)
        {
            command.Parameters.AddWithValue("@docNumber", documentNumber);
            command.Parameters.AddWithValue("@userId", userId);
            command.Parameters.AddWithValue("@saleDate", documentDate);
            command.Parameters.AddWithValue("@totalIncl", totalIncl);
            command.Parameters.AddWithValue("@discPercent", discountPercent);
            command.Parameters.AddWithValue("@discount", discount);
            command.Parameters.AddWithValue("@totalTax", totalTax);
            command.Parameters.AddWithValue("@itemsTotal", itemsTotal);
            command.Parameters.AddWithValue("@store", request.StoreCode);
            command.Parameters.AddWithValue("@supplier", request.SupplierCode);
            command.Parameters.AddWithValue("@delivery1", request.Delivery1 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery2", request.Delivery2 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery3", request.Delivery3 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery4", request.Delivery4 ?? string.Empty);
            command.Parameters.AddWithValue("@delivery5", request.Delivery5 ?? string.Empty);
            command.Parameters.AddWithValue("@reference", request.Reference ?? string.Empty);
            command.Parameters.AddWithValue("@deliveryDate", deliveryDate);
            command.Parameters.AddWithValue("@weightTotal", request.TotalWeight);
            command.Parameters.AddWithValue("@onHold", request.OnHold ? 1 : 0);
            command.Parameters.AddWithValue("@docDesc", description.ToUpperInvariant());
        }

        private string GetLoggedInUsername() => Scope?.Username
            ?? throw new UnauthorizedAccessException("A central company session is required.");

        private sealed record PurchaseDocumentTypeInfo(string Description, string PrefixColumn, string CounterColumn);

        private sealed class CalculatedPurchaseLine
        {
            public string ItemCode { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public decimal Quantity { get; set; }
            public decimal ExclPrice { get; set; }
            public decimal InclPrice { get; set; }
            public decimal TaxPercent { get; set; }
            public decimal Tax { get; set; }
            public decimal LineExcl { get; set; }
            public decimal LineIncl { get; set; }
            public decimal DiscountPercent { get; set; }
            public decimal DiscountAmount { get; set; }
            public string TaxCode { get; set; } = "001";
            public string? StoreCode { get; set; }
            public string? Unit { get; set; }
        }
    }

    public sealed class SavePurchaseDocumentRequest
    {
        public int DocType { get; set; }
        public string? ExistingDocumentNumber { get; set; }
        public string StoreCode { get; set; } = string.Empty;
        public string SupplierCode { get; set; } = string.Empty;
        public string? UserId { get; set; }
        public string? TillNumber { get; set; }
        public DateTime? DocumentDate { get; set; }
        public DateTime? DeliveryDate { get; set; }
        public string? Reference { get; set; }
        public string? Period { get; set; }
        public decimal DocumentDiscount { get; set; }
        public decimal DocumentDiscountPercent { get; set; }
        public decimal TotalWeight { get; set; }
        public bool OnHold { get; set; }
        public List<PurchaseDocumentLineRequest> Lines { get; set; } = new();
        public string? Delivery1 { get; set; }
        public string? Delivery2 { get; set; }
        public string? Delivery3 { get; set; }
        public string? Delivery4 { get; set; }
        public string? Delivery5 { get; set; }
    }

    public sealed class PurchaseDocumentLineRequest
    {
        public string ItemCode { get; set; } = string.Empty;
        public string? Description { get; set; }
        public decimal Quantity { get; set; }
        public decimal ExclPrice { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal TaxPercent { get; set; } = 15m;
        public string? TaxCode { get; set; }
        public string? StoreCode { get; set; }
        public string? Unit { get; set; }

        // Populated when this GRV line was transferred from a Purchase Order.
        public string? SourceDocumentNumber { get; set; }
        public int? SourceDocumentLineId { get; set; }
    }
}
