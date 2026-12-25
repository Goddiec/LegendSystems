using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts;
using DevExpress.XtraReports.UI;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Reports;

internal static class SupplierInvoiceDocuments
{
    internal const string Prefix = "SupplierInvoiceDocumentsReport~";

    private sealed record Criteria(string? StoreFrom, string? StoreTo, string? SupplierFrom, string? SupplierTo,
        string? InvoiceFrom, string? InvoiceTo, string? DateFrom, string? DateTo);

    internal static XtraReport Open(string id, HttpContext context, CompanyScope scope)
    {
        if (!CanOpen(scope))
            throw new UnauthorizedAccessException("Supplier invoice report access denied.");

        var encoded = id[Prefix.Length..];
        if (encoded.Length is < 4 or > 4096)
            throw new InvalidOperationException("Invalid supplier invoice filters.");
        Criteria filters;
        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/').PadRight((encoded.Length + 3) / 4 * 4, '=');
            filters = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(base64), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException("Supplier invoice filters are missing.");
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new InvalidOperationException("Invalid supplier invoice filters.", ex);
        }

        var dateFrom = ParseDate(filters.DateFrom);
        var dateTo = ParseDate(filters.DateTo);
        if (!CompanyAssignedStores.Allows(scope, filters.StoreFrom) || !CompanyAssignedStores.Allows(scope, filters.StoreTo))
            throw new UnauthorizedAccessException("Select assigned stores for the supplier invoice report.");
        if (dateFrom > dateTo || dateTo == DateOnly.MaxValue ||
            string.Compare(filters.StoreFrom, filters.StoreTo, StringComparison.OrdinalIgnoreCase) > 0 ||
            InvalidRange(filters.SupplierFrom, filters.SupplierTo) || InvalidRange(filters.InvoiceFrom, filters.InvoiceTo))
            throw new InvalidOperationException("Invalid supplier invoice range.");

        using var connection = CompanyOperationalConnection.OpenAsync(context,
            () => throw new InvalidOperationException("A central company session is required."),
            context.RequestAborted).GetAwaiter().GetResult();
        // Apply the legacy supplier invoice selection directly to the source rows.
        // The same fields and calculations back view_supplier_document_print.
        using var command = new MySqlCommand("""
            SELECT s.store, s.doc_number, s.sale_date, s.reference_1, s.delivery_date,
                   s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5,
                   'Supplier Invoice Date' AS doc_date, 'Supplier Invoice by' AS doc_by,
                   s.supplier_num AS supplier_code, CONCAT(s.supplier_num, ' - ', c.Description) AS supplier_num,
                   c.Description AS sup_name, c.Address1 AS sup_ad_1, c.Address2 AS sup_ad_2,
                   c.Address3 AS sup_ad_3, c.Address4 AS sup_ad_4, c.Address5 AS sup_ad_5, c.Address6 AS sup_ad_6,
                   c.TaxCode, c.Cellphone, c.Email, c.Telephone, u.description AS user_description,
                   x.description AS CompanyName, x.address_1 AS Address1, x.address_2 AS Address2, x.address_3 AS Address3,
                   x.Info1, x.Info2, x.Info3, x.Info4, x.Info5, p.com_logo, COALESCE(cy.Symbol, '') AS CurrencySymbol,
                   s.total_incl, s.total_tax, s.total_incl - s.total_tax AS total_exlusive, s.discount,
                   l.item_code, l.description, l.quantity, l.unit, l.excl_price, l.tax_per, l.total_incl_disc,
                   l.incl_line_total - l.tax AS excl_line_total,
                   COALESCE(l.net_mass, 0) * COALESCE(l.quantity, 0) AS net_mass,
                   (SELECT SUM(COALESCE(w.net_mass, 0) * COALESCE(w.quantity, 0))
                    FROM tblsaleslines w WHERE w.store = s.store AND w.doc_number = s.doc_number
                      AND w.doc_type = '10') AS weight_total
            FROM tblsalesheader s
            INNER JOIN tblsaleslines l ON l.doc_number = s.doc_number AND l.store = s.store AND l.doc_type = '10'
            INNER JOIN tblsuppliers c ON c.Code = s.supplier_num AND c.Store = s.store
            LEFT JOIN tblusers u ON u.username = s.user_id
            INNER JOIN tblmultistore x ON x.code = s.store
            LEFT JOIN tblmulticurrency cy ON cy.Code = s.currency_code
            CROSS JOIN tblparameters p
            WHERE s.doc_type = 10 AND s.store BETWEEN @StoreFrom AND @StoreTo
              AND (@SupplierFrom IS NULL OR s.supplier_num >= @SupplierFrom)
              AND (@SupplierTo IS NULL OR s.supplier_num <= @SupplierTo)
              AND (@InvoiceFrom IS NULL OR s.doc_number >= @InvoiceFrom)
              AND (@InvoiceTo IS NULL OR s.doc_number <= @InvoiceTo)
              AND (@DateFrom IS NULL OR s.sale_date >= @DateFrom)
              AND (@DateTo IS NULL OR s.sale_date < DATE_ADD(@DateTo, INTERVAL 1 DAY))
            """ + CompanyAssignedStores.Filter(scope, "s.store") + " ORDER BY s.store, s.doc_number, l.ID", connection);
        AddText("StoreFrom", filters.StoreFrom);
        AddText("StoreTo", filters.StoreTo);
        AddText("SupplierFrom", filters.SupplierFrom);
        AddText("SupplierTo", filters.SupplierTo);
        AddText("InvoiceFrom", filters.InvoiceFrom);
        AddText("InvoiceTo", filters.InvoiceTo);
        command.Parameters.AddWithValue("@DateFrom", (object?)dateFrom?.ToDateTime(TimeOnly.MinValue) ?? DBNull.Value);
        command.Parameters.AddWithValue("@DateTo", (object?)dateTo?.ToDateTime(TimeOnly.MinValue) ?? DBNull.Value);
        CompanyAssignedStores.Bind(command, scope);
        var data = new DataTable("SupplierInvoices");
        using (var reader = command.ExecuteReaderAsync(context.RequestAborted).GetAwaiter().GetResult())
            data.Load(reader);
        if (data.Rows.Count == 0)
        {
            context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(nameof(SupplierInvoiceDocuments))
                .LogInformation("Supplier invoice report returned no rows for company {CompanyId}. Trace {TraceId}.",
                    scope.Company.Id, context.TraceIdentifier);
        }
        var report = new supplier_invoice_report();
        report.BindDocument(data, 10, Allowed("ERPHideCostPrice"));
        return report;

        bool Allowed(string permission) => scope.Permissions.TryGetValue(permission, out var allowed) && allowed == 1;
        void AddText(string parameter, string? value) =>
            command.Parameters.AddWithValue("@" + parameter, string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim());
    }

    private static bool InvalidRange(string? from, string? to) =>
        from?.Length > 100 || to?.Length > 100 ||
        (!string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to) &&
            string.Compare(from.Trim(), to.Trim(), StringComparison.OrdinalIgnoreCase) > 0);

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date;
        throw new InvalidOperationException("Enter supplier invoice dates in YYYY-MM-DD format.");
    }

    internal static bool CanOpen(CompanyScope scope) =>
        scope.Permissions.TryGetValue("ERPReports", out var reports) && reports == 1 &&
        scope.Permissions.TryGetValue("ERPReportsSuppliers", out var suppliers) && suppliers == 1 &&
        scope.Permissions.TryGetValue("ERPSupplierInvoice", out var invoices) && invoices == 1;
}
