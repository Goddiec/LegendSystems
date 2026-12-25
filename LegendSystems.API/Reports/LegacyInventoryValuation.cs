using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyInventoryValuation
{
    internal const string Prefix = "InventoryValuationReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string ItemFrom, string ItemTo, string SortOrder, bool ShowZeroOnHand, bool UseLastCost, string Period);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Inventory valuation report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid inventory valuation report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing inventory valuation report criteria.");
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
        if (!int.TryParse(criteria.Period, out var period) || period is < 1 or > 13)
            throw new ArgumentException("Select a financial period from 1 to 13.");
        var order = criteria.SortOrder switch
        {
            "itemCode" => "p.item_code",
            "description" => "p.description_1,p.item_code",
            "category" => "p.category_main,p.item_code",
            _ => throw new ArgumentException("Invalid sort order.")
        };
        // Use a period-independent view to prevent concurrent users changing each other's valuation.
        // Recreate on every report opening, including repeated requests.
        string BuildPeriodSelect(int n)
        {
            var qty = "(m.opening_qty+m.qty_buy_last+m.qty_adjust_last-m.qty_sell_last" +
                string.Concat(Enumerable.Range(1, n).Select(i => $"+m.qty_adjust_this_{i:00}+m.qty_buy_this_{i:00}-m.qty_sell_this_{i:00}")) + ")";
            return $@"SELECT {n} AS valuation_period, st.CurrencySymbol,m.item_code,i.description_1,
                m.store_code,st.description AS storename,m.group_num,i.unit_size,{qty} AS qty,
                m.cost_this_{n:00} AS cost,m.cost_this_13 AS last_cost,
                {qty}*m.cost_this_{n:00} AS total_cost,i.category_main,c.description AS category_name
                FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code
                JOIN tblmultistore st ON m.store_code=st.code
                JOIN tblinventorycategory c ON i.category_main=c.code";
        }
        var definitions = Enumerable.Range(1, 13).Select(BuildPeriodSelect);
        using (var create = new MySqlCommand("CREATE OR REPLACE SQL SECURITY INVOKER VIEW view_inventory_valuation AS " + string.Join(" UNION ALL ", definitions), db))
        {
            create.CommandTimeout = 300;
            create.ExecuteNonQuery();
        }
        var data = new DataTable("InventoryValuation");
        var cost = criteria.UseLastCost ? "p.last_cost" : "p.cost";
        var sql = $"SELECT p.CurrencySymbol,p.item_code,p.description_1,p.store_code,p.storename,p.group_num,p.unit_size,p.qty,{cost} AS cost,p.qty*{cost} AS total_cost,p.category_main,p.category_name FROM ({BuildPeriodSelect(period)}) p WHERE p.valuation_period=@Period" + (criteria.ShowZeroOnHand ? "" : " AND p.qty <> 0") + " AND p.store_code BETWEEN @StoreFrom AND @StoreTo AND p.item_code BETWEEN @ItemFrom AND @ItemTo" + CompanyAssignedStores.Filter(scope, "p.store_code") + " ORDER BY p.store_code,p.category_main," + order;
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.CommandTimeout = 300;
            cmd.Parameters.AddWithValue("@Period", period);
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
                .CreateLogger(nameof(LegacyInventoryValuation)).LogWarning(ex, "Optional inventory valuation report logo unavailable.");
        }

        var detailed = new rpt_inventory_valuation_reporting();
        detailed.Bind(data, scope.Company.Name, scope.Username, branches, logo, period, criteria.UseLastCost);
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
