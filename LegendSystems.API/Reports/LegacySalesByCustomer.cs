using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySalesByCustomer
{
    internal const string Prefix = "SalesByCustomerReport~";
    internal sealed record Criteria(DateOnly DateFrom, DateOnly DateTo, string StoreFrom, string StoreTo, string SequenceType, string CustomerFrom, string CustomerTo, string CategoryFrom, string CategoryTo, string[]? CustomerCategories);

    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1)
            throw new UnauthorizedAccessException("Report access denied.");
        var logger = request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySalesByCustomer));
        try
        {
            var token = id[Prefix.Length..];
            if (token.Length is < 4 or > 16384) throw new InvalidOperationException("Invalid report filters.");
            var f = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing report filters.");
            if (f.DateFrom == default || f.DateTo < f.DateFrom || f.DateTo == DateOnly.MaxValue || !Valid(f.StoreFrom) || !Valid(f.StoreTo) || !ValidCashier(f.CustomerFrom) || !ValidCashier(f.CustomerTo) || !ValidCashier(f.CategoryFrom) || !ValidCashier(f.CategoryTo) || (f.SequenceType != "Customer" && f.SequenceType != "Category") || f.CustomerCategories == null || f.CustomerCategories.Length > 500 || f.CustomerCategories.Any(x => !Valid(x)) || string.CompareOrdinal(f.StoreFrom, f.StoreTo) > 0)
                throw new InvalidOperationException("Select valid report filters.");
            if (!CompanyAssignedStores.Allows(scope, f.StoreFrom) || !CompanyAssignedStores.Allows(scope, f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
            var bt = scope.Permissions.GetValueOrDefault("ERPBTMode") == 1;
            using var db = CompanyOperationalConnection.OpenAsync(request, () => throw new InvalidOperationException("Company session required."), request.RequestAborted).GetAwaiter().GetResult();
            var byCategory = f.SequenceType == "Category";
            var hideCost = scope.Permissions.GetValueOrDefault("ERPHideCostPrice") == 1;
            var categoryParams = f.CustomerCategories!.Select((_, i) => "@Cat" + i).ToArray();
            var categoryFilter = categoryParams.Length == 0 ? " AND 1=0" : " AND CustomerCategory IN (" + string.Join(",", categoryParams) + ")";
            var costFields = hideCost ? "0 AS total_cost, 0 AS gp_amnt, 0 AS gp_percent1" : "SUM(COALESCE(total_cost,0)) AS total_cost, SUM(COALESCE(gp_amnt,0)) AS gp_amnt, COALESCE((SUM(COALESCE(total_selling,0))-SUM(COALESCE(total_cost,0)))/NULLIF(SUM(COALESCE(total_selling,0)),0)*100,0) AS gp_percent1";
            using var cmd = new MySqlCommand("""
                SELECT MAX(CurrencySymbol) AS CurrencySymbol, customer, MAX(customer_name) AS customer_name,
                       store, MAX(store_name) AS store_name, MAX(category_name) AS category_name,
                       MAX(CustomerCategory) AS CustomerCategory, SUM(COALESCE(quantity,0)) AS quantity,
                       SUM(COALESCE(total_selling,0)) AS total_selling, MAX(COALESCE(CreditLimit,0)) AS CreditLimit,
                       SUM(COALESCE(Sales,0)) AS Sales,
                """ + costFields + """
                 FROM view_sales_by_customer
                 WHERE sale_date >= @From AND sale_date < @Until
                   AND store BETWEEN @StoreFrom AND @StoreTo
                   AND (doc_type IN (1,2) OR (@BT = 1 AND doc_type = 7))
                """ + (byCategory ? " AND (@Low = '' OR CustomerCategory >= @Low) AND (@High = '' OR CustomerCategory <= @High)" : " AND (@Low = '' OR customer >= @Low) AND (@High = '' OR customer <= @High)")
                + categoryFilter + CompanyAssignedStores.Filter(scope, "store") + " GROUP BY store, customer ORDER BY store, " + (byCategory ? "category_name, customer_name, customer" : "customer"), db);
            for (int i = 0; i < categoryParams.Length; i++) cmd.Parameters.AddWithValue(categoryParams[i], f.CustomerCategories[i]);
            cmd.Parameters.AddWithValue("@From", f.DateFrom.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@Until", f.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@StoreFrom", f.StoreFrom);
            cmd.Parameters.AddWithValue("@StoreTo", f.StoreTo);
            cmd.Parameters.AddWithValue("@Low", (byCategory ? f.CategoryFrom : f.CustomerFrom) ?? "");
            cmd.Parameters.AddWithValue("@High", (byCategory ? f.CategoryTo : f.CustomerTo) ?? "");
            cmd.Parameters.AddWithValue("@BT", bt);
            CompanyAssignedStores.Bind(cmd, scope);
            var data = new DataTable("SalesByCustomer");
            using (var reader = cmd.ExecuteReader()) data.Load(reader);
            ImageSource? logo = null;
            try
            {
                using var logoCmd = new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1", db);
                if (logoCmd.ExecuteScalar() is byte[] { Length: > 0 } bytes)
                {
                    using var stream = new MemoryStream(bytes);
                    using var image = System.Drawing.Image.FromStream(stream);
                    logo = new ImageSource(new System.Drawing.Bitmap(image), true);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException)
            { logger.LogWarning(ex, "Optional report logo unavailable."); }
            logger.LogInformation("Sales by Customer: {Rows} rows, BT={BT}, company={Company}, trace={Trace}", data.Rows.Count, bt, scope.Company.Id, request.TraceIdentifier);
            var report = new rpt_sales_by_customer_report_new();
            report.Bind(data, $"SALES SUMMARY BY CUSTOMER REPORT FROM {f.DateFrom:yyyy-MM-dd} to {f.DateTo:yyyy-MM-dd}", scope.Company.Name, scope.Username, logo, hideCost);
            return report;
        }
        catch (Exception ex) { logger.LogError(ex, "Sales by Customer failed. Trace {Trace}", request.TraceIdentifier); throw; }
    }
    private static bool ValidCashier(string? value) => value == null || value.Length <= 255;
    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 255;
}
