using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySupplierRemittance
{
    internal const string Prefix = "SupplierRemittanceReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string? SupplierFrom,
        string? SupplierTo, int PeriodFrom, int PeriodTo, string Range,
        bool ExcludeZeroBalances, bool LastYearTransactions);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1 ||
            scope.Permissions.GetValueOrDefault("ERPReportsSuppliers") != 1)
            throw new UnauthorizedAccessException("Supplier report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384) throw new ArgumentException("Invalid report criteria.");
        var f = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(
            token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new ArgumentException("Missing report criteria.");
        var storeFrom = f.StoreFrom?.Trim() ?? "";
        var storeTo = f.StoreTo?.Trim() ?? "";
        var low = f.SupplierFrom?.Trim() ?? "";
        var high = f.SupplierTo?.Trim() ?? "";
        var range = f.Range?.Trim().ToLowerInvariant() ?? "";
        if (storeFrom.Length is < 1 or > 45 || storeTo.Length is < 1 or > 45 ||
            string.CompareOrdinal(storeFrom, storeTo) > 0 || low.Length > 100 || high.Length > 100 ||
            (low.Length > 0 && high.Length > 0 && string.Compare(low, high, StringComparison.OrdinalIgnoreCase) > 0) ||
            f.PeriodFrom is < 1 or > 13 || f.PeriodTo is < 1 or > 13 || f.PeriodFrom > f.PeriodTo ||
            range is not ("both" or "paid" or "unpaid"))
            throw new ArgumentException("Invalid supplier remittance range.");
        if (!CompanyAssignedStores.Allows(scope, storeFrom) || !CompanyAssignedStores.Allows(scope, storeTo))
            throw new UnauthorizedAccessException("Store access denied.");

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("Company session required."),
            request.RequestAborted).GetAwaiter().GetResult();
        var periods = PeriodController.ReadConfiguredPeriodsAsync(db, f.LastYearTransactions,
            request.RequestAborted).GetAwaiter().GetResult();
        var first = periods.SingleOrDefault(x => x.PeriodNumber == f.PeriodFrom)
            ?? throw new ArgumentException("Starting period is not configured.");
        var last = periods.SingleOrDefault(x => x.PeriodNumber == f.PeriodTo)
            ?? throw new ArgumentException("Ending period is not configured.");
        var from = DateTime.ParseExact(first.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateTime.ParseExact(last.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (from > to || to.Date == DateTime.MaxValue.Date) throw new ArgumentException("Invalid configured period dates.");

        // tblmatch is the existing open-item statement source. Its amount_paid field
        // is a cumulative settlement, not a dated payment-allocation history.
        // We report invoice rows only, never re-add linked payments to their paid amount.
        const string totals = "COALESCE(m.total,0)-COALESCE(m.amount_paid,0)";
        var sql = @"
            SELECT m.ID, COALESCE(m.supplier,'') AS SupplierCode,
                   COALESCE(s.Description,m.supplier,'') AS SupplierName,
                   COALESCE(s.Address1,'') AS Address1, COALESCE(s.Address2,'') AS Address2,
                   COALESCE(s.Address3,'') AS Address3,
                   COALESCE(m.store,'') AS Store,
                   COALESCE(NULLIF(b.alias,''),b.description,m.store,'') AS StoreName,
                   COALESCE(b.CurrencySymbol,'') AS Currency,
                   m.sale_date AS InvoiceDate, COALESCE(m.doc_number,'') AS DocumentNumber,
                   COALESCE((SELECT h.reference_1 FROM tblsalesheader h
                       WHERE h.store=m.store AND h.supplier_num=m.supplier
                         AND h.doc_number=m.doc_number AND h.doc_type='10'
                       ORDER BY h.ID LIMIT 1),'') AS SupplierReference,
                   COALESCE(m.link_doc,'') AS LinkedDocument,
                   COALESCE(m.total,0) AS InvoiceAmount,
                   COALESCE(m.amount_paid,0) AS AllocatedAmount,
                   " + totals + @" AS Outstanding,
                   CASE WHEN (" + totals + @") = 0 THEN 'Paid'
                        WHEN (" + totals + @") < 0 THEN 'Credit balance'
                        WHEN COALESCE(m.amount_paid,0)>0 THEN 'Part paid'
                        ELSE 'Unpaid' END AS SettlementStatus
            FROM tblmatch m
            LEFT JOIN tblsuppliers s ON s.ID=(SELECT MIN(s2.ID) FROM tblsuppliers s2
                WHERE s2.Code=m.supplier AND s2.Store=m.store)
            LEFT JOIN tblmultistore b ON b.id=(SELECT MIN(b2.id) FROM tblmultistore b2 WHERE b2.code=m.store)
            WHERE m.doc_type='10' AND m.total IS NOT NULL AND COALESCE(m.supplier,'')<>''
              AND m.sale_date>=@Start AND m.sale_date<@End
              AND m.store BETWEEN @StoreFrom AND @StoreTo
              AND (@Low='' OR m.supplier>=@Low) AND (@High='' OR m.supplier<=@High)"
            + CompanyAssignedStores.Filter(scope, "m.store")
            + (range == "paid" ? " AND (" + totals + ")=0"
                : range == "unpaid" ? " AND (" + totals + ")>0" : "")
            + (f.ExcludeZeroBalances && range != "paid" ? " AND (" + totals + ")<>0" : "")
            + " ORDER BY m.store,m.supplier,m.sale_date,m.doc_number,m.ID";

        var data = new DataTable("SupplierRemittance");
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.Parameters.AddWithValue("@Start", from.Date);
            cmd.Parameters.AddWithValue("@End", to.Date.AddDays(1));
            cmd.Parameters.AddWithValue("@StoreFrom", storeFrom);
            cmd.Parameters.AddWithValue("@StoreTo", storeTo);
            cmd.Parameters.AddWithValue("@Low", low);
            cmd.Parameters.AddWithValue("@High", high);
            CompanyAssignedStores.Bind(cmd, scope);
            using var reader = cmd.ExecuteReader();
            for (int i = 0; i < reader.FieldCount; i++) data.Columns.Add(reader.GetName(i), reader.GetFieldType(i));
            while (reader.Read())
            {
                request.RequestAborted.ThrowIfCancellationRequested();
                var row = new object[reader.FieldCount]; reader.GetValues(row);
                data.Rows.Add(row);
            }
        }
        ImageSource? logo = null;
        try
        {
            using var cmd = new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1", db);
            if (cmd.ExecuteScalar() is byte[] { Length: > 0 } bytes)
            {
                using var ms = new MemoryStream(bytes);
                using var image = System.Drawing.Image.FromStream(ms);
                logo = new ImageSource(new System.Drawing.Bitmap(image), true);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or MySqlException or System.Runtime.InteropServices.ExternalException)
        {
            request.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(nameof(LegacySupplierRemittance)).LogWarning(ex, "Optional remittance logo unavailable.");
        }
        return new rpt_supplier_remittance(data, scope.Company.Name, scope.Username,
            from, to, range, f.ExcludeZeroBalances && range != "paid", logo);
    }
}
