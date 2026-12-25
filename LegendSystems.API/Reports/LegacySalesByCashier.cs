using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySalesByCashier
{
    internal const string Prefix = "SalesByCashierReport~";
    internal sealed record Criteria(DateOnly DateFrom, DateOnly DateTo, string StoreFrom, string StoreTo, string CashierFrom, string CashierTo);

    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1)
            throw new UnauthorizedAccessException("Report access denied.");
        var logger = request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySalesByCashier));
        try
        {
            var token = id[Prefix.Length..];
            if (token.Length is < 4 or > 16384) throw new InvalidOperationException("Invalid report filters.");
            var f = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing report filters.");
            if (f.DateFrom == default || f.DateTo < f.DateFrom || f.DateTo == DateOnly.MaxValue || !Valid(f.StoreFrom) || !Valid(f.StoreTo) || !ValidCashier(f.CashierFrom) || !ValidCashier(f.CashierTo) || string.CompareOrdinal(f.StoreFrom, f.StoreTo) > 0)
                throw new InvalidOperationException("Select valid report filters.");
            if (!CompanyAssignedStores.Allows(scope, f.StoreFrom) || !CompanyAssignedStores.Allows(scope, f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
            var bt = scope.Permissions.GetValueOrDefault("ERPBTMode") == 1;
            using var db = CompanyOperationalConnection.OpenAsync(request, () => throw new InvalidOperationException("Company session required."), request.RequestAborted).GetAwaiter().GetResult();
            using var cmd = new MySqlCommand("""
                SELECT CurrencySymbol, doc_number, doc_desc, sale_date, sale_time,
                       COALESCE(total_incl,0) AS total_incl, COALESCE(total_tax,0) AS total_tax,
                       COALESCE(total_excl,0) AS total_excl, customer, customer_name,
                       user_id, cashier_name, COALESCE(discount,0) AS discount, store, store_name, doc_type
                FROM view_sales_by_cashier
                WHERE sale_date >= @From AND sale_date < @Until
                  AND store BETWEEN @StoreFrom AND @StoreTo
                  AND (@CashierFrom = '' OR user_id >= @CashierFrom)
                  AND (@CashierTo = '' OR user_id <= @CashierTo)
                  AND (doc_type IN (1,2) OR (@BT = 1 AND doc_type = 7))
                """ + CompanyAssignedStores.Filter(scope, "store") + " ORDER BY store, user_id, sale_date, sale_time, doc_number", db);
            cmd.Parameters.AddWithValue("@From", f.DateFrom.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@Until", f.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@StoreFrom", f.StoreFrom);
            cmd.Parameters.AddWithValue("@StoreTo", f.StoreTo);
            cmd.Parameters.AddWithValue("@CashierFrom", f.CashierFrom ?? "");
            cmd.Parameters.AddWithValue("@CashierTo", f.CashierTo ?? "");
            cmd.Parameters.AddWithValue("@BT", bt);
            CompanyAssignedStores.Bind(cmd, scope);
            var data = new DataTable("SalesByCashier");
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
            logger.LogInformation("Sales by Cashier: {Rows} rows, BT={BT}, company={Company}, trace={Trace}", data.Rows.Count, bt, scope.Company.Id, request.TraceIdentifier);
            var report = new rpt_sales_by_cashier_report();
            report.Bind(data, $"Sales Summary by Cashier from {f.DateFrom:yyyy-MM-dd} to {f.DateTo:yyyy-MM-dd}", scope.Company.Name, scope.Username, logo);
            return report;
        }
        catch (Exception ex) { logger.LogError(ex, "Sales by Cashier failed. Trace {Trace}", request.TraceIdentifier); throw; }
    }
    private static bool ValidCashier(string? value) => value == null || value.Length <= 255;
    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 255;
}
