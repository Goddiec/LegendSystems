using System.Data;
using System.Drawing;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.GeneralLedger;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyLedgerListing
{
    internal const string Prefix = "LedgerAccountListingReport~";
    internal const string CategoryReport = "LedgerCategoryListingReport";
    private sealed record Criteria(string? StoreFrom, string? StoreTo, string? GlFrom, string? GlTo);

    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (!BackOfficeReportProvider.CanOpenCompanyFinancialReports(scope))
            throw new UnauthorizedAccessException("General Ledger report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 4096)
            throw new InvalidOperationException("Invalid ledger listing filters.");
        var base64 = token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=');
        var criteria = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(base64),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Ledger listing filters are missing.");
        if (!CompanyAssignedStores.Allows(scope, criteria.StoreFrom) || !CompanyAssignedStores.Allows(scope, criteria.StoreTo))
            throw new UnauthorizedAccessException("Select assigned stores for the ledger listing.");
        if (string.CompareOrdinal(criteria.StoreFrom, criteria.StoreTo) > 0 ||
            string.IsNullOrWhiteSpace(criteria.GlFrom) || string.IsNullOrWhiteSpace(criteria.GlTo) ||
            criteria.GlFrom.Length > 64 || criteria.GlTo.Length > 64 ||
            string.Compare(criteria.GlFrom, criteria.GlTo, StringComparison.OrdinalIgnoreCase) > 0)
            throw new InvalidOperationException("Select a valid store and account range.");

        using var connection = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A central company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();
        // The legacy view projects CurrencySymbol, Blocked and TaxType too.
        // The legacy designer displays only Number, LedgerDescription and Description.
        using var command = new MySqlCommand("""
            SELECT l.Number, l.Description AS LedgerDescription, c.Description
            FROM tblledger l
            INNER JOIN tblentrytype c ON l.Category = c.Code
            WHERE l.Number BETWEEN @AccountFrom AND @AccountTo
              AND l.Store BETWEEN @StoreFrom AND @StoreTo
            """ + CompanyAssignedStores.Filter(scope, "l.Store") + " ORDER BY l.Number, l.Store", connection);
        command.Parameters.AddWithValue("@AccountFrom", criteria.GlFrom.Trim());
        command.Parameters.AddWithValue("@AccountTo", criteria.GlTo.Trim());
        command.Parameters.AddWithValue("@StoreFrom", criteria.StoreFrom);
        command.Parameters.AddWithValue("@StoreTo", criteria.StoreTo);
        CompanyAssignedStores.Bind(command, scope);
        var data = new DataTable("LedgerListing");
        using (var reader = command.ExecuteReaderAsync(request.RequestAborted).GetAwaiter().GetResult())
            data.Load(reader);

        using var branches = new MySqlCommand("""
            SELECT code, COALESCE(NULLIF(alias, ''), description, '')
            FROM tblmultistore WHERE code IN (@StoreFrom, @StoreTo)
            """, connection);
        branches.Parameters.AddWithValue("@StoreFrom", criteria.StoreFrom);
        branches.Parameters.AddWithValue("@StoreTo", criteria.StoreTo);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var reader = branches.ExecuteReader())
            while (reader.Read())
                labels[reader.GetString(0)] = reader.GetString(1);

        var report = new rpt_gl_list_report();
        report.BindListing(data, scope.Company.Name, criteria.StoreFrom == criteria.StoreTo
            ? $"Branch: {StoreLabel(criteria.StoreFrom!)}"
            : $"Branch: {StoreLabel(criteria.StoreFrom!)} To {StoreLabel(criteria.StoreTo!)}",
            scope.Username, ReadLogo(connection));
        return report;

        string StoreLabel(string code) => labels.TryGetValue(code, out var label) && !string.IsNullOrWhiteSpace(label)
            ? $"{code} - {label}" : code;
    }

    internal static XtraReport OpenCategory(HttpContext request, CompanyScope scope)
    {
        if (!BackOfficeReportProvider.CanOpenCompanyFinancialReports(scope))
            throw new UnauthorizedAccessException("General Ledger report access denied.");
        using var connection = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A central company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();
        using var command = new MySqlCommand("SELECT Code, Description FROM tblentrytype", connection);
        var categories = new DataTable("LedgerCategories");
        using (var reader = command.ExecuteReaderAsync(request.RequestAborted).GetAwaiter().GetResult())
            categories.Load(reader);
        var report = new rpt_gl_cate_reporting();
        report.BindListing(categories, scope.Company.Name, scope.Username, ReadLogo(connection));
        return report;
    }

    internal static ImageSource? ReadLogo(MySqlConnection connection, bool useLegacyFallback = true)
    {
        using var command = new MySqlCommand("SELECT com_logo FROM tblparameters ORDER BY ID LIMIT 1", connection);
        if (command.ExecuteScalar() is not byte[] { Length: > 0 } logo)
            return useLegacyFallback ? LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadDefaultLogo() : null;
        using var stream = new MemoryStream(logo);
        using var image = Image.FromStream(stream);
        return new ImageSource(new Bitmap(image), true);
    }
}
