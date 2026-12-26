using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyDailyTurnover
{
    internal const string Prefix = "DailyTurnoverReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string DateFrom, string DateTo, bool NormalWithoutDetails);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Daily turnover report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid daily turnover report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing daily turnover report criteria.");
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
            throw new ArgumentException("Invalid daily turnover report dates.");

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        var data = new DataTable("DailyTurnover");
        var view = criteria.NormalWithoutDetails ? "view_new_daily_turn_over" : "view_daily_turn_over_listing";
        var sql = $@"SELECT p.* FROM {view} p
            WHERE p.sale_date >= @DateFrom AND p.sale_date < @DateToExclusive
              AND p.store BETWEEN @StoreFrom AND @StoreTo" + CompanyAssignedStores.Filter(scope,"p.store") + (criteria.NormalWithoutDetails ? " ORDER BY p.store,p.sale_date,p.doc_number" : " ORDER BY p.store,p.sale_date");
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
        var from = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (criteria.NormalWithoutDetails)
        {
            var report = new rpt_daily_turn_over_listing_new();
            report.Bind(data, from, to, scope.Company.Name, fromDate.ToString("MMMM", CultureInfo.InvariantCulture).ToUpperInvariant());
            return report;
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
                .CreateLogger(nameof(LegacyDailyTurnover)).LogWarning(ex, "Optional daily turnover report logo unavailable.");
        }

        var detailed = new rpt_daily_turn_over_listing();
        var hideCosts = scope.Permissions.GetValueOrDefault("ERPHideCostPrice") != 0;
        detailed.Bind(data, from, to, scope.Company.Name, scope.Username, branches, logo, hideCosts);
        return detailed;
    }

    private static string Branch(MySqlConnection db, string code)
    {
        using var cmd = new MySqlCommand("SELECT COALESCE(NULLIF(TRIM(alias), ''), description) FROM tblmultistore WHERE code=@Code ORDER BY id LIMIT 1", db);
        cmd.Parameters.AddWithValue("@Code", code);
        var name = Convert.ToString(cmd.ExecuteScalar());
        return string.IsNullOrWhiteSpace(name) ? code : code + " - " + name;
    }
}
