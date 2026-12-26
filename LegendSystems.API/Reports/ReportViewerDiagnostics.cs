using DevExpress.XtraReports.Web.WebDocumentViewer;

namespace LegendSystems.API.Reports;

internal sealed class ReportViewerDiagnostics(
    IHttpContextAccessor accessor, ILogger<ReportViewerDiagnostics> logger) : WebDocumentViewerExceptionHandler
{
    private static readonly object ReportKind = new();
    internal static void Track(HttpContext? request, string reportKind)
    {
        if (request is not null) request.Items[ReportKind] = reportKind;
    }
    public override string GetExceptionMessage(Exception exception) =>
        SupportMessage(exception) ?? base.GetExceptionMessage(exception);
    public override string GetDocumentCreationExceptionMessage(DocumentCreationException exception) =>
        SupportMessage(exception) ?? base.GetDocumentCreationExceptionMessage(exception);
    private string? SupportMessage(Exception exception)
    {
        if (accessor.HttpContext is not { } request) return null;
        if (request.Items[SalesJournalsViewerDiagnostics.TraceItem] is string reportTrace)
        {
            logger.LogError(exception, "Sales Journals viewer callback failed. Trace {TraceId}, report trace {ReportTraceId}.", request.TraceIdentifier, reportTrace);
            return $"Could not generate Sales Journals. Contact support with reference {request.TraceIdentifier}.";
        }
        if (request.Items[ReportKind] is not string reportKind) return null;
        logger.LogError(exception, "Report viewer {ReportKind} failed. Trace {TraceId}.", reportKind, request.TraceIdentifier);
        return $"Could not open or generate the report. Support reference {request.TraceIdentifier}.";
    }
}
