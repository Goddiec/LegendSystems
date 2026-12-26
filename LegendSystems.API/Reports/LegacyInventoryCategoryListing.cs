using System.Data;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Inventory;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyInventoryCategoryListing
{
    internal const string Identifier = "InventoryCategoryListingReport";

    internal static bool CanOpen(CompanyScope scope) =>
        scope.Permissions.TryGetValue("ERPReports", out var reports) && reports == 1 &&
        scope.Permissions.TryGetValue("ERPReportsInventory", out var inventory) && inventory == 1;

    internal static XtraReport Open(HttpContext request, CompanyScope scope)
    {
        if (!CanOpen(scope))
            throw new UnauthorizedAccessException("Inventory report access denied.");

        using var connection = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A central company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        // No store restriction: tblinventorycategory is company-wide master data.
        using var query = new MySqlCommand(
            "SELECT Code AS Code, Description AS Description FROM tblinventorycategory ORDER BY Code, Description", connection);
        var data = new DataTable("InventoryCategories");
        using (var reader = query.ExecuteReaderAsync(request.RequestAborted).GetAwaiter().GetResult())
            data.Load(reader);

        ImageSource? logo = null;
        try
        {
            logo = LegacyLedgerListing.ReadLogo(connection);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException)
        {
            request.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(nameof(LegacyInventoryCategoryListing))
                .LogWarning(ex, "Optional inventory category report logo unavailable.");
        }

        var report = new rpt_item_cate_reporting();
        report.Bind(data, scope.Company.Name, scope.Username, logo);
        return report;
    }
}
