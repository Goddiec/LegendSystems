using LegendSystems.API.Authentication;
using DevExpress.XtraPrinting;
using DevExpress.XtraReports.UI;
using DevExpress.XtraReports.Web;
using DevExpress.XtraReports.Web.ClientControls;
using DevExpress.XtraReports.Web.WebDocumentViewer;
using Microsoft.Extensions.Caching.Memory;

namespace LegendSystems.API.Reports;

internal sealed class CompanyReportViewerAuthorization(IHttpContextAccessor accessor, IMemoryCache cache,
    ILogger<CompanyReportViewerAuthorization> logger)
    : WebDocumentViewerOperationLogger, IWebDocumentViewerAuthorizationService, IExportingAuthorizationService
{
    private sealed record Owner(ulong Company, ulong User, ulong Session, ulong ErpUser, string Stores,
        bool CustomerReports, bool SupplierInvoices, bool FinancialReports, bool InventoryCategories, bool HideCost);
    private bool openingReport;

    private Owner? CurrentOwner()
    {
        var context = accessor.HttpContext;
        if (context is null || CompanyAssignedStores.Resolve(context) is not { } scope)
            return null;

        var customerReports = Allowed("ERPReportsCustomers");
        var supplierInvoices = SupplierInvoiceDocuments.CanOpen(scope);
        var financialReports = BackOfficeReportProvider.CanOpenCompanyFinancialReports(scope);
        var inventoryCategories = LegacyInventoryCategoryListing.CanOpen(scope);
        if (!Allowed("ERPReports") || (!customerReports && !supplierInvoices && !financialReports && !inventoryCategories))
            return null;
        return new(scope.Company.Id, scope.CentralUser, scope.ParentSession, scope.ErpUser,
            System.Text.Json.JsonSerializer.Serialize(scope.Stores.OrderBy(store => store, StringComparer.Ordinal)),
            customerReports, supplierInvoices, financialReports, inventoryCategories, Allowed("ERPHideCostPrice"));

        bool Allowed(string permission) => scope.Permissions.TryGetValue(permission, out var value) && value == 1;
    }

    private void Remember(string kind, string id)
    {
        if (!string.IsNullOrEmpty(id) && CurrentOwner() is { } owner)
            cache.Set((typeof(CompanyReportViewerAuthorization), kind, id), owner, TimeSpan.FromMinutes(30));
    }

    private bool Owns(string kind, string id) =>
        !string.IsNullOrEmpty(id) && CurrentOwner() is { } owner &&
        cache.TryGetValue((typeof(CompanyReportViewerAuthorization), kind, id), out Owner? stored) && stored == owner;

    public bool CanCreateReport()
    {
        if (CurrentOwner() is null) return false;
        var request = accessor.HttpContext!.Request;
        openingReport = HttpMethods.IsPost(request.Method) && request.HasFormContentType &&
            request.Form["actionKey"] == "openReport";
        return openingReport;
    }
    public bool CanCreateDocument() => CurrentOwner() is not null;
    public bool CanReadReport(string reportId)
    {
        if (Owns("report", reportId)) return true;
        // During openReport, DevExpress creates a fresh server-side identifier
        // and asks for its parameters before firing the report-opening callback.
        if (!openingReport || reportId is not { Length: 32 } || !reportId.All(Uri.IsHexDigit) ||
            cache.TryGetValue((typeof(CompanyReportViewerAuthorization), "report", reportId), out _))
            return false;
        openingReport = false;
        Remember("report", reportId);
        return Owns("report", reportId);
    }
    public bool CanReadDocument(string documentId)
    {
        if (!Owns("document", documentId)) return false;
        if (cache.TryGetValue((SalesJournalsViewerDiagnostics.TraceItem, documentId), out string? trace) &&
            accessor.HttpContext is { } request)
            request.Items[SalesJournalsViewerDiagnostics.TraceItem] = trace;
        return true;
    }

    private void TrackSalesJournals(string documentId, string reportUrl)
    {
        if (reportUrl?.StartsWith(LegacySalesJournals.Prefix, StringComparison.Ordinal) != true ||
            accessor.HttpContext is not { } request)
            return;

        request.Items[SalesJournalsViewerDiagnostics.TraceItem] = request.TraceIdentifier;
        if (!string.IsNullOrEmpty(documentId))
            cache.Set((SalesJournalsViewerDiagnostics.TraceItem, documentId), request.TraceIdentifier, TimeSpan.FromMinutes(30));
    }

    public override void CachedDocumentSourceSerializing(string documentId, DevExpress.XtraPrinting.Caching.CachedDocumentSource source,
        GeneratedDocumentDetails details, DevExpress.XtraPrinting.Caching.DocumentStorage storage, PrintingSystemBase printingSystem)
    {
        base.CachedDocumentSourceSerializing(documentId, source, details, storage, printingSystem);
        if (cache.TryGetValue((SalesJournalsViewerDiagnostics.TraceItem, documentId), out string? trace))
            logger.LogInformation("Sales Journals document generation completed with {PageCount} pages. Trace {TraceId}.",
                details.PageCount, trace);
    }
    public bool CanReleaseReport(string reportId) => CanReadReport(reportId);
    public bool CanReleaseDocument(string documentId) => CanReadDocument(documentId);
    public bool CanReadExportedDocument(string id) => Owns("export", id);

    public override void ReportOpening(string reportId, string reportUrl, string documentId, XtraReport report,
        CachedReportSourceWeb cachedReportSource)
    {
        Remember("report", reportId);
        Remember("document", documentId);
        TrackSalesJournals(documentId, reportUrl);
        base.ReportOpening(reportId, reportUrl, documentId, report, cachedReportSource);
    }

    public override void BuildStarted(string reportId, string reportUrl, string documentId, ReportBuildProperties buildProperties)
    {
        if (CanReadReport(reportId))
        {
            Remember("document", documentId);
            if (reportUrl?.StartsWith(LegacySalesByItem.Prefix, StringComparison.Ordinal) == true)
                ReportViewerDiagnostics.Track(accessor.HttpContext, "SalesByItemReport");

            TrackSalesJournals(documentId, reportUrl);
        }
        base.BuildStarted(reportId, reportUrl, documentId, buildProperties);
    }

    public override Task ReportOpeningAsync(string reportId, string reportUrl, string documentId, XtraReport report,
        CachedReportSourceWeb cachedReportSource)
    {
        Remember("report", reportId);
        Remember("document", documentId);
        TrackSalesJournals(documentId, reportUrl);
        return base.ReportOpeningAsync(reportId, reportUrl, documentId, report, cachedReportSource);
    }

    public override Task BuildStartedAsync(string reportId, string reportUrl, string documentId,
        ReportBuildProperties buildProperties)
    {
        if (CanReadReport(reportId))
        {
            Remember("document", documentId);
            if (reportUrl?.StartsWith(LegacySalesByItem.Prefix, StringComparison.Ordinal) == true)
                ReportViewerDiagnostics.Track(accessor.HttpContext, "SalesByItemReport");

            TrackSalesJournals(documentId, reportUrl);
        }
        return base.BuildStartedAsync(reportId, reportUrl, documentId, buildProperties);
    }

    public override ExportedDocument ExportDocumentStarting(string documentId, string asyncExportOperationId,
        string format, ExportOptions options, PrintingSystemBase printingSystem, Func<ExportedDocument> doExportSynchronously)
    {
        if (!CanReadDocument(documentId))
            throw new UnauthorizedAccessException("Report document access denied.");
        Remember("export", asyncExportOperationId);
        return base.ExportDocumentStarting(documentId, asyncExportOperationId, format, options, printingSystem, doExportSynchronously);
    }
}
