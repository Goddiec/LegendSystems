using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySalesByCategoryGp
{
    internal const string Prefix = "SalesByCategoryGpReport~";
    internal sealed record Criteria(DateOnly DateFrom, DateOnly DateTo, string StoreFrom, string StoreTo, string CategoryFrom, string CategoryTo);

    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1)
            throw new UnauthorizedAccessException("Report access denied.");
        var logger = request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySalesByCategoryGp));
        try
        {
            var token = id[Prefix.Length..];
            if (token.Length is < 4 or > 16384) throw new InvalidOperationException("Invalid report filters.");
            var f = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing report filters.");
            if (f.DateFrom == default || f.DateTo < f.DateFrom || f.DateTo == DateOnly.MaxValue || !Valid(f.StoreFrom) || !Valid(f.StoreTo) || !Valid(f.CategoryFrom) || !Valid(f.CategoryTo) || string.CompareOrdinal(f.StoreFrom, f.StoreTo) > 0)
                throw new InvalidOperationException("Select valid report filters.");
            if (!CompanyAssignedStores.Allows(scope, f.StoreFrom) || !CompanyAssignedStores.Allows(scope, f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
            var hide = scope.Permissions.GetValueOrDefault("ERPHideCostPrice") == 1;
            var bt = scope.Permissions.GetValueOrDefault("ERPBTMode") == 1;
            using var db = CompanyOperationalConnection.OpenAsync(request, () => throw new InvalidOperationException("Company session required."), request.RequestAborted).GetAwaiter().GetResult();
            using var cmd = new MySqlCommand("""
                SELECT item_code, MIN(CurrencySymbol) AS CurrencySymbol, category, store,
                       MIN(StoreDesc) AS StoreDesc, MIN(Description) AS Description,
                       SUM(COALESCE(Quantity,0)) AS Quantity,
                       SUM(COALESCE(ExclusiveTotal,0)) AS ExclusiveTotal,
                       SUM(COALESCE(InclLineTotal,0)) AS InclLineTotal,
                       CASE WHEN @Hide THEN NULL ELSE SUM(COALESCE(total_cost,0)) END AS TotalCost,
                       CASE WHEN @Hide THEN NULL ELSE SUM(COALESCE(gp_amnt,0)) END AS gp_amnt,
                       CASE WHEN @Hide THEN NULL ELSE COALESCE(SUM(COALESCE(gp_amnt,0))/NULLIF(SUM(COALESCE(ExclusiveTotal,0)),0)*100,0) END AS gp_per
                FROM view_sales_summary_by_item
                WHERE sale_date >= @From AND sale_date < @Until
                  AND store BETWEEN @StoreFrom AND @StoreTo
                  AND category BETWEEN @CategoryFrom AND @CategoryTo
                  AND (doc_type IN (1,2) OR (@BT = 1 AND doc_type = 7))
                """ + CompanyAssignedStores.Filter(scope, "store") + " GROUP BY store, item_code, category ORDER BY store, category, item_code", db);
            cmd.Parameters.AddWithValue("@From", f.DateFrom.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@Until", f.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@StoreFrom", f.StoreFrom);
            cmd.Parameters.AddWithValue("@StoreTo", f.StoreTo);
            cmd.Parameters.AddWithValue("@CategoryFrom", f.CategoryFrom);
            cmd.Parameters.AddWithValue("@CategoryTo", f.CategoryTo);
            cmd.Parameters.AddWithValue("@Hide", hide);
            cmd.Parameters.AddWithValue("@BT", bt);
            CompanyAssignedStores.Bind(cmd, scope);
            var data = new DataTable("SalesByCategoryGp");
            using (var reader = cmd.ExecuteReader()) data.Load(reader);
            ImageSource? logo = null;
            try
            {
                using var logoCmd = new MySqlCommand("SELECT com_logo FROM tblparameters ORDER BY ID LIMIT 1", db);
                if (logoCmd.ExecuteScalar() is byte[] { Length: > 0 } bytes)
                {
                    using var stream = new MemoryStream(bytes);
                    using var image = System.Drawing.Image.FromStream(stream);
                    logo = new ImageSource(new System.Drawing.Bitmap(image), true);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException)
            { logger.LogWarning(ex, "Optional report logo unavailable."); }
            logger.LogInformation("Sales by Category GP: {Rows} rows, BT={BT}, HideCost={Hide}, company={Company}, trace={Trace}", data.Rows.Count, bt, hide, scope.Company.Id, request.TraceIdentifier);
            var report = new rpt_sales_by_items_cat_gp_report();
            report.Bind(data, $"SALES BY CATEGORY, STORE/GP REPORT FROM {f.DateFrom:yyyy-MM-dd} TO {f.DateTo:yyyy-MM-dd}", scope.Company.Name, scope.Username, hide, logo);
            return report;
        }
        catch (Exception ex) { logger.LogError(ex, "Sales by Category GP failed. Trace {Trace}", request.TraceIdentifier); throw; }
    }
    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 255;
}
