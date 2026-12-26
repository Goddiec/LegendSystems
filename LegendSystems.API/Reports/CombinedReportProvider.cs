
using System.Reflection;
using DevExpress.XtraReports.Services;
using DevExpress.XtraReports.UI;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Reports
{
    /// <summary>
    /// Routes customer analysis reports, document printing
    /// and all other ERP reports to their respective providers.
    /// </summary>
    public sealed class CombinedReportProvider : IReportProvider
    {
        private readonly PrintingDocuments _printingDocuments;
        private readonly BackOfficeReportProvider _backOfficeReportProvider;
        private readonly CustomerAnalysisReports _customerAnalysisReports;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ILogger<CombinedReportProvider> _logger;
        private static readonly string Build = typeof(CombinedReportProvider).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

        public CombinedReportProvider(
            PrintingDocuments printingDocuments,
            BackOfficeReportProvider backOfficeReportProvider,
            CustomerAnalysisReports customerAnalysisReports,
            IHttpContextAccessor httpContextAccessor, ILogger<CombinedReportProvider> logger)
        {
            _printingDocuments = printingDocuments;
            _backOfficeReportProvider = backOfficeReportProvider;
            _customerAnalysisReports = customerAnalysisReports;
            _httpContextAccessor = httpContextAccessor;
            _logger = logger;
        }

        public XtraReport? GetReport(
            string id,
            ReportProviderContext context)
        {
            if (id.StartsWith(LegacyItemHistory.Prefix, StringComparison.Ordinal))
            {
                var historyRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(historyRequest, "ItemHistoryReport");
                return LegacyItemHistory.Open(id, historyRequest);
            }

            if (id.StartsWith(LegacyInventoryItemListing.Prefix, StringComparison.Ordinal))
            {
                var reorderRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(reorderRequest, "InventoryItemListingReport");
                return LegacyInventoryItemListing.Open(id, reorderRequest);
            }

            if (id.StartsWith(LegacyInventoryValuation.Prefix, StringComparison.Ordinal))
            {
                var reorderRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(reorderRequest, "InventoryValuationReport");
                return LegacyInventoryValuation.Open(id, reorderRequest);
            }

            if (id.StartsWith(LegacyStockOnHand.Prefix, StringComparison.Ordinal))
            {
                var reorderRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(reorderRequest, "StockOnHandReport");
                return LegacyStockOnHand.Open(id, reorderRequest);
            }

            if (id.StartsWith(LegacyInventoryActivitySummary.Prefix, StringComparison.Ordinal))
            {
                var reorderRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(reorderRequest, "InventoryActivitySummaryReport");
                return LegacyInventoryActivitySummary.Open(id, reorderRequest);
            }

            if (id.StartsWith(LegacyItemReorder.Prefix, StringComparison.Ordinal))
            {
                var reorderRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(reorderRequest, "ItemReorderReport");
                return LegacyItemReorder.Open(id, reorderRequest);
            }

            if (id.StartsWith(LegacyMonthlyTurnover.Prefix, StringComparison.Ordinal))
            {
                var monthlyTurnoverRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(monthlyTurnoverRequest, "MonthlyTurnoverReport");
                return LegacyMonthlyTurnover.Open(id, monthlyTurnoverRequest);
            }

            if (id.StartsWith(LegacyLineDiscount.Prefix, StringComparison.Ordinal))
            {
                var lineDiscountRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(lineDiscountRequest, "LineDiscountReport");
                return LegacyLineDiscount.Open(id, lineDiscountRequest);
            }

            if (id.StartsWith(LegacyTransactionSummaryByCustomer.Prefix, StringComparison.Ordinal))
            {
                var customerSummaryRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(customerSummaryRequest, "TransactionSummaryByCustomerReport");
                return LegacyTransactionSummaryByCustomer.Open(id, customerSummaryRequest);
            }

            if (id.StartsWith(LegacyDailyTurnover.Prefix, StringComparison.Ordinal))
            {
                var dailyTurnoverRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(dailyTurnoverRequest, "DailyTurnoverReport");
                return LegacyDailyTurnover.Open(id, dailyTurnoverRequest);
            }

            if (id.StartsWith(LegacyTransactionSummary.Prefix, StringComparison.Ordinal))
            {
                var transactionSummaryRequest = _httpContextAccessor.HttpContext
                    ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(transactionSummaryRequest, "TransactionSummaryReport");
                return LegacyTransactionSummary.Open(id, transactionSummaryRequest);
            }

            if (id.StartsWith(LegacyExclusiveAfterDiscount.Prefix, StringComparison.Ordinal))
            {
                var exclusiveRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(exclusiveRequest, "ExclusiveAfterDiscountReport");
                return LegacyExclusiveAfterDiscount.Open(id, exclusiveRequest);
            }

            if (id.StartsWith(LegacyTransactionAuditTrail.Prefix, StringComparison.Ordinal))
            {
                var auditTrailRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(auditTrailRequest, "TransactionAuditTrailReport");
                return LegacyTransactionAuditTrail.Open(id, auditTrailRequest);
            }

            if (id.StartsWith(LegacyDayEnd.Prefix, StringComparison.Ordinal))
            {
                var dayEndRequest = _httpContextAccessor.HttpContext ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(dayEndRequest, "DayEndReport");
                return LegacyDayEnd.Open(id, dayEndRequest);
            }

            if (id.StartsWith(LegacyReturnedItems.Prefix, StringComparison.Ordinal))
            {
                var returnedItemsRequest = _httpContextAccessor.HttpContext
                    ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(returnedItemsRequest, "ReturnedItemsReport");
                return LegacyReturnedItems.Open(id, returnedItemsRequest);
            }

            if (id.StartsWith(LegacyPayoutSummary.Prefix, StringComparison.Ordinal))
            {
                var payoutRequest = _httpContextAccessor.HttpContext
                    ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(payoutRequest, "PayoutSummaryReport");
                return LegacyPayoutSummary.Open(id, payoutRequest);
            }

            // Intercept before any legacy fallback: user directories require a validated company session.
            if (string.Equals(id, LegacyUserListing.Identifier, StringComparison.OrdinalIgnoreCase))
            {
                var userRequest = _httpContextAccessor.HttpContext
                    ?? throw new UnauthorizedAccessException("A company session is required.");
                ReportViewerDiagnostics.Track(userRequest, LegacyUserListing.Identifier);
                return LegacyUserListing.Open(userRequest);
            }

            if (_httpContextAccessor.HttpContext is { } request &&
                CompanyAssignedStores.Resolve(request) is { } scope)
            {
                if (id.StartsWith(LegacySupplierListing.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SupplierListingReport");
                    return LegacySupplierListing.Open(id, request, scope);
                }
                if (id.StartsWith(LegacySupplierAge.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SupplierAgeReport");
                    return LegacySupplierAge.Open(id, request, scope);
                }
                if (id.StartsWith(LegacySupplierBalances.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SupplierBalancesReport");
                    return LegacySupplierBalances.Open(id, request, scope);
                }
                if (id.StartsWith(LegacySupplierDetailedLedger.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SupplierDetailedLedgerReport");
                    return LegacySupplierDetailedLedger.Open(id, request, scope);
                }
                if (id.StartsWith(LegacySupplierDocumentAnalysis.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SupplierDocumentAnalysisReport");
                    return LegacySupplierDocumentAnalysis.Open(id, request, scope);
                }
                if (id.StartsWith(LegacyCashupSummary.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CashupSummaryReport");
                    return LegacyCashupSummary.Open(id, request, scope);
                }
                if (id.StartsWith(LegacyTaxReport.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "TaxReport");
                    return LegacyTaxReport.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyGLBalances.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "GLBalancesReport");
                    return LegacyGLBalances.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCashbookDetails.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CashMovementReport");
                    return LegacyCashbookDetails.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyGLDetailedLedger.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "GLDetailedLedgerReport");
                    return LegacyGLDetailedLedger.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerCreditLimit.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerCreditLimitReport");
                    return LegacyCustomerCreditLimit.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerByCategory.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerByCategoryReport");
                    return LegacyCustomerByCategory.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerListing.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerListingReport");
                    return LegacyCustomerListing.Open(id, request, scope);
                }

                if (id.StartsWith(LegacySalesAnalysisCodes.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SalesAnalysisCodesReport");
                    return LegacySalesAnalysisCodes.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerAge.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerAgeReport");
                    return LegacyCustomerAge.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerStatement.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerStatementReport");
                    return LegacyCustomerStatement.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyQuotationSummary.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "QuotationSummaryReport");
                    return LegacyQuotationSummary.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerBalances.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerBalancesReport");
                    return LegacyCustomerBalances.Open(id, request, scope);
                }

                if (id.StartsWith(LegacyCustomerDetailedLedger.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "CustomerDetailedLedgerReport");
                    return LegacyCustomerDetailedLedger.Open(id, request, scope);
                }

                if (id.StartsWith(LegacySalesByCustomer.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SalesByCustomerReport");
                    return LegacySalesByCustomer.Open(id, request, scope);
                }

                if (id.StartsWith(LegacySalesByCashier.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SalesByCashierReport");
                    return LegacySalesByCashier.Open(id, request, scope);
                }

                if (id.StartsWith(LegacySalesBySalesRepGp.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SalesBySalesRepGpReport");
                    return LegacySalesBySalesRepGp.Open(id, request, scope);
                }

                if (id.StartsWith(LegacySalesByCategoryGp.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SalesByCategoryGpReport");
                    return LegacySalesByCategoryGp.Open(id, request, scope);
                }

                if (id.StartsWith(LegacySalesByItem.Prefix, StringComparison.Ordinal))
                {
                    ReportViewerDiagnostics.Track(request, "SalesByItemReport");
                    _logger.LogInformation(
                        "Report {ReportKind} routed to {Provider} for company {CompanyId}. API build {Build}, trace {TraceId}.",
                        "SalesByItemReport", nameof(LegacySalesByItem), scope.Company.Id, Build, request.TraceIdentifier);
                    return LegacySalesByItem.Open(id, request, scope);
                }

                if (id == LegacyInventoryCategoryListing.Identifier)
                    return LegacyInventoryCategoryListing.Open(request, scope);

                if (id.StartsWith(LegacySalesJournals.Prefix, StringComparison.Ordinal))
                    return LegacySalesJournals.Open(id, request, scope);

                if (id == LegacyLedgerListing.CategoryReport)
                    return LegacyLedgerListing.OpenCategory(request, scope);

                if (id.StartsWith(LegacyLedgerListing.Prefix, StringComparison.Ordinal))
                    return LegacyLedgerListing.Open(id, request, scope);

                if (BackOfficeReportProvider.IsCompanyFinancialReport(id))
                    return BackOfficeReportProvider.OpenCompanyFinancialReport(id, request, scope);

                if (id.StartsWith(SupplierInvoiceDocuments.Prefix, StringComparison.Ordinal))
                {
                    try
                    {
                        return SupplierInvoiceDocuments.Open(id, request, scope);
                    }
                    catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or MySqlConnector.MySqlException)
                    {
                        var mysql = error as MySqlConnector.MySqlException;
                        request.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(nameof(CombinedReportProvider))
                            .LogWarning("Supplier invoice report failed for company {CompanyId}. Reason type {ErrorType}, MySQL number {MySqlNumber}, schema diagnostic {SchemaDiagnostic}, trace {TraceId}.",
                                scope.Company.Id, error.GetType().Name, mysql?.Number,
                                mysql is { Number: 1054 or 1146 } ? mysql.Message : null, request.TraceIdentifier);
                        throw;
                    }
                }

                // The other providers still need registered connections and
                // server-side store and report permission checks.
                var document = _printingDocuments.GetReport(id, context);
                if (document is not null) return document;

                ReportViewerDiagnostics.Track(request, "UnregisteredCompanyReport");
                _logger.LogWarning(
                    "No company report provider matched for company {CompanyId}. Sales by Item prefix matched: {SalesByItemPrefixMatched}. API build {Build}, trace {TraceId}.",
                    scope.Company.Id, id.StartsWith(LegacySalesByItem.Prefix, StringComparison.Ordinal), Build, request.TraceIdentifier);
                throw new UnauthorizedAccessException("This report is unavailable in the company viewer.");
            }

            // 1. Customer Analysis Reports
            var customerAnalysisReport =
                _customerAnalysisReports.GetReport(id, context);

            if (customerAnalysisReport != null)
                return customerAnalysisReport;

            // 2. Invoice, Credit Note and other document printing
            var documentReport =
                _printingDocuments.GetReport(id, context);

            if (documentReport != null)
                return documentReport;

            // 3. All existing ERP reports
            return _backOfficeReportProvider.GetReport(id, context);
        }
    }
}
