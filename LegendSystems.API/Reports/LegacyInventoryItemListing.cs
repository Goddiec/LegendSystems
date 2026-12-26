using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyInventoryItemListing
{
    internal const string Prefix = "InventoryItemListingReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string ItemFrom, string ItemTo, int PriceLevel);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Inventory valuation report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid inventory item listing report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing inventory item listing report criteria.");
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
        if (criteria.PriceLevel is < 1 or > 8) throw new ArgumentException("Invalid price level.");
        if (!scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCosts) || hideCosts != 0)
            throw new UnauthorizedAccessException("Cost and GP report access denied.");
        // Stable view definition: no user-specific price selection in shared DDL.
        var prices = string.Join(",", Enumerable.Range(1,8).Select(n => $"m.selling_excl_{n},m.selling_incl_{n}"));
        var qty = "(COALESCE(m.opening_qty,0)+COALESCE(m.qty_buy_last,0)+COALESCE(m.qty_adjust_last,0)-COALESCE(m.qty_sell_last,0)" + string.Concat(Enumerable.Range(1,13).Select(n => $"+COALESCE(m.qty_buy_this_{n:00},0)+COALESCE(m.qty_adjust_this_{n:00},0)-COALESCE(m.qty_sell_this_{n:00},0)")) + ")";
        var definition = $@"SELECT i.item_code,i.description_1,i.description_2,i.category_main,c.description AS cat_name,i.barcode,i.unit_size,
            CASE WHEN i.blocked=0 THEN 'False' ELSE 'True' END AS blocked,
            CASE WHEN i.physical_item=0 THEN 0 ELSE {qty} END AS ActualQty,
            {prices},m.cost_this_13,m.selling_excl_1-m.cost_this_13 AS GP1,
            (m.selling_excl_1-m.cost_this_13)/NULLIF(m.selling_excl_1,0)*100 AS GPP1,
            m.store_code,st.description AS storename FROM tblmultistoretrn m
            JOIN tblinventory i ON m.item_code=i.item_code JOIN tblinventorycategory c ON i.category_main=c.code
            JOIN tblmultistore st ON m.store_code=st.code";
        using (var create = new MySqlCommand("CREATE OR REPLACE SQL SECURITY INVOKER VIEW view_item_listing AS " + definition, db))
        { create.CommandTimeout = 300; create.ExecuteNonQuery(); }
        var data = new DataTable("InventoryItemListing");
        var price = $"p.selling_excl_{criteria.PriceLevel}";
        var incl = $"p.selling_incl_{criteria.PriceLevel}";
        // Query the same definition directly to avoid a race with legacy desktop view replacement.
        var sql = $"SELECT p.item_code,p.description_1,p.category_main,p.cat_name,p.store_code,p.storename,{price} AS selling_excl_1,{incl} AS selling_incl_1,p.cost_this_13,({price}-p.cost_this_13) AS GP1,({price}-p.cost_this_13)/NULLIF({price},0)*100 AS GPP1 FROM ({definition}) p WHERE p.store_code BETWEEN @StoreFrom AND @StoreTo AND p.item_code BETWEEN @ItemFrom AND @ItemTo" + CompanyAssignedStores.Filter(scope,"p.store_code") + " ORDER BY p.store_code,p.category_main,p.item_code";
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.CommandTimeout = 300;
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
                .CreateLogger(nameof(LegacyInventoryItemListing)).LogWarning(ex, "Optional inventory item listing report logo unavailable.");
        }

        var detailed = new rpt_item_list_reporting();
        detailed.Bind(data, scope.Company.Name, scope.Username, branches, logo, criteria.PriceLevel);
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
