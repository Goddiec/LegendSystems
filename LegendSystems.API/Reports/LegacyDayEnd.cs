using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyDayEnd
{
    internal const string Prefix = "DayEndReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string DateFrom, string DateTo, bool BreakdownPerTill);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Returned items report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid day end report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing day end report criteria.");
        var fromStore = criteria.StoreFrom?.Trim() ?? "";
        var toStore = criteria.StoreTo?.Trim() ?? "";
        if (fromStore.Length is < 1 or > 45 || toStore.Length is < 1 or > 45 ||
            string.CompareOrdinal(fromStore, toStore) > 0)
            throw new ArgumentException("Invalid store range.");
        if (!CompanyAssignedStores.Allows(scope, fromStore) || !CompanyAssignedStores.Allows(scope, toStore))
            throw new UnauthorizedAccessException("Store access denied.");
        if (!DateOnly.TryParseExact(criteria.DateFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var fromDate) ||
            !DateOnly.TryParseExact(criteria.DateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var toDate) ||
            fromDate > toDate || toDate == DateOnly.MaxValue || fromDate.Year < 1000)
            throw new ArgumentException("Invalid day end report dates.");

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        var data = new DataTable("DayEnd");
        var till = criteria.BreakdownPerTill;
        var source = till ? "view_day_end_till" : "view_day_end";
        var keys = till ? "p.store,p.till_num," : "";
        var group = till ? " GROUP BY p.store,p.till_num ORDER BY p.store,p.till_num" : " HAVING COUNT(*) > 0";
        var headerScope = CompanyAssignedStores.Filter(scope, "h.store");
        var correlation = till ? " AND h.store=p.store AND h.till_num=p.till_num" : "";
        string Adjustment(int type, string sign) => "COALESCE((SELECT " + sign + "SUM(h.total_incl) FROM tblsalesheader h WHERE h.doc_type=" + type +
            " AND h.sale_date >= @DateFrom AND h.sale_date < @DateToExclusive AND h.store BETWEEN @StoreFrom AND @StoreTo" + headerScope + correlation + "),0)";
        var sql = "SELECT " + keys + "COUNT(*) AS num," + @"
                   COALESCE(SUM(p.total_incl),0) AS total_incl,
                   COALESCE(SUM(p.cash),0) AS cash,
                   COALESCE(SUM(p.credit_card),0) AS credit_card,
                   COALESCE(SUM(p.cheque),0) AS cheque,
                   COALESCE(SUM(p.debit_card),0) AS debit_card,
                   COALESCE(SUM(p.voucher),0) AS voucher,
                   COALESCE(SUM(p.account),0) AS account,
                   COALESCE(SUM(p.snap_scan),0) AS snap_scan,
                   COALESCE(SUM(p.zapper),0) AS zapper,
                   COALESCE(SUM(p.extra),0) AS extra,
                   COALESCE(SUM(p.offline_card),0) AS offline_card,
                   COALESCE(SUM(p.fnb_qr),0) AS fnb_qr,
                   COALESCE(SUM(p.eft),0) AS eft" + "," + Adjustment(2,"-") + " AS credit_notes," + Adjustment(5,"-") + " AS payouts," + Adjustment(6,"") + " AS receipts FROM " + source + @" p
            WHERE p.sale_date >= @DateFrom AND p.sale_date < @DateToExclusive
              AND p.store BETWEEN @StoreFrom AND @StoreTo" + CompanyAssignedStores.Filter(scope,"p.store") + group;
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.Parameters.AddWithValue("@DateFrom", fromDate.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@DateToExclusive", toDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@StoreFrom", fromStore);
            cmd.Parameters.AddWithValue("@StoreTo", toStore);
            CompanyAssignedStores.Bind(cmd, scope);
            using var reader = cmd.ExecuteReader();
            for (var i = 0; i < reader.FieldCount; i++)
                data.Columns.Add(reader.GetName(i), reader.GetFieldType(i));
            while (reader.Read())
            {
                request.RequestAborted.ThrowIfCancellationRequested();
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                data.Rows.Add(values);
            }
        }
        var branches = "Branch: " + Branch(db, fromStore);
        if (fromStore != toStore) branches += " To " + Branch(db, toStore);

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
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException)
        {
            request.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(nameof(LegacyDayEnd)).LogWarning(ex, "Optional day end report logo unavailable.");
        }

        var from = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (till) { var report = new DayEndReportTill(); report.Bind(data, from, to, scope.Company.Name, scope.Username, branches, logo); return report; }
        else { var report = new DayEndReport(); report.Bind(data, from, to, scope.Company.Name, scope.Username, branches, logo); return report; }
    }

    private static string Branch(MySqlConnection db, string code)
    {
        using var cmd = new MySqlCommand("SELECT COALESCE(NULLIF(TRIM(alias), ''), description) FROM tblmultistore WHERE code=@Code ORDER BY id LIMIT 1", db);
        cmd.Parameters.AddWithValue("@Code", code);
        var name = Convert.ToString(cmd.ExecuteScalar());
        return string.IsNullOrWhiteSpace(name) ? code : code + " - " + name;
    }
}
