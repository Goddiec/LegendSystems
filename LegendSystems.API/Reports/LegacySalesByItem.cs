using System.Data;
using System.Runtime.InteropServices;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySalesByItem
{
    internal const string Prefix = "SalesByItemReport~";

    internal sealed record Criteria(DateOnly DateFrom, DateOnly DateTo, string StoreFrom, string StoreTo,
        string FilterBy, string? CategoryFrom, string? CategoryTo, string? ItemFrom, string? ItemTo,
        bool DetailedSummary, string[]? CustomerCategories);

    internal static bool CanOpen(CompanyScope scope) =>
        scope.Permissions.GetValueOrDefault("ERPReports") == 1 &&
        scope.Permissions.GetValueOrDefault("ERPReportsCustomers") == 1;

    internal static Task<MySqlConnection> ConnectAsync(HttpContext request, CancellationToken cancellationToken) =>
        CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

    internal static async Task<DataTable> ReadAsync(MySqlConnection db, CompanyScope scope, Criteria filters,
        CancellationToken cancellationToken, ILogger? logger = null)
    {
        if (!CanOpen(scope) || !CompanyAssignedStores.Allows(scope, filters.StoreFrom) ||
            !CompanyAssignedStores.Allows(scope, filters.StoreTo))
            throw new UnauthorizedAccessException("Sales by Item requires report permission and assigned stores.");
        if (filters.DateFrom == default || filters.DateTo < filters.DateFrom || filters.DateTo == DateOnly.MaxValue ||
            string.CompareOrdinal(filters.StoreFrom, filters.StoreTo) > 0 ||
            filters.FilterBy is not ("category" or "item" or "store") ||
            (filters.FilterBy == "category" && (!ValidBound(filters.CategoryFrom) || !ValidBound(filters.CategoryTo))) ||
            (filters.FilterBy == "item" && (filters.ItemFrom?.Length > 100 || filters.ItemTo?.Length > 100 ||
                (filters.ItemFrom is { Length: > 0 } && filters.ItemTo is { Length: > 0 } &&
                    string.CompareOrdinal(filters.ItemFrom, filters.ItemTo) > 0))) ||
            filters.CustomerCategories?.Any(category => !ValidBound(category)) == true)
            throw new InvalidOperationException("Select valid Sales by Item filters.");

        var detail = filters.DetailedSummary;
        var byItem = filters.FilterBy == "item";
        var hideCost = scope.Permissions.GetValueOrDefault("ERPHideCostPrice") == 1;
        // Match the launcher: one row per transaction in detail mode, one per legacy item group in summary.
        var select = detail
            ? """
              SELECT CurrencySymbol, doc_number, item_code, Description, COALESCE(Quantity,0) AS Quantity,
                     COALESCE(ExclPrice,0) AS ExclPrice, COALESCE(InclPrice,0) AS InclPrice,
                     COALESCE(Tax,0) AS Tax, COALESCE(ExclusiveTotal,0) AS ExclusiveTotal,
                     COALESCE(InclLineTotal,0) AS InclLineTotal, category, sale_date, store, StoreDesc, doc_type, customer,
                     CASE WHEN @HideCost THEN NULL ELSE COALESCE(cost_price,0) END AS cost_price,
                     CASE WHEN @HideCost THEN NULL ELSE COALESCE(total_cost,0) END AS total_cost,
                     CASE WHEN @HideCost THEN NULL ELSE COALESCE(ExclusiveTotal,0) - COALESCE(total_cost,0) END AS gp_amnt,
                     CASE WHEN @HideCost THEN NULL ELSE COALESCE(
                         (COALESCE(ExclusiveTotal,0) - COALESCE(total_cost,0)) / NULLIF(ExclusiveTotal,0) * 100, 0) END AS gp_per
              FROM view_sales_summary_by_item_category
              """
            : """
              SELECT MIN(CurrencySymbol) AS CurrencySymbol, item_code, MIN(Description) AS Description,
                     SUM(COALESCE(Quantity,0)) AS Quantity, SUM(COALESCE(Tax,0)) AS Tax,
                     SUM(COALESCE(ExclusiveTotal,0)) AS ExclusiveTotal, SUM(COALESCE(InclLineTotal,0)) AS InclLineTotal,
                     MIN(category) AS category, store, MIN(StoreDesc) AS StoreDesc,
                     CASE WHEN @HideCost THEN NULL ELSE SUM(COALESCE(total_cost,0)) END AS total_cost,
                     CASE WHEN @HideCost THEN NULL ELSE SUM(COALESCE(ExclusiveTotal,0) - COALESCE(total_cost,0)) END AS gp_amnt,
                     CASE WHEN @HideCost THEN NULL ELSE COALESCE(
                         SUM(COALESCE(ExclusiveTotal,0) - COALESCE(total_cost,0)) / NULLIF(SUM(ExclusiveTotal),0) * 100, 0) END AS gp_per
              FROM view_sales_summary_by_item
              """;
        var range = filters.FilterBy switch
        {
            "category" => " AND category BETWEEN @RangeFrom AND @RangeTo",
            "item" => " AND (@RangeFrom IS NULL OR item_code >= @RangeFrom) AND (@RangeTo IS NULL OR item_code <= @RangeTo)",
            _ => ""
        };
        var customerCategories = filters.CustomerCategories ?? [];
        var customerFilter = customerCategories.Length == 0 ? "" : """
             AND CustomerCategory IN
                 (SELECT code FROM JSON_TABLE(@CustomerCategories, '$[*]' COLUMNS(code VARCHAR(255) PATH '$')) AS selected)
            """;
        var order = detail ? " ORDER BY Quantity, category, sale_date, doc_number"
            : byItem ? " GROUP BY store, item_code ORDER BY Quantity, item_code"
            : " GROUP BY store, item_code, category ORDER BY Quantity, category, item_code";
        using var command = new MySqlCommand(select + """

             WHERE doc_type IN (1, 2, 7) AND sale_date >= @DateFrom AND sale_date < @Until
               AND store BETWEEN @StoreFrom AND @StoreTo
            """ + range + customerFilter + CompanyAssignedStores.Filter(scope, "store") + order, db);
        command.Parameters.AddWithValue("@HideCost", hideCost);
        command.Parameters.AddWithValue("@DateFrom", filters.DateFrom.ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@Until", filters.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@StoreFrom", filters.StoreFrom);
        command.Parameters.AddWithValue("@StoreTo", filters.StoreTo);
        if (range.Length > 0)
        {
            command.Parameters.AddWithValue("@RangeFrom", byItem ? Optional(filters.ItemFrom) : filters.CategoryFrom);
            command.Parameters.AddWithValue("@RangeTo", byItem ? Optional(filters.ItemTo) : filters.CategoryTo);
        }
        if (customerCategories.Length > 0)
            command.Parameters.AddWithValue("@CustomerCategories", JsonSerializer.Serialize(customerCategories));
        CompanyAssignedStores.Bind(command, scope);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var data = new DataTable("SalesByItem");
        data.Load(reader);
        logger?.LogInformation("Sales by Item loaded {RowCount} {Mode} rows in {ElapsedMs} ms for company {CompanyId}.",
            data.Rows.Count, detail ? "detail" : "summary", timer.ElapsedMilliseconds, scope.Company.Id);
        return data;
    }

    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (!CanOpen(scope)) throw new UnauthorizedAccessException("Sales by Item report access denied.");
        var logger = request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySalesByItem));
        var trace = request.TraceIdentifier;
        try
        {
            var token = id[Prefix.Length..];
            if (token.Length is < 4 or > 16384) throw new InvalidOperationException("Invalid Sales by Item filters.");
            var base64 = token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=');
            var filters = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(base64),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing Sales by Item filters.");
            using var db = ConnectAsync(request, request.RequestAborted).GetAwaiter().GetResult();
            var data = ReadAsync(db, scope, filters, request.RequestAborted, logger).GetAwaiter().GetResult();
            var hideCost = scope.Permissions.GetValueOrDefault("ERPHideCostPrice") == 1;
            logger.LogInformation(
                "Sales by Item cost visibility for company {CompanyId}, ERP user {ErpUserId}, group {GroupId}: ERPHideCostPrice={HideCostPrice}, detailed={Detailed}, trace {TraceId}.",
                scope.Company.Id, scope.ErpUser, scope.ErpGroupId,
                scope.Permissions.TryGetValue("ERPHideCostPrice", out var permission) ? permission : (int?)null,
                filters.DetailedSummary, trace);
            var dateRange = $"{filters.DateFrom:yyyy-MM-dd} TO {filters.DateTo:yyyy-MM-dd}";
            var branches = filters.StoreFrom == filters.StoreTo ? filters.StoreFrom : $"{filters.StoreFrom} – {filters.StoreTo}";
            var logo = ReadOptionalLogo(db, logger, scope.Company.Id, trace);
            if (filters.DetailedSummary)
            {
                var report = new sales_by_inventory_category();
                report.Bind(data, $"SALES BY INVENTORY CATEGORY DETAILS FROM {dateRange}", scope.Company.Name,
                    branches, scope.Username, hideCost, logo);
                return report;
            }
            var summary = new rpt_sales_by_items_report();
            summary.Bind(data, $"SALES SUMMARY BY ITEM REPORT FROM {dateRange}", scope.Company.Name,
                branches, scope.Username, hideCost, filters.FilterBy == "store", logo);
            return summary;
        }
        catch (Exception error)
        {
            logger.LogError(error, "Sales by Item failed for company {CompanyId}, trace {TraceId}.", scope.Company.Id, trace);
            throw;
        }
    }

    private static ImageSource? ReadOptionalLogo(MySqlConnection db, ILogger logger, ulong companyId, string trace)
    {
        try
        {
            using var command = new MySqlCommand("SELECT com_logo FROM tblparameters ORDER BY ID LIMIT 1", db);
            if (command.ExecuteScalar() is not byte[] { Length: > 0 } logo) return null;
            using var stream = new MemoryStream(logo);
            using var image = System.Drawing.Image.FromStream(stream);
            return new ImageSource(new System.Drawing.Bitmap(image), true);
        }
        catch (Exception error) when (error is ArgumentException or ExternalException ||
            error is MySqlException { Number: 1054 or 1142 or 1143 or 1146 })
        {
            logger.LogWarning(error, "Sales by Item omitted the optional company logo for company {CompanyId}, trace {TraceId}.",
                companyId, trace);
            return null;
        }
    }

    private static bool ValidBound(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 255;
    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
