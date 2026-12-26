using System.Data;
using System.Runtime.InteropServices;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySalesJournals
{
    internal const string Prefix = "SalesJournalsReport~";
    internal sealed record Criteria(DateOnly DateFrom, DateOnly DateTo, string StoreFrom, string StoreTo)
    {
        internal bool IsValid => DateFrom != default && DateTo >= DateFrom && DateTo < DateOnly.MaxValue &&
            !string.IsNullOrWhiteSpace(StoreFrom) && !string.IsNullOrWhiteSpace(StoreTo) &&
            string.CompareOrdinal(StoreFrom, StoreTo) <= 0;
    }

    internal static bool CanOpen(CompanyScope scope) =>
        scope.Permissions.GetValueOrDefault("ERPReports") == 1 &&
        scope.Permissions.GetValueOrDefault("ERPReportsCustomers") == 1;

    private static bool HideCost(CompanyScope scope) => scope.Permissions.GetValueOrDefault("ERPHideCostPrice") == 1;

    internal static Task<MySqlConnection> ConnectAsync(HttpContext request, CancellationToken cancellationToken) =>
        CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

    internal static async Task<DataTable> ReadAsync(MySqlConnection connection, CompanyScope scope, Criteria filters,
        CancellationToken cancellationToken, ILogger? logger = null)
    {
        Validate(scope, filters);

        using var command = new MySqlCommand("""
            SELECT CurrencySymbol, doc_number, doc_type, doc_desc, sale_date, item_code, description,
                   quantity, CASE WHEN @HideCost THEN NULL ELSE cost_price END AS cost_price,
                   incl_price, excl_price, tax, incl_line_total, exclusive_total, store_code, store, customer, customer_name
            FROM view_sales_journals
            WHERE sale_date >= @DateFrom AND sale_date < @Until AND doc_type IN (1, 2, 7)
              AND store_code BETWEEN @StoreFrom AND @StoreTo
            """ + CompanyAssignedStores.Filter(scope, "store_code"), connection);
        command.Parameters.AddWithValue("@HideCost", HideCost(scope));
        command.Parameters.AddWithValue("@DateFrom", filters.DateFrom.ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@Until", filters.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@StoreFrom", filters.StoreFrom);
        command.Parameters.AddWithValue("@StoreTo", filters.StoreTo);
        CompanyAssignedStores.Bind(command, scope);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        logger?.LogInformation("Sales Journals SQL executed.");
        var table = new DataTable("SalesJournals");
        table.Load(reader);
        logger?.LogInformation("Sales Journals loaded {RowCount} rows. Column types: {ColumnTypes}.",
            table.Rows.Count, string.Join(", ", table.Columns.Cast<DataColumn>()
                .Select(column => $"{column.ColumnName}={column.DataType.Name}")));
        return table;
    }

    internal static rpt_sales_journals Open(string id, HttpContext request, CompanyScope scope)
    {
        request.Items[SalesJournalsViewerDiagnostics.TraceItem] = request.TraceIdentifier;
        var logger = request.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(nameof(LegacySalesJournals));
        using var logScope = logger?.BeginScope(new Dictionary<string, object>
        {
            ["Report"] = "SalesJournalsReport",
            ["TraceId"] = request.TraceIdentifier,
            ["CompanyId"] = scope.Company.Id
        });
        var stage = "DecodeCriteria";
        try
        {
            logger?.LogInformation("Sales Journals provider invoked for company {CompanyId}, trace {TraceId}.",
                scope.Company.Id, request.TraceIdentifier);
            var token = id[Prefix.Length..];
            if (token.Length is < 4 or > 4096)
                throw new InvalidOperationException("Invalid sales journal filters.");
            var base64 = token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=');
            var filters = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(base64),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)) ??
                throw new InvalidOperationException("Sales journal filters are missing.");
            logger?.LogInformation("Sales Journals criteria decoded for {DateFrom} through {DateTo}.",
                filters.DateFrom, filters.DateTo);

            stage = "ValidateScope";
            Validate(scope, filters);
            logger?.LogInformation("Sales Journals permissions and store scope validated. Cost restricted: {HideCost}.",
                HideCost(scope));

            stage = "OpenConnection";
            using var connection = ConnectAsync(request, request.RequestAborted).GetAwaiter().GetResult();
            logger?.LogInformation("Sales Journals registered database connection opened.");

            stage = "ReadData";
            var table = ReadAsync(connection, scope, filters, request.RequestAborted, logger).GetAwaiter().GetResult();
            stage = "CreateLayout";
            var report = new rpt_sales_journals();
            try
            {
                logger?.LogInformation("Sales Journals original layout instantiated.");
                stage = "ReadLogo";
                var logo = ReadOptionalLogo(connection, logger, request.TraceIdentifier, scope.Company.Id);
                logger?.LogInformation("Sales Journals company logo lookup finished. Logo set: {HasLogo}.", logo is not null);
                stage = "BindJournal";
                report.BindJournal(table, scope.Company.Name, scope.Username, filters.DateFrom, filters.DateTo,
                    HideCost(scope), logo);
                var trace = request.TraceIdentifier;
                var company = scope.Company.Id;
                report.PrintingSystem.CreateDocumentException += (_, error) =>
                    logger?.LogError(error.Exception,
                        "Sales Journals document generation failed for company {CompanyId}, report trace {TraceId}.", company, trace);
                logger?.LogInformation("Sales Journals BindJournal completed.");
                return report;
            }
            catch
            {
                report.Dispose();
                throw;
            }
        }
        catch (Exception error)
        {
            logger?.LogError(error, "Sales Journals failed at {Stage} for company {CompanyId}, trace {TraceId}.",
                stage, scope.Company.Id, request.TraceIdentifier);
            throw;
        }
    }

    private static ImageSource? ReadOptionalLogo(MySqlConnection connection, ILogger? logger, string traceId, ulong companyId)
    {
        try
        {
            return LegacyLedgerListing.ReadLogo(connection, useLegacyFallback: false);
        }
        catch (Exception error) when (error is ArgumentException or ExternalException ||
            error is MySqlException { Number: 1054 or 1142 or 1143 or 1146 })
        {
            // Logo data is optional in some legacy company databases.
            logger?.LogWarning(error, "Sales Journals omitted an unavailable or unreadable company logo. Company {CompanyId}, trace {TraceId}.",
                companyId, traceId);
            return null;
        }
    }

    private static void Validate(CompanyScope scope, Criteria filters)
    {
        if (!CanOpen(scope) || !CompanyAssignedStores.Allows(scope, filters.StoreFrom) ||
            !CompanyAssignedStores.Allows(scope, filters.StoreTo))
            throw new UnauthorizedAccessException("Sales Journals report access denied.");
        if (!filters.IsValid)
            throw new InvalidOperationException("Select a valid sales journal date and store range.");
    }
}
