using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Inventory;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyInventoryIbt
{
    internal const string Prefix = "InventoryIbtReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string DateFrom, string DateTo);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null ||
            !scope.Permissions.TryGetValue("ERPReports", out var reports) || reports != 1 ||
            !scope.Permissions.TryGetValue("ERPReportsInventory", out var inventory) || inventory != 1)
            throw new UnauthorizedAccessException("Inventory report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid IBT report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing IBT report criteria.");

        var fromStore = criteria.StoreFrom?.Trim() ?? "";
        var toStore = criteria.StoreTo?.Trim() ?? "";
        if (fromStore.Length is < 1 or > 45 || toStore.Length is < 1 or > 45)
            throw new ArgumentException("Select a source and destination branch.");
        // Directional transfer, not a BETWEEN range. Both branches must be assigned.
        if (!CompanyAssignedStores.Allows(scope, fromStore) ||
            !CompanyAssignedStores.Allows(scope, toStore))
            throw new UnauthorizedAccessException("Source or destination branch access denied.");

        if (!DateOnly.TryParseExact(criteria.DateFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var fromDate) ||
            !DateOnly.TryParseExact(criteria.DateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var toDate) ||
            fromDate.Year < 1000 || fromDate > toDate || toDate == DateOnly.MaxValue)
            throw new ArgumentException("Invalid IBT report date range.");

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        // These column names are verified against the uploaded report designer.
        // No cost or unrelated customer information is selected.
        var sql = """
            SELECT v.ItemCode, v.description_1 AS Description, v.unit_size AS UnitSize,
                   v.Qty, v.`Date` AS `Date`, v.net_mass AS NetMass
            FROM view_ibt_reports v
            WHERE v.StoreFrom = @StoreFrom AND v.StoreTo = @StoreTo
              AND v.`Date` >= @DateFrom AND v.`Date` < @DateToExclusive
            """ + CompanyAssignedStores.Filter(scope, "v.StoreFrom")
                + CompanyAssignedStores.Filter(scope, "v.StoreTo")
                + " ORDER BY v.`Date`, v.doc_num, v.ItemCode";
        var data = new DataTable("InventoryIbt");
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.Parameters.AddWithValue("@StoreFrom", fromStore);
            cmd.Parameters.AddWithValue("@StoreTo", toStore);
            cmd.Parameters.AddWithValue("@DateFrom", fromDate.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@DateToExclusive", toDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            CompanyAssignedStores.Bind(cmd, scope);
            using var reader = cmd.ExecuteReaderAsync(request.RequestAborted).GetAwaiter().GetResult();
            data.Load(reader);
        }

        ImageSource? logo = null;
        try
        {
            logo = LegacyLedgerListing.ReadLogo(db, false);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException)
        {
            request.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(nameof(LegacyInventoryIbt)).LogWarning(ex, "Optional IBT report logo unavailable.");
        }

        var report = new ibt_reporting();
        report.Bind(data,
            fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Branch(db, fromStore), Branch(db, toStore), logo);
        return report;
    }

    private static string Branch(MySqlConnection db, string code)
    {
        using var cmd = new MySqlCommand(
            "SELECT COALESCE(NULLIF(TRIM(alias), ''), description) FROM tblmultistore WHERE code=@Code ORDER BY id LIMIT 1", db);
        cmd.Parameters.AddWithValue("@Code", code);
        var name = Convert.ToString(cmd.ExecuteScalar());
        return string.IsNullOrWhiteSpace(name) ? code : code + " - " + name;
    }
}
