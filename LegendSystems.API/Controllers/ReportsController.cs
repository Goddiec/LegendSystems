using System.Data;
using LegendSystems.API.Services;
using MimeKit;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/reports")]
public sealed partial class ReportsController(ILogger<ReportsController> logger) : ControllerBase
{
    [HttpGet("inventory-price-listing")]
    [CompanyOperation("GET", "ERPReportsInventory", "storeFrom", "storeTo", "categoryFrom", "categoryTo")]
    public async Task<IActionResult> InventoryPriceListing(
        string storeFrom, string storeTo, string categoryFrom, string categoryTo, CancellationToken cancellationToken)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope ||
            !LegendSystems.API.Reports.LegacyInventoryCategoryListing.CanOpen(scope) ||
            !CompanyAssignedStores.Allows(scope, storeFrom) || !CompanyAssignedStores.Allows(scope, storeTo))
            return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (string.IsNullOrWhiteSpace(categoryFrom) || string.IsNullOrWhiteSpace(categoryTo) ||
            categoryFrom.Length > 64 || categoryTo.Length > 64 || string.CompareOrdinal(storeFrom, storeTo) > 0)
            return BadRequest(new { message = "Select a valid store and category range." });

        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
        // The original load_report_item_price_list launcher filters view_stock_price by both inclusive ranges.
        using var command = new MySqlCommand("""
            SELECT item_code, description_1, category_main, category_name, store_code,
                   selling_incl_1, selling_incl_2, selling_incl_3, selling_incl_4, selling_incl_5,
                   selling_incl_6, selling_incl_7, selling_incl_8, selling_incl_9, selling_incl_10, special_price_incl
            FROM view_stock_price
            WHERE store_code BETWEEN @StoreFrom AND @StoreTo AND category_main BETWEEN @CategoryFrom AND @CategoryTo
            """ + CompanyAssignedStores.Filter(scope, "store_code"), connection);
        command.Parameters.AddWithValue("@StoreFrom", storeFrom);
        command.Parameters.AddWithValue("@StoreTo", storeTo);
        command.Parameters.AddWithValue("@CategoryFrom", categoryFrom.Trim());
        command.Parameters.AddWithValue("@CategoryTo", categoryTo.Trim());
        CompanyAssignedStores.Bind(command, scope);
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
                row.Add(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
            rows.Add(row);
        }
        return Ok(rows);
    }

    [HttpGet("sales-analysis-codes")]
    [CompanyOperation("GET", "ERPReportsCustomers", "from", "to")]
    public async Task<IActionResult> SalesAnalysisCodes([FromQuery] string from, [FromQuery] string to, CancellationToken cancellationToken)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope ||
            !scope.Permissions.TryGetValue("ERPReports", out var reports) || reports != 1 ||
            !scope.Permissions.TryGetValue("ERPReportsCustomers", out var customers) || customers != 1)
            return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || from.Length > 64 || to.Length > 64)
            return BadRequest(new { message = "Enter a valid sales code range." });

        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
        // ERP_Lite MaininterfaceERP: rpt_sales_code_report launch query.
        await using var command = new MySqlCommand(
            "SELECT Code, Description FROM tblsalesman WHERE Code BETWEEN @From AND @To", connection);
        command.Parameters.AddWithValue("@From", from.Trim());
        command.Parameters.AddWithValue("@To", to.Trim());
        var rows = new List<object>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            rows.Add(new { code = reader.GetString(0), description = reader.IsDBNull(1) ? null : reader.GetString(1) });
        return Ok(rows);
    }

    [HttpGet("supplier-invoice-lookup")]
    [CompanyOperation("GET", "ERPReportsSuppliers", "kind", "storeCode", "search", StoreQuery = "storeCode")]
    public async Task<IActionResult> SupplierInvoiceLookup(string kind, string storeCode, string? search, CancellationToken cancellationToken)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope ||
            !CompanyAssignedStores.Allows(scope, storeCode) || !LegendSystems.API.Reports.SupplierInvoiceDocuments.CanOpen(scope))
            return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (kind is not ("supplier" or "invoice") || search?.Length > 100)
            return BadRequest(new { message = "Enter a supplier or invoice lookup filter." });

        var sql = kind == "supplier" ? """
            SELECT Code, Description FROM tblsuppliers
            WHERE Store = @Store AND (LOCATE(@Search, Code) > 0 OR LOCATE(@Search, Description) > 0)
            ORDER BY Code LIMIT 50
            """ : """
            SELECT s.doc_number, COALESCE(c.Description, s.supplier_num, '')
            FROM tblsalesheader s
            LEFT JOIN tblsuppliers c ON c.Code = s.supplier_num AND c.Store = s.store
            WHERE s.store = @Store AND s.doc_type = 10
              AND (LOCATE(@Search, s.doc_number) > 0 OR LOCATE(@Search, c.Description) > 0)
            ORDER BY s.sale_date DESC, s.doc_number DESC LIMIT 50
            """;
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Store", storeCode);
        command.Parameters.AddWithValue("@Search", search?.Trim() ?? "");
        var results = new List<object>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new { code = reader.GetString(0), description = reader.IsDBNull(1) ? "" : reader.GetString(1) });
        return Ok(results);
    }

    [HttpGet("customer-document-pdf")]
    [CompanyOperation("GET", "sales-document-pdf", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode")]
    public async Task<IActionResult> SalesDocumentPdf([FromQuery] string documentNumber,
        [FromQuery] int docType, [FromQuery] string storeCode, CancellationToken cancellationToken)
    {
        documentNumber = documentNumber?.Trim() ?? "";
        storeCode = storeCode?.Trim() ?? "";
        if (documentNumber.Length is 0 or > 100 || storeCode.Length is 0 or > 45 || docType is < 1 or > 4)
            return BadRequest(new { message = "A valid document number, type and store are required." });
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        if (scope is null || !scope.Stores.Contains(storeCode, StringComparer.Ordinal)) return Forbid();
        string[] permissions = docType switch
        {
            1 => ["ERPTaxinvoice", "ERPCopyInvoice", "POSReprintInvoice", "POSReprintDocument"],
            2 => ["ERPCreditNote", "POSCreditNote", "POSReprintDocument"],
            3 => ["ERPQuotation"],
            4 => ["ERPSalesOrder"],
            _ => []
        };
        if (!permissions.Any(p => scope.Permissions.TryGetValue(p, out var value) && value == 1)) return Forbid();
        try
        {
            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            await using var command = new MySqlCommand(@"SELECT * FROM view_customer_print_documents
                WHERE doc_number = @number AND doc_type = @type AND store = @store
                ORDER BY line_id", connection);
            command.Parameters.AddWithValue("@number", documentNumber);
            command.Parameters.AddWithValue("@type", docType);
            command.Parameters.AddWithValue("@store", storeCode);
            using var data = new DataTable("CustomerDocument");
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                data.Load(reader);
            if (data.Rows.Count == 0) return NotFound(new { message = "Document not found in the selected store." });
            cancellationToken.ThrowIfCancellationRequested();
            using var report = new customer_invoice_report();
            report.BindDocument(data, docType);
            using var output = new MemoryStream();
            report.ExportToPdf(output);
            Response.Headers.CacheControl = "no-store";
            return File(output.ToArray(), "application/pdf");
        }
        catch (MySqlException ex) when (ex.Number is 1146 or 1054 or 1356)
        {
            logger.LogError(ex, "Customer document printing schema is unavailable. Trace {Trace}", HttpContext.TraceIdentifier);
            return StatusCode(503, new { message = "The customer printing view is missing or invalid. Check migration V071." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Customer document PDF generation failed. Trace {Trace}", HttpContext.TraceIdentifier);
            return StatusCode(500, new { message = "Unable to generate the customer document PDF. Check the API log." });
        }
    }
    public sealed record DocumentEmailRequest(string To, string? Cc, string? Subject, string? Body);

    [HttpGet("customer-document-email-defaults")]
    [CompanyOperation("GET", "sales-document-pdf", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode")]
    public async Task<IActionResult> EmailDefaults([FromQuery] string documentNumber,
        [FromQuery] int docType, [FromQuery] string storeCode, CancellationToken cancellationToken)
    {
        if (!CanAccessDocument(docType, storeCode)) return Forbid();
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
        await using var command = new MySqlCommand(@"SELECT d.Email, e.default_subject, e.default_body, e.email_enabled
            FROM view_customer_print_documents d LEFT JOIN tblemailsettings e ON e.id=1
            WHERE d.doc_number=@number AND d.doc_type=@type AND d.store=@store LIMIT 1", connection);
        command.Parameters.AddWithValue("@number", documentNumber);
        command.Parameters.AddWithValue("@type", docType);
        command.Parameters.AddWithValue("@store", storeCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return NotFound();
        string Read(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
        return Ok(new { to = Read(0), subject = Read(1), body = Read(2), enabled = !reader.IsDBNull(3) && reader.GetBoolean(3) });
    }

    [HttpPost("customer-document-email")]
    [CompanyOperation("POST", "sales-document-pdf", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode", MaxBodyBytes = 65536)]
    public async Task<IActionResult> SendDocumentEmail([FromQuery] string documentNumber,
        [FromQuery] int docType, [FromQuery] string storeCode, [FromBody] DocumentEmailRequest request,
        [FromServices] EmailService emailService, CancellationToken cancellationToken)
    {
        if (!CanAccessDocument(docType, storeCode)) return Forbid();
        if (string.IsNullOrWhiteSpace(request.To) || !MailboxAddress.TryParse(request.To, out _) ||
            (request.Cc ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Any(a => !MailboxAddress.TryParse(a.Trim(), out _)) ||
            (request.Subject?.Length ?? 0) > 500 || (request.Body?.Length ?? 0) > 10000)
            return BadRequest(new { message = "Check the recipient, CC, subject and email body." });
        var result = await SalesDocumentPdf(documentNumber, docType, storeCode, cancellationToken);
        if (result is not FileContentResult pdf) return result;
        try
        {
            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            var safeNumber = System.Text.RegularExpressions.Regex.Replace(documentNumber, @"[^a-zA-Z0-9_.-]", "_");
            await emailService.SendAsync(connection, request.To, request.Subject ?? "Document " + documentNumber,
                request.Body ?? "", cancellationToken, pdf.FileContents, safeNumber + ".pdf", request.Cc);
            return Ok(new { success = true, message = "Document accepted by the SMTP server." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Customer document email failed. Trace {Trace}", HttpContext.TraceIdentifier);
            return StatusCode(502, new { message = "Email could not be confirmed. Check company SMTP settings and API logs before retrying." });
        }
    }

    private bool CanAccessDocument(int docType, string storeCode)
    {
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        if (scope is null || !scope.Stores.Contains(storeCode, StringComparer.Ordinal)) return false;
        string[] permissions = docType switch
        {
            1 => ["ERPTaxinvoice", "ERPCopyInvoice", "POSReprintInvoice", "POSReprintDocument"],
            2 => ["ERPCreditNote", "POSCreditNote", "POSReprintDocument"],
            3 => ["ERPQuotation"],
            4 => ["ERPSalesOrder"],
            _ => []
        };
        return permissions.Any(p => scope.Permissions.TryGetValue(p, out var value) && value == 1);
    }

    [HttpGet("supplier-document-pdf")]
    [CompanyOperation("GET", "purchase-document-read", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode")]
    public async Task<IActionResult> SupplierDocumentPdf([FromQuery] string documentNumber,
        [FromQuery] int docType, [FromQuery] string storeCode, CancellationToken cancellationToken)
    {
        documentNumber = documentNumber?.Trim() ?? "";
        storeCode = storeCode?.Trim() ?? "";
        if (documentNumber.Length is 0 or > 100 || storeCode.Length is 0 or > 45 || docType is < 10 or > 13)
            return BadRequest(new { message = "A valid document number, type and store are required." });
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        if (scope is null || !scope.Stores.Contains(storeCode, StringComparer.Ordinal)) return Forbid();
        string[] permissions = docType switch
        {
            10 => ["ERPSupplierInvoice"],
            11 => ["ERPReturnDebit"],
            12 => ["ERPPurchaseOrder"],
            13 => ["ERPGRN"],
            _ => []
        };
        if (!permissions.Any(p => scope.Permissions.TryGetValue(p, out var value) && value == 1)) return Forbid();
        try
        {
            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            using var data = new DataTable("SupplierDocument");
            var session = Guid.NewGuid().ToString("D");
            // Staging rows are never committed; rollback removes only this request's rows.
            await using (var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken))
            {
                MySqlCommand CreateCommand(string sql, bool lineType = false)
                {
                    var cmd = new MySqlCommand(sql, connection, transaction);
                    cmd.Parameters.AddWithValue("@session", session);
                    cmd.Parameters.AddWithValue("@number", documentNumber);
                    if (lineType) cmd.Parameters.AddWithValue("@type", docType.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    else cmd.Parameters.AddWithValue("@type", docType);
                    cmd.Parameters.AddWithValue("@store", storeCode);
                    return cmd;
                }
                await using (var header = CreateCommand(@"INSERT INTO tblreportheader (report_session_id, `doc_number`, `till_num`, `user_id`, `shift_num`, `doc_type`, `doc_desc`, `sale_date`, `sale_time`, `total_incl`, `discount`, `total_tax`, `change_amnt`, `customer`, `sales_code`, `total_tender`, `cash`, `credit_card`, `debit_card`, `cheque`, `voucher`, `account`, `snap_scan`, `zapper`, `extra`, `offline_card`, `fnb_qr`, `round_variance`, `CC_detail`, `DC_detail`, `CQ_detail`, `import_status`, `cashed_up`, `store`, `delivery_1`, `delivery_2`, `delivery_3`, `delivery_4`, `delivery_5`, `contact_name`, `customer_VAT_reg`, `delivery_status`, `delivery_date`, `total_cost`, `supplier_num`, `reference_1`, `reference_2`, `printed`, `deliveryTel`, `disc_per`, `excl_invoice`, `tax_code`, `discount_per`, `eft`, `Over_Tendered`, `Paid`, `DI`, `crm`, `isSpecial`, `gl_num`, `on_hold`, `delivery_notes`, `invoice_used`, `weight_total`, `currency_code`, `exchange_rate`, `count_num`, `Reprinted_By`, `smart_invoice`, `smart_invoice_number`, `sdcId`, `rcptSign`, `mrcNo`, `vsdcRcptPbctDate`, `zraqrcodelink`)
                SELECT @session, `doc_number`, `till_num`, `user_id`, `shift_num`, `doc_type`, `doc_desc`, `sale_date`, `sale_time`, `total_incl`, `discount`, `total_tax`, `change_amnt`, `customer`, `sales_code`, `total_tender`, `cash`, `credit_card`, `debit_card`, `cheque`, `voucher`, `account`, `snap_scan`, `zapper`, `extra`, `offline_card`, `fnb_qr`, `round_variance`, `CC_detail`, `DC_detail`, `CQ_detail`, `import_status`, `cashed_up`, `store`, `delivery_1`, `delivery_2`, `delivery_3`, `delivery_4`, `delivery_5`, `contact_name`, `customer_VAT_reg`, `delivery_status`, `delivery_date`, `total_cost`, `supplier_num`, `reference_1`, `reference_2`, `printed`, `deliveryTel`, `disc_per`, `excl_invoice`, `tax_code`, `discount_per`, `eft`, `Over_Tendered`, `Paid`, `DI`, `crm`, `isSpecial`, `gl_num`, `on_hold`, `delivery_notes`, `invoice_used`, `weight_total`, `currency_code`, `exchange_rate`, `count_num`, `Reprinted_By`, `smart_invoice`, `smart_invoice_number`, `sdcId`, `rcptSign`, `mrcNo`, `vsdcRcptPbctDate`, `zraqrcodelink` FROM tblsalesheader
                WHERE doc_number=@number AND doc_type=@type AND store=@store"))
                    if (await header.ExecuteNonQueryAsync(cancellationToken) != 1)
                        return NotFound(new { message = "Document not found in the selected store." });
                await using (var lines = CreateCommand(@"INSERT INTO tblreportlines (report_session_id, `doc_number`, `item_code`, `description`, `serialNumber`, `unit`, `quantity`, `excl_price`, `incl_price`, `tax`, `tax_per`, `incl_line_total`, `store`, `deposit`, `total_incl_disc`, `sale_date`, `deliver`, `cost_price`, `tax_type`, `rep_code`, `doc_type`, `sale_time`, `customer`, `category`, `lot_item`, `period`, `type`, `net_mass`, `status`, `link`, `link_qty`, `DI`, `discount`, `isSpecial`, `main_item`)
                SELECT @session, `doc_number`, `item_code`, `description`, `serialNumber`, `unit`, `quantity`, `excl_price`, `incl_price`, `tax`, `tax_per`, `incl_line_total`, `store`, `deposit`, `total_incl_disc`, `sale_date`, `deliver`, `cost_price`, `tax_type`, `rep_code`, `doc_type`, `sale_time`, `customer`, `category`, `lot_item`, `period`, `type`, `net_mass`, `status`, `link`, `link_qty`, `DI`, `discount`, `isSpecial`, `main_item` FROM tblsaleslines
                WHERE doc_number=@number AND doc_type=@type AND store=@store ORDER BY ID", true))
                    await lines.ExecuteNonQueryAsync(cancellationToken);
                await using (var command = CreateCommand(@"SELECT * FROM view_supplier_document_print
                    WHERE report_session_id=@session AND doc_number=@number AND doc_type=@type AND store=@store
                    ORDER BY line_id"))
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    data.Load(reader);
                await transaction.RollbackAsync(CancellationToken.None);
            }
            if (data.Rows.Count == 0) return NotFound(new { message = "Document not found in the selected store." });
            cancellationToken.ThrowIfCancellationRequested();
            using var report = new supplier_invoice_report();
            report.BindDocument(data, docType, scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCost) && hideCost == 1);
            using var output = new MemoryStream();
            report.ExportToPdf(output);
            Response.Headers.CacheControl = "no-store";
            return File(output.ToArray(), "application/pdf");
        }
        catch (MySqlException ex) when (ex.Number is 1146 or 1054 or 1356)
        {
            logger.LogError(ex, "Supplier document printing schema is unavailable. Trace {Trace}", HttpContext.TraceIdentifier);
            return StatusCode(503, new { message = "The supplier printing view is missing or invalid. Check view_supplier_document_print." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Supplier document PDF generation failed. Trace {Trace}", HttpContext.TraceIdentifier);
            return StatusCode(500, new { message = "Unable to generate the supplier document PDF. Check the API log." });
        }
    }
    [HttpGet("supplier-document-email-defaults")]
    [CompanyOperation("GET", "purchase-document-read", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode")]
    public async Task<IActionResult> SupplierEmailDefaults([FromQuery] string documentNumber,
        [FromQuery] int docType, [FromQuery] string storeCode, CancellationToken cancellationToken)
    {
        if (!CanAccessSupplierDocument(docType, storeCode)) return Forbid();
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
        await using var command = new MySqlCommand(@"SELECT c.Email, e.default_subject, e.default_body, e.email_enabled
            FROM tblsalesheader d LEFT JOIN tblsuppliers c ON c.Code=d.supplier_num AND c.Store=d.store
            LEFT JOIN tblemailsettings e ON e.id=1
            WHERE d.doc_number=@number AND d.doc_type=@type AND d.store=@store LIMIT 1", connection);
        command.Parameters.AddWithValue("@number", documentNumber);
        command.Parameters.AddWithValue("@type", docType);
        command.Parameters.AddWithValue("@store", storeCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return NotFound();
        string Read(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
        return Ok(new { to = Read(0), subject = Read(1), body = Read(2), enabled = !reader.IsDBNull(3) && reader.GetBoolean(3) });
    }

    [HttpPost("supplier-document-email")]
    [CompanyOperation("POST", "purchase-document-read", "documentNumber", "docType", "storeCode", StoreQuery = "storeCode", MaxBodyBytes = 65536)]
    public async Task<IActionResult> SendSupplierDocumentEmail([FromQuery] string documentNumber,
        [FromQuery] int docType, [FromQuery] string storeCode, [FromBody] DocumentEmailRequest request,
        [FromServices] EmailService emailService, CancellationToken cancellationToken)
    {
        if (!CanAccessSupplierDocument(docType, storeCode)) return Forbid();
        if (string.IsNullOrWhiteSpace(request.To) || !MailboxAddress.TryParse(request.To, out _) ||
            (request.Cc ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Any(a => !MailboxAddress.TryParse(a.Trim(), out _)) ||
            (request.Subject?.Length ?? 0) > 500 || (request.Body?.Length ?? 0) > 10000)
            return BadRequest(new { message = "Check the recipient, CC, subject and email body." });
        var result = await SupplierDocumentPdf(documentNumber, docType, storeCode, cancellationToken);
        if (result is not FileContentResult pdf) return result;
        try
        {
            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            var safeNumber = System.Text.RegularExpressions.Regex.Replace(documentNumber, @"[^a-zA-Z0-9_.-]", "_");
            await emailService.SendAsync(connection, request.To, request.Subject ?? "Document " + documentNumber,
                request.Body ?? "", cancellationToken, pdf.FileContents, safeNumber + ".pdf", request.Cc);
            return Ok(new { success = true, message = "Document accepted by the SMTP server." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Supplier document email failed. Trace {Trace}", HttpContext.TraceIdentifier);
            return StatusCode(502, new { message = "Email could not be confirmed. Check company SMTP settings and API logs before retrying." });
        }
    }

    private bool CanAccessSupplierDocument(int docType, string storeCode)
    {
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        if (scope is null || !scope.Stores.Contains(storeCode, StringComparer.Ordinal)) return false;
        string[] permissions = docType switch
        {
            10 => ["ERPSupplierInvoice"],
            11 => ["ERPReturnDebit"],
            12 => ["ERPPurchaseOrder"],
            13 => ["ERPGRN"],
            _ => []
        };
        return permissions.Any(p => scope.Permissions.TryGetValue(p, out var value) && value == 1);
    }
}
