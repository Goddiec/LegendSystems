using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyInventoryActivitySummary
{
    internal const string Prefix = "InventoryActivitySummaryReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string ItemFrom, string ItemTo);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Inventory activity summary report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid inventory activity summary report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing inventory activity summary report criteria.");
        var fromStore = criteria.StoreFrom?.Trim() ?? "";
        var toStore = criteria.StoreTo?.Trim() ?? "";
        if (fromStore.Length is < 1 or > 45 || toStore.Length is < 1 or > 45 ||
            string.CompareOrdinal(fromStore, toStore) > 0)
            throw new ArgumentException("Invalid store range.");
        if (!CompanyAssignedStores.Allows(scope, fromStore) || !CompanyAssignedStores.Allows(scope, toStore))
            throw new UnauthorizedAccessException("Store access denied.");
        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        var itemFrom = criteria.ItemFrom?.Trim() ?? "";
        var itemTo = criteria.ItemTo?.Trim() ?? "ZZZZZZZZZZ";
        if (itemFrom.Length > 45 || itemTo.Length > 45 || string.Compare(itemFrom, itemTo, StringComparison.OrdinalIgnoreCase) > 0)
            throw new ArgumentException("Invalid item range.");
        var data = new DataTable("InventoryActivitySummary");
        var sql = @"SELECT p.*
            FROM view_inventory_summary p WHERE p.store_code BETWEEN @StoreFrom AND @StoreTo AND p.item_code BETWEEN @ItemFrom AND @ItemTo" + CompanyAssignedStores.Filter(scope,"p.store_code") + " ORDER BY p.store_code,p.item_code";
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.Parameters.AddWithValue("@StoreFrom", fromStore);
            cmd.Parameters.AddWithValue("@StoreTo", toStore);
            cmd.Parameters.AddWithValue("@ItemFrom", itemFrom);
            cmd.Parameters.AddWithValue("@ItemTo", itemTo);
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
                .CreateLogger(nameof(LegacyInventoryActivitySummary)).LogWarning(ex, "Optional inventory activity summary report logo unavailable.");
        }

        var detailed = new rpt_item_summary_reporting();
        detailed.Bind(data, scope.Company.Name, scope.Username, branches, logo);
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
