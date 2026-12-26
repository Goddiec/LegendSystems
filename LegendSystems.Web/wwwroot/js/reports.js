(() => {
    "use strict";

    const params = new URLSearchParams(window.location.search);
    const reportKey = (params.get("report") || "").trim();
    const criteriaToken = (params.get("criteria") || "").trim();
    const printTo = (params.get("printTo") || "").trim().toLowerCase();
    let initialOutputRequested = false;

    const loadingElement = document.getElementById("reportLoading");
    const errorElement = document.getElementById("reportError");
    const viewerElement = document.getElementById("reportViewer");

    function showError(message) {
        if (loadingElement) loadingElement.hidden = true;
        if (errorElement) {
            errorElement.hidden = false;
            errorElement.textContent = message;
        }
        console.error("[BACKOFFICE REPORT VIEWER]", message);
    }

    function handleInvoiceHash() {
        const hash = window.location.hash || "";
        if (!hash.startsWith("#backoffice-invoice?")) return;

        const query = new URLSearchParams(hash.substring("#backoffice-invoice?".length));
        const documentNumber = (query.get("doc") || "").trim();
        const docType = Number(query.get("type"));
        const storeCode = (query.get("store") || "").trim();
        const saleDate = (query.get("date") || "").trim();

        if (!documentNumber || !Number.isInteger(docType) ||
            ![1, 2, 3, 4, 7].includes(docType) || !storeCode || !saleDate) {
            showError("The selected document link is missing its document number, type, store or date.");
            return;
        }

        if (window.parent && window.parent !== window) {
            window.parent.postMessage({
                type: "BACKOFFICE_OPEN_INVOICE_TAB",
                sourceReport: reportKey,
                documentNumber,
                docType,
                storeCode,
                saleDate
            }, window.location.origin);
        }
        // Remove the transient link hash without reloading the current report.
        history.replaceState(null, "", window.location.pathname + window.location.search);
    }

    window.addEventListener("hashchange", handleInvoiceHash);
    handleInvoiceHash();

    if (!reportKey || !/^[A-Za-z0-9][A-Za-z0-9_-]{0,79}$/.test(reportKey)) {
        showError("A valid report was not selected. Return to the Report Library and choose a report.");
        return;
    }

    if (!window.jQuery || !window.ko || !window.DevExpress) {
        showError("The DevExpress viewer libraries did not load. Check wwwroot/lib/reporting and refresh.");
        return;
    }
    if (!viewerElement) {
        showError("The report viewer container (#reportViewer) was not found.");
        return;
    }
    if (!window.API_BASE_URL || typeof window.getApiHeaders !== "function") {
        showError("The BackOffice API configuration did not load. Check js/api-config.js.");
        return;
    }

    const endpoint = new URL(window.apiUrl("DXXRDV"), window.location.href);
    let company;
    try {
        company = new Headers(window.getApiHeaders()).get("X-Company");
    } catch (error) {
        showError(error && error.message ? error.message : "Could not read your BackOffice login session.");
        return;
    }

    function viewerHeaders(url) {
        const target = new URL(url, window.location.href);
        if (target.origin !== endpoint.origin || target.pathname !== endpoint.pathname)
            return null;
        const headers = new Headers(window.getApiHeaders());
        if (!company || headers.get("X-Company") !== company)
            throw new Error("The selected company changed. Reopen the report from the workspace.");
        return headers;
    }

    window.jQuery.ajaxPrefilter((settings, _, request) => {
        try {
            viewerHeaders(settings.url)?.forEach((value, key) => request.setRequestHeader(key, value));
        } catch (error) {
            request.abort();
            showError(error.message);
        }
    });

    // DevExpress 22.1 downloads export results through navigation or a form.
    // Use an authenticated request and present the returned file locally.
    window.backOfficeReportDownload = async (url, fields, printable, printWindow) => {
        try {
            const headers = viewerHeaders(url);
            if (!headers) throw new Error("The report download URL is invalid.");
            const body = fields ? new URLSearchParams(fields) : undefined;
            const response = await fetch(url, {
                method: body ? "POST" : "GET",
                body,
                headers,
                redirect: "error"
            });
            if (!response.ok) throw new Error("The report download failed (HTTP " + response.status + ").");

            const file = await response.blob();
            const blobUrl = URL.createObjectURL(file);
            setTimeout(() => URL.revokeObjectURL(blobUrl), 60000);
            if (printable && printWindow) {
                printWindow.location.replace(blobUrl);
                return true;
            }

            const disposition = response.headers.get("Content-Disposition") || "";
            const filename = /filename="([^"]+)"|filename=([^;]+)/i.exec(disposition);
            const link = document.createElement("a");
            link.href = blobUrl;
            link.download = filename?.[1] || filename?.[2]?.trim() || reportKey;
            document.body.append(link);
            link.click();
            link.remove();
            return true;
        } catch (error) {
            if (printWindow) printWindow.close();
            showError(error.message);
            return false;
        }
    };

    try {
        // The API report provider receives this reportUrl as its report identifier.
        // Trial Balance criteria are URL-safe Base64 JSON supplied by the ERP shell.
        let devExpressReportUrl = reportKey;
        if (reportKey === "TrialBalanceReport" || reportKey === "IncomeStatementReport" ||
            reportKey === "ItemHistoryReport" || reportKey === "InventoryItemListingReport" || reportKey === "InventoryValuationReport" || reportKey === "StockOnHandReport" || reportKey === "InventoryActivitySummaryReport" || reportKey === "ItemReorderReport" || reportKey === "MonthlyTurnoverReport" || reportKey === "LineDiscountReport" || reportKey === "TransactionSummaryByCustomerReport" || reportKey === "DailyTurnoverReport" || reportKey === "TransactionSummaryReport" || reportKey === "ExclusiveAfterDiscountReport" || reportKey === "TransactionAuditTrailReport" || reportKey === "DayEndReport" || reportKey === "ReturnedItemsReport" || reportKey === "PayoutSummaryReport" || reportKey === "BalanceSheetReport" || reportKey === "SupplierListingReport" || reportKey === "SupplierAgeReport" || reportKey === "SupplierBalancesReport" || reportKey === "SupplierDetailedLedgerReport" || reportKey === "SupplierDocumentAnalysisReport" || reportKey === "CashupSummaryReport" || reportKey === "TaxReport" || reportKey === "GLBalancesReport" || reportKey === "CashMovementReport" ||
            reportKey === "InvoiceDocumentsReport" || reportKey === "GLDetailedLedgerReport" || reportKey === "CustomerCreditLimitReport" || reportKey === "CustomerByCategoryReport" || reportKey === "CustomerListingReport" || reportKey === "SalesAnalysisCodesReport" || reportKey === "CustomerAgeReport" || reportKey === "CustomerStatementReport" || reportKey === "QuotationSummaryReport" || reportKey === "CustomerBalancesReport" || reportKey === "CustomerDetailedLedgerReport" || reportKey === "SalesByItemReport" || reportKey === "SalesByCustomerReport" || reportKey === "SalesByCashierReport" || reportKey === "SalesBySalesRepGpReport" || reportKey === "SalesByCategoryGpReport" || reportKey === "SalesJournalsReport" ||
            reportKey === "SupplierInvoiceDocumentsReport" || reportKey === "LedgerAccountListingReport") {
            if (!criteriaToken || !/^[A-Za-z0-9_-]+$/.test(criteriaToken)) {
                showError(reportKey === "TransactionSummaryReport"
                    ? "Transaction Summary filters were not supplied. Close this report and submit the filters again."
                    : reportKey === "ReturnedItemsReport"
                    ? "Returned Items filters were not supplied. Close this report and submit the filters again."
                    : reportKey === "PayoutSummaryReport"
                    ? "Payout Summary filters were not supplied. Close this report and submit the filters again."
                    : reportKey === "LedgerAccountListingReport"
                    ? "Ledger account filters were not supplied. Close this report and submit the filters again."
                    : reportKey === "SalesJournalsReport"
                        ? "Sales Journals filters were not supplied. Close this report and submit the filters again."
                        : reportKey === "SupplierInvoiceDocumentsReport"
                            ? "Supplier invoice filters were not supplied. Close this report and submit the filters again."
                            : reportKey === "TrialBalanceReport"
                                ? "Trial Balance filters were not supplied. Close this report and submit the filters again."
                                : reportKey === "BalanceSheetReport"
                                    ? "Balance Sheet filters were not supplied. Close this report and submit the filters again."
                                    : reportKey === "CashMovementReport"
                                        ? "Cash Movement filters were not supplied. Close this report and submit the filters again."
                                        : reportKey === "InvoiceDocumentsReport"
                                            ? "Customer Documents filters were not supplied. Close this report and submit the filters again."
                                            : reportKey === "SalesBySalesRepGpReport"
                                                ? "Sales rep filters were not supplied. Reopen the report."
                                                : reportKey === "SalesByCategoryGpReport"
                                                ? "Sales by Category GP filters were not supplied. Close this report and submit the filters again."
                                                : reportKey === "SalesByItemReport"
                                                    ? "Sales By Item filters were not supplied. Close this report and submit the filters again."
                                                    : "Income Statement filters were not supplied. Close this report and submit the filters again.");
                return;
            }
            devExpressReportUrl = reportKey + "~" + criteriaToken;
        }

        const viewerOptions = {
            reportUrl: devExpressReportUrl,
            requestOptions: {
                host: window.API_BASE_URL.replace(/\/+$/, "") + "/",
                invokeAction: "DXXRDV"
            },
            callbacks: {
                DocumentReady: function (viewer, event) {
                    if (initialOutputRequested || event.PageCount === 0) return;
                    initialOutputRequested = true;
                    if (printTo === "pdf") viewer.ExportTo("pdf");
                    if (printTo === "printer") viewer.Print();
                },
                BeforeRender: function (s, e) {
                    try {
                        const previewModel = s.GetPreviewModel();
                        if (previewModel && previewModel.reportPreview) {
                            const preview = previewModel.reportPreview;

                            // Open the viewer in Multipage mode by default.
                            // DevExpress 22.1 uses Knockout observables; newer
                            // builds expose these settings as regular properties.
                            if (typeof preview.showMultipagePreview === "function") {
                                preview.showMultipagePreview(true);
                            } else {
                                preview.showMultipagePreview = true;
                            }

                            if (typeof preview.zoom === "function") {
                                preview.zoom(1.5);
                            } else {
                                preview.zoom = 1.5;
                            }
                        }
                    } catch (zoomError) {
                        console.error("[BACKOFFICE REPORT VIEWER] Could not set 150% zoom:", zoomError);
                    }
                    if (loadingElement) loadingElement.hidden = true;
                }
            }
        };

        window.ko.applyBindings({ viewerOptions: viewerOptions }, viewerElement);
    } catch (error) {
        showError("The report viewer could not be initialized. " +
            (error && error.message ? error.message : String(error)));
    }

    window.addEventListener("beforeunload", () => {
        try { window.ko.cleanNode(viewerElement); } catch (_) { }
    });
})();
