using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyTurnoverComparison
{

    internal const string Prefix = "TurnoverComparisonReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string DateFrom, string DateTo);

    internal static (string FromStore, string ToStore, DateOnly FromDate, DateOnly ToDate)
        ValidateCriteria(Criteria criteria)
    {
        var fromStore = criteria.StoreFrom?.Trim() ?? "";
        var toStore = criteria.StoreTo?.Trim() ?? "";
        if (fromStore.Length is < 1 or > 45 || toStore.Length is < 1 or > 45 ||
            string.CompareOrdinal(fromStore, toStore) > 0)
            throw new ArgumentException("Invalid store range.");
        if (!DateOnly.TryParseExact(criteria.DateFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var fromDate) ||
            !DateOnly.TryParseExact(criteria.DateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var toDate) ||
            fromDate > toDate || toDate == DateOnly.MaxValue || fromDate.Year < 1000)
            throw new ArgumentException("Invalid turnover comparison report dates.");

        return (fromStore, toStore, fromDate, toDate);
    }

    internal static XtraReport Open(string id, HttpContext request)
    {
        var logger = request.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(LegacyTurnoverComparison));
        logger.LogInformation("Turnover comparison provider entered. Trace: {TraceId}", request.TraceIdentifier);
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Turnover comparison report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid turnover comparison report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing turnover comparison report criteria.");
        var (fromStore, toStore, fromDate, toDate) = ValidateCriteria(criteria);
        if (!CompanyAssignedStores.Allows(scope, fromStore) || !CompanyAssignedStores.Allows(scope, toStore))
            throw new UnauthorizedAccessException("Store access denied.");

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        // The selector explicitly prepares and verifies the view through the
        // preparation endpoint. The DevExpress provider is now read-only.
        logger.LogInformation("Turnover comparison reading data from {Server}/{Database}", db.DataSource, db.Database);

        var data = new DataTable("TurnoverComparison");
        var sql = @"SELECT p.store,p.storename,p.sale_date,p.month,p.monthname,p.year,
            p.total_sales_value,p.average_sale_value,p.number_of_sales,p.CurrencySymbol,
            COALESCE(p.prev_month_sales,0) AS prev_month_sales,
            COALESCE(p.growth_percentage,0) AS growth_percentage
            FROM view_turnover_monthly_new p
            WHERE p.sale_date >= @DateFrom AND p.sale_date < @DateToExclusive
            AND p.store BETWEEN @StoreFrom AND @StoreTo" + CompanyAssignedStores.Filter(scope,"p.store") + " ORDER BY p.store,p.year,p.month,p.sale_date";
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.Parameters.AddWithValue("@DateFrom", new DateTime(fromDate.Year, fromDate.Month, 1));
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
                .CreateLogger(nameof(LegacyTurnoverComparison)).LogWarning(ex, "Optional turnover comparison report logo unavailable.");
        }

        var currencies = data.AsEnumerable().Select(r => Convert.ToString(r["CurrencySymbol"]) ?? "").Distinct(StringComparer.Ordinal).ToArray();
        if (currencies.Length > 1) throw new InvalidOperationException("Select stores with the same currency for turnover comparison totals.");
        var report = new monthly_turnover_reporting_new();
        report.Bind(data, from, to, logo);
        return report;
    }
}
