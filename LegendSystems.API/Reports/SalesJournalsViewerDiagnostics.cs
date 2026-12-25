using DevExpress.XtraReports.Web.WebDocumentViewer;

namespace LegendSystems.API.Reports;

internal sealed class SalesJournalsViewerDiagnostics(
    IHttpContextAccessor accessor, ILogger<SalesJournalsViewerDiagnostics> logger) : WebDocumentViewerExceptionHandler
{
    internal static readonly object TraceItem = new();

    public override string GetExceptionMessage(Exception exception) =>
        LogSalesJournalsFailure(exception) ?? base.GetExceptionMessage(exception);

    public override string GetDocumentCreationExceptionMessage(DocumentCreationException exception) =>
        LogSalesJournalsFailure(exception) ?? base.GetDocumentCreationExceptionMessage(exception);

    private string? LogSalesJournalsFailure(Exception exception)
    {
        if (accessor.HttpContext is not { } request || request.Items[TraceItem] is not string reportTrace)
            return null;

        logger.LogError(exception, "Sales Journals viewer callback failed. Trace {TraceId}, report trace {ReportTraceId}.",
            request.TraceIdentifier, reportTrace);
        return $"Could not generate Sales Journals. Contact support with reference {request.TraceIdentifier}.";
    }
}
