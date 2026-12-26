(() => {
    "use strict";

    const modulePage = document.getElementById("modulePage");
    const userDialog = document.getElementById("userListingDialog");
    const userFrame = document.getElementById("userListingDialogFrame");
    const trialDialog = document.getElementById("trialBalanceDialog");
    const trialFrame = document.getElementById("trialBalanceDialogFrame");
    const incomeDialog = document.getElementById("incomeStatementDialog");
    const incomeFrame = document.getElementById("incomeStatementDialogFrame");
    const balanceFrame = document.getElementById("balanceSheetDialogFrame") ||
        document.querySelector('iframe[src*="balance_sheet"]');
    const balanceDialog = document.getElementById("balanceSheetDialog") ||
        balanceFrame?.closest("dialog");
    const cashMovementFrame = document.getElementById("cashMovementDialogFrame") ||
        document.querySelector('iframe[src*="cash_movement"]');
    const cashMovementDialog = document.getElementById("cashMovementDialog") ||
        cashMovementFrame?.closest("dialog");
    const invoiceDocumentsFrame = document.getElementById("customerDocumentsDialogFrame");
    const invoiceDocumentsDialog = document.getElementById("customerDocumentsDialog") ||
        invoiceDocumentsFrame?.closest("dialog");
    const supplierDocumentsFrame = document.getElementById("supplierDocumentDialogFrame");
    const supplierDocumentsDialog = document.getElementById("supplierDocumentDialog");
    const ledgerListingFrame = document.getElementById("ledgerAccountListingDialogFrame");
    const ledgerListingDialog = document.getElementById("ledgerAccountListingDialog");
    const ledgerCategoryFrame = document.getElementById("ledgerCatListingDialogFrame");
    const ledgerCategoryDialog = document.getElementById("ledgerCatListingDialog");
    const inventoryCategoryFrame = document.getElementById("inventoryCategoryListingFrame");
    const inventoryCategoryDialog = document.getElementById("inventoryCategoryListingDialog");
    const salesByItemFrame = document.getElementById("salesByItemDialogFrame");
    const salesByItemDialog = document.getElementById("salesByItemDialog") ||
        salesByItemFrame?.closest("dialog");

    if (!modulePage) {
        console.error("[BackOffice Reports] #modulePage was not found.");
        return;
    }

    let savedWorkspace = null;
    let tabHost = null;
    let tabBar = null;
    let tabContent = null;
    let tabs = [];
    let activeTabId = 0;
    let nextTabId = 1;

    function encodeCriteria(payload) {
        const bytes = new TextEncoder().encode(JSON.stringify(payload));
        let binary = "";
        bytes.forEach(byte => binary += String.fromCharCode(byte));
        return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
    }

    function saveWorkspace() {
        if (savedWorkspace) return;
        savedWorkspace = {
            nodes: document.createDocumentFragment(),
            className: modulePage.className,
            hidden: modulePage.hidden,
            display: modulePage.style.display
        };
        while (modulePage.firstChild) savedWorkspace.nodes.appendChild(modulePage.firstChild);
    }

    function restoreWorkspace() {
        tabs.forEach(tab => {
            tab.frame.src = "about:blank";
            tab.frame.remove();
        });
        tabs = [];
        tabHost?.remove();
        tabHost = tabBar = tabContent = null;
        if (!savedWorkspace) {
            modulePage.replaceChildren();
            modulePage.hidden = true;
            modulePage.classList.remove("report-workspace-host");
            return;
        }
        modulePage.replaceChildren(savedWorkspace.nodes);
        modulePage.className = savedWorkspace.className;
        modulePage.hidden = savedWorkspace.hidden;
        modulePage.style.display = savedWorkspace.display;
        savedWorkspace = null;
        activeTabId = 0;
    }

    function ensureTabHost() {
        if (tabHost) return;
        saveWorkspace();

        tabHost = document.createElement("section");
        tabHost.id = "backOfficeReportTabs";
        tabHost.className = "report-workspace";
        tabBar = document.createElement("div");
        tabBar.setAttribute("role", "tablist");
        tabBar.setAttribute("aria-label", "Open reports");
        tabBar.className = "report-workspace-tabs";
        tabContent = document.createElement("div");
        tabContent.className = "report-workspace-content";
        tabHost.append(tabBar, tabContent);
        modulePage.replaceChildren(tabHost);
        modulePage.classList.add("report-workspace-host");
        modulePage.hidden = false;
        modulePage.style.display = "block";
    }

    function activateTab(tabId) {
        const selected = tabs.find(tab => tab.id === tabId);
        if (!selected) return;
        activeTabId = tabId;
        tabs.forEach(tab => {
            const active = tab.id === tabId;
            tab.frame.hidden = !active;
            tab.button.setAttribute("aria-selected", active ? "true" : "false");
            tab.wrapper.classList.toggle("is-active", active);
        });
    }

    function closeTab(tabId) {
        const index = tabs.findIndex(tab => tab.id === tabId);
        if (index < 0) return;
        const [tab] = tabs.splice(index, 1);
        tab.frame.src = "about:blank";
        tab.frame.remove();
        const restoreFocus = tab.wrapper.contains(document.activeElement);
        tab.wrapper.remove();

        if (!tabs.length) {
            restoreWorkspace();
            return;
        }
        if (activeTabId === tabId) {
            const next = tabs[Math.min(index, tabs.length - 1)];
            activateTab(next.id);
        }
        if (restoreFocus) tabs.find(candidate => candidate.id === activeTabId)?.button.focus();
    }

    function openReport(reportKey, payload, printTo) {
        const supported = [
            "UsersReport", "TrialBalanceReport", "IncomeStatementReport",
            "BalanceSheetReport", "ItemHistoryReport", "InventoryItemListingReport", "InventoryValuationReport", "StockOnHandReport", "InventoryActivitySummaryReport", "ItemReorderReport", "MonthlyTurnoverReport", "LineDiscountReport", "TransactionSummaryByCustomerReport", "DailyTurnoverReport", "TransactionSummaryReport", "ExclusiveAfterDiscountReport", "TransactionAuditTrailReport", "DayEndReport", "ReturnedItemsReport", "PayoutSummaryReport", "SupplierListingReport", "SupplierAgeReport", "SupplierBalancesReport", "SupplierDetailedLedgerReport", "SupplierDocumentAnalysisReport", "CashupSummaryReport", "TaxReport", "GLBalancesReport", "CashMovementReport", "InvoiceDocumentsReport",
            "GLDetailedLedgerReport", "CustomerCreditLimitReport", "CustomerByCategoryReport", "CustomerListingReport", "SalesAnalysisCodesReport", "CustomerAgeReport", "CustomerStatementReport", "QuotationSummaryReport", "CustomerBalancesReport", "CustomerDetailedLedgerReport", "SalesByItemReport", "SalesByCategoryGpReport", "SalesByCustomerReport", "SalesByCashierReport", "SalesBySalesRepGpReport", "SalesJournalsReport", "SupplierInvoiceDocumentsReport", "LedgerAccountListingReport",
            "LedgerCategoryListingReport", "InventoryCategoryListingReport"
        ];
        if (!supported.includes(reportKey)) {
            console.error("[BackOffice Reports] Unsupported report:", reportKey);
            return;
        }

        const url = new URL("/reports.html", window.location.origin);
        url.searchParams.set("report", reportKey);
        url.searchParams.set("printTo", printTo || "screen");

        if ([
            "TrialBalanceReport", "IncomeStatementReport", "BalanceSheetReport",
            "ItemHistoryReport", "InventoryItemListingReport", "InventoryValuationReport", "StockOnHandReport", "InventoryActivitySummaryReport", "ItemReorderReport", "MonthlyTurnoverReport", "LineDiscountReport", "TransactionSummaryByCustomerReport", "DailyTurnoverReport", "TransactionSummaryReport", "ExclusiveAfterDiscountReport", "TransactionAuditTrailReport", "DayEndReport", "ReturnedItemsReport", "PayoutSummaryReport", "SupplierListingReport", "SupplierAgeReport", "SupplierBalancesReport", "SupplierDetailedLedgerReport", "SupplierDocumentAnalysisReport", "CashupSummaryReport", "TaxReport", "GLBalancesReport", "CashMovementReport", "InvoiceDocumentsReport", "GLDetailedLedgerReport", "CustomerCreditLimitReport", "CustomerByCategoryReport", "CustomerListingReport", "SalesAnalysisCodesReport", "CustomerAgeReport", "CustomerStatementReport", "QuotationSummaryReport", "CustomerBalancesReport", "CustomerDetailedLedgerReport", "SalesByItemReport", "SalesByCategoryGpReport", "SalesByCustomerReport", "SalesByCashierReport", "SalesBySalesRepGpReport", "SalesJournalsReport",
            "SupplierInvoiceDocumentsReport", "LedgerAccountListingReport"
        ].includes(reportKey)) {
            if (!payload || typeof payload !== "object") {
                console.error("[BackOffice Reports] Missing criteria for", reportKey);
                return;
            }
            url.searchParams.set("criteria", encodeCriteria(payload));
        }

        ensureTabHost();

        const tabId = nextTabId++;
        const title = reportKey === "InvoiceDocumentsReport"
            ? `Document: ${payload.documentFrom || payload.DocumentFrom || "Invoice"}`
            : reportKey === "UsersReport" ? "User Listing" 
            : reportKey.replace(/Report$/, "").replace(/([a-z])([A-Z])/g, "$1 $2");

        const button = document.createElement("button");
        button.type = "button";
        button.textContent = title;
        button.title = title;
        button.setAttribute("role", "tab");
        button.addEventListener("click", () => activateTab(tabId));
        const close = document.createElement("button");
        close.type = "button";
        close.className = "report-tab-close";
        close.textContent = "×";
        close.title = "Close report";
        close.setAttribute("aria-label", `Close report: ${title}`);
        close.addEventListener("click", () => closeTab(tabId));
        const wrapper = document.createElement("div");
        wrapper.className = "report-workspace-tab";
        wrapper.setAttribute("role", "presentation");
        wrapper.append(button, close);

        const frame = document.createElement("iframe");
        frame.id = `backOfficeReportFrame_${tabId}`;
        button.setAttribute("aria-controls", frame.id);
        frame.title = title;
        frame.src = url.toString();
        frame.setAttribute("allow", "clipboard-read; clipboard-write");
        frame.className = "report-workspace-frame";

        tabBar.appendChild(wrapper);
        tabContent.appendChild(frame);
        tabs.push({ id: tabId, reportKey, title, button, frame, wrapper });
        activateTab(tabId);
    }

    function closeCriteria(dialog, frame) {
        if (dialog?.open) dialog.close();
        if (frame) frame.src = "about:blank";
    }

    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;
        const data = event.data;
        if (!data || typeof data !== "object") return;
        if (data.type === "BACKOFFICE_ITEM_HISTORY") {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/product\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame) return;
            openReport("ItemHistoryReport", { itemCode: data.itemCode, storeCode: data.storeCode, periodNumber: data.periodNumber, drillType: data.drillType }, "screen");
            return;
        }


        if (data.type === "BACKOFFICE_CLOSE_USER_LISTING") {
            if (!userFrame || event.source !== userFrame.contentWindow) return;
            closeCriteria(userDialog, userFrame);
            return;
        }

        if (data.type === "BACKOFFICE_OPEN_REPORT") {
            if (!userFrame || event.source !== userFrame.contentWindow ||
                !userDialog?.open || data.report !== "UsersReport") return;
            const printTo = ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen";
            openReport("UsersReport", null, printTo);
            closeCriteria(userDialog, userFrame);
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "trial-balance") {
            if (!trialFrame || event.source !== trialFrame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(trialDialog, trialFrame);
            openReport("TrialBalanceReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "income-statement") {
            if (!incomeFrame || event.source !== incomeFrame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(incomeDialog, incomeFrame);
            openReport("IncomeStatementReport", payload, "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "balance-sheet") {
            if (!balanceFrame || event.source !== balanceFrame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(balanceDialog, balanceFrame);
            openReport("BalanceSheetReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.report === "inventory-item-listing" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/inv_item_listing\.html$/i.test(new URL(f.src, location.href).pathname));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST") {
                openReport("InventoryItemListingReport", { storeFrom: data.storeFrom, storeTo: data.storeTo, itemFrom: data.itemFrom, itemTo: data.itemTo, priceLevel: data.priceLevel }, ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "inventory-valuation" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/inv_inventoty_valuation\.html$/i.test(new URL(f.src, location.href).pathname));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST") {
                openReport("InventoryValuationReport", { storeFrom: data.storeFrom, storeTo: data.storeTo, itemFrom: data.itemFrom, itemTo: data.itemTo, period: data.period, sortOrder: data.sortOrder, showZeroOnHand: data.showZeroOnHand, useLastCost: data.useLastCost }, ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "inventory-stock-on-hand" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/inv_stock_on_hand\.html$/i.test(new URL(f.src, location.href).pathname));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST") {
                openReport("StockOnHandReport", { storeFrom: data.storeFrom, storeTo: data.storeTo, itemFrom: data.itemFrom, itemTo: data.itemTo, selection: data.selection, range: data.range }, ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "inventory-activity-summary" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/inv_activity_summary\.html$/i.test(new URL(f.src, location.href).pathname));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST") {
                openReport("InventoryActivitySummaryReport", { storeFrom: data.storeFrom, storeTo: data.storeTo, itemFrom: data.itemFrom, itemTo: data.itemTo }, ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "inventory-item-order" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/(?:inv_item_order|inventory_itemOrder)\.html$/i.test(new URL(f.src, location.href).pathname));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST") {
                openReport("ItemReorderReport", { storeFrom: data.storeFrom, storeTo: data.storeTo }, ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "transaction-summary" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f =>
                f.contentWindow === event.source && /\/transaction_summary\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame) return;
            const dialog = frame.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST") {
                openReport("TransactionSummaryReport", {
                    storeFrom: data.storeFrom, storeTo: data.storeTo,
                    dateFrom: data.dateFrom, dateTo: data.dateTo,
                    transactionType: data.transactionType,
                    showGp: data.showGp === true
                }, ["screen", "printer", "pdf"].includes(data.printTo) ? data.printTo : "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "monthly-turnover-listing" &&
            (data.type === "BACKOFFICE_REPORT_PARAMETERS" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/monthly_turnover_listing\.html(?:[?#]|$)/i.test(f.src));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_PARAMETERS") {
                const p = data.parameters || {};
                openReport("MonthlyTurnoverReport", p, p.printTo || "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "line-discount" &&
            (data.type === "BACKOFFICE_REPORT_PARAMETERS" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/line_discount\.html(?:[?#]|$)/i.test(f.src));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_PARAMETERS") {
                const p = data.parameters || {};
                openReport("LineDiscountReport", p, p.printTo || "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "transaction-summary-by-customer" &&
            (data.type === "BACKOFFICE_REPORT_PARAMETERS" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/transaction_summary_by_customer_pos\.html(?:[?#]|$)/i.test(f.src));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_PARAMETERS") {
                const p = data.parameters || {};
                openReport("TransactionSummaryByCustomerReport", p, p.printTo || "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "daily-turnover-listing" &&
            (data.type === "BACKOFFICE_REPORT_PARAMETERS" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/daily_turnover_listing\.html(?:[?#]|$)/i.test(f.src));
            const dialog = frame?.closest("dialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_PARAMETERS") {
                const p = data.parameters || {};
                openReport("DailyTurnoverReport", p, p.printTo || "screen");
            }
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "transaction-audit-trail" && data.type === "BACKOFFICE_REPORT_PARAMETERS") {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/transaction_audit_trial\.html(?:[?#]|$)/i.test(f.src));
            if (!frame || !frame.closest("dialog")?.open) return;
            const p = data.parameters || {};
            openReport("TransactionAuditTrailReport", p, p.printTo || "screen");
            closeCriteria(frame.closest("dialog"), frame);
            return;
        }

        if (data.report === "day-end" && data.type === "BACKOFFICE_REPORT_PARAMETERS") {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/day_end\.html(?:[?#]|$)/i.test(f.src));
            if (!frame) return;
            const dialog = frame.closest("dialog");
            if (!dialog?.open) return;
            const p = data.parameters || {};
            openReport("DayEndReport", {storeFrom:p.storeFrom,storeTo:p.storeTo,dateFrom:p.dateFrom,dateTo:p.dateTo,breakdownPerTill:p.breakdownPerTill === true},p.printTo || "screen");
            closeCriteria(dialog,frame);
            return;
        }

        if (data.report === "exclusive-sales-after-discount" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/exclusive_sale_after_discount(?:_select)?\.html(?:[?#]|$)/i.test(f.src));
            if (!frame || event.source !== frame.contentWindow) return;
            const dialog = frame.closest("dialog") || document.getElementById("exclusiveAfterDiscountDialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST")
                openReport("ExclusiveAfterDiscountReport", {
                    storeFrom: data.storeFrom, storeTo: data.storeTo,
                    dateFrom: data.dateFrom, dateTo: data.dateTo
                }, data.printTo || "screen");
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "returned-items" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = document.getElementById("returnedItemsDialogFrame") ||
                Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/returned_items\.html(?:[?#]|$)/i.test(f.src));
            if (!frame || event.source !== frame.contentWindow) return;
            const dialog = frame.closest("dialog") || document.getElementById("returnedItemsDialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST")
                openReport("ReturnedItemsReport", {
                    storeFrom: data.storeFrom, storeTo: data.storeTo,
                    dateFrom: data.dateFrom, dateTo: data.dateTo
                }, data.printTo || "screen");
            closeCriteria(dialog, frame);
            return;
        }

        if (data.report === "payout-summary" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            const frame = document.getElementById("payoutSummaryDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const dialog = frame.closest("dialog") || document.getElementById("payoutSummaryDialog");
            if (!dialog?.open) return;
            if (data.type === "BACKOFFICE_REPORT_REQUEST")
                openReport("PayoutSummaryReport", {
                    storeFrom: data.storeFrom, storeTo: data.storeTo,
                    dateFrom: data.dateFrom, dateTo: data.dateTo
                }, data.printTo || "screen");
            closeCriteria(dialog, frame);
            return;
        }

        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "supplier-listing") {
            const frame = document.getElementById("supplierListDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const dialog = frame.closest("dialog") || document.getElementById("supplierListDialog");
            if (!dialog?.open) return;
            openReport("SupplierListingReport", data, data.printTo || "screen");
            closeCriteria(dialog, frame);
            return;
        }
        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "supplier-age") {
            const frame = document.getElementById("supplierAgeDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("SupplierAgeReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }
        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "supplier-balances") {
            const frame = document.getElementById("supplierBalancesDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("SupplierBalancesReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }
        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "supplier-detailed-ledger") {
            const frame = document.getElementById("supplierDetailedLedgerDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("SupplierDetailedLedgerReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }
        if (data.type === "BACKOFFICE_SUPPLIER_DOCUMENT_ANALYSIS_SUBMIT") {
            const frame = document.getElementById("supplierDocumentSummaryDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("SupplierDocumentAnalysisReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }

        if (data.type === "BACKOFFICE_CASHUP_SUMMARY_SUBMIT") {
            const frame = document.getElementById("cashupSummaryDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("CashupSummaryReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }

        if (data.type === "BACKOFFICE_TAX_REPORT_SUBMIT") {
            const frame = document.getElementById("taxReportDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("TaxReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }

        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "ledger-account-balances") {
            const frame = document.getElementById("ledgerAccountBalanceDialogFrame");
            if (!frame || event.source !== frame.contentWindow || event.origin !== location.origin) return;
            openReport("GLBalancesReport", data, data.printTo || "screen");
            const dialog = frame.closest("dialog");
            if (dialog?.open) dialog.close();
            return;
        }

        if ((data.type === "report-dialog:submit" || data.type === "report-dialog:cancel") && data.report === "cash-movement") {
            const frame = document.getElementById("cashMovementDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const dialog = document.getElementById("cashMovementDialog") || frame.closest("dialog");
            if (data.type === "report-dialog:cancel") {
                if (dialog?.open) dialog.close();
                return;
            }
            const payload = data.payload || {};
            try {
                openReport("CashMovementReport", payload, payload.printTo || "screen");
                frame.contentWindow.postMessage({type: "BACKOFFICE_CASHBOOK_ACCEPTED"}, location.origin);
                if (dialog?.open) dialog.close();
            } catch (error) {
                console.error("[BackOffice Reports] Cashbook Details:", error);
                frame.contentWindow.postMessage({type: "BACKOFFICE_CASHBOOK_ERROR", message: error.message}, location.origin);
            }
            return;
        }

        const salesJournalDialog = document.getElementById("salesJournalsDialog");
        const salesJournalFrame = document.getElementById("salesJournalsDialogFrame");
        if (data.type === "BACKOFFICE_SALES_JOURNALS_SUBMIT" &&
            salesJournalFrame && event.source === salesJournalFrame.contentWindow) {
            const payload = data.data || {};
            closeCriteria(salesJournalDialog, salesJournalFrame);
            openReport("SalesJournalsReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_GL_DETAILED_LEDGER_SUBMIT") {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/detailed_ledger\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame) { console.warn("[BackOffice Reports] GL ledger selector frame not found."); return; }
            const payload = data.data || {};
            openReport("GLDetailedLedgerReport", payload, payload.printTo || "screen");
            closeCriteria(frame.closest("dialog") || document.getElementById("detailedLedgerDialog"), frame);
            return;
        }

        if (data.type === "BACKOFFICE_CUSTOMER_CREDIT_LIMIT_SUBMIT" || data.type === "BACKOFFICE_CUSTOMER_CREDIT_LIMIT_CLOSE") {
            const frame = document.getElementById("customerCreditLimitDialogFrame");
            if (!frame || frame.contentWindow !== event.source || event.origin !== location.origin) return;
            const payload = data.data || {};
            closeCriteria(document.getElementById("customerCreditLimitDialog"), frame);
            if (data.type.endsWith("_SUBMIT")) openReport("CustomerCreditLimitReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_CUSTOMER_BY_CATEGORY_SUBMIT") {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/customer_listing_by_category\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame || event.origin !== location.origin) return;
            const payload = data.data || {};
            closeCriteria(frame.closest("dialog"), frame);
            openReport("CustomerByCategoryReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_CUSTOMER_LISTING_SUBMIT") {
            const frame = document.getElementById("customerListingDialogFrame");
            if (!frame || frame.contentWindow !== event.source) return;
            const payload = data.data || {};
            closeCriteria(document.getElementById("customerListingDialog"), frame);
            openReport("CustomerListingReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_SALES_ANALYSIS_CODES_SUBMIT") {
            const frame = document.getElementById("salesByItemSalesRepDialogFrame");
            if (!frame || frame.contentWindow !== event.source) return;
            const payload = data.data || {};
            closeCriteria(document.getElementById("salesByItemSalesRepDialog"), frame);
            openReport("SalesAnalysisCodesReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_CUSTOMER_AGE_SUBMIT") {
            const frame = document.getElementById("customerAgeAnalysisDialogFrame");
            if (!frame || frame.contentWindow !== event.source) return;
            const payload = data.data || {};
            closeCriteria(document.getElementById("customerAgeAnalysisDialog"), frame);
            openReport("CustomerAgeReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_CUSTOMER_STATEMENT_SUBMIT") {
            const frame = Array.from(document.querySelectorAll('iframe')).find(f => f.contentWindow === event.source && /\/customer_monthly_statement\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame) return;
            const payload = data.data || {};
            closeCriteria(frame.closest("dialog"), frame);
            openReport("CustomerStatementReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_QUOTATION_SUMMARY_SUBMIT") {
            const frame = Array.from(document.querySelectorAll('iframe')).find(f => f.contentWindow === event.source && /\/quotation_summary\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame) return;
            const payload = data.data || {};
            closeCriteria(frame.closest("dialog"), frame);
            openReport("QuotationSummaryReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_CUSTOMER_BALANCE_SUBMIT") {
            const frame = document.getElementById("customerBalanceDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const payload = data.data || {};
            closeCriteria(frame.closest("dialog"), frame);
            openReport("CustomerBalancesReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_DETAILED_LEDGER_BY_CUSTOMER_SUBMIT") {
            const frame = document.getElementById("detailedLedgerByCustomerDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const payload = data.data || {};
            closeCriteria(frame.closest("dialog"), frame);
            openReport("CustomerDetailedLedgerReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "sales-by-customer") {
            const frame = Array.from(document.querySelectorAll("iframe")).find(f => f.contentWindow === event.source && /\/sales_by_customer\.html$/i.test(new URL(f.src, location.href).pathname));
            if (!frame) return;
            const payload = data.payload || {};
            closeCriteria(frame.closest("dialog"), frame);
            openReport("SalesByCustomerReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "sales-by-cashier") {
            const frame = document.getElementById("salesByCashierDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(document.getElementById("salesByCashierDialog") || frame.closest("dialog"), frame);
            openReport("SalesByCashierReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "sales-by-sales-rep") {
            const frame = document.getElementById("salesBySalesRepDialogFrame");
            if (!frame || event.source !== frame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(document.getElementById("salesBySalesRepDialog") || frame.closest("dialog"), frame);
            openReport("SalesBySalesRepGpReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "sales-by-category-gp") {
            const frame = document.getElementById("salesByCategoryGPDialogFrame");
            const dialog = document.getElementById("salesByCategoryGPDialog") || frame?.closest("dialog");
            if (!frame || event.source !== frame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(dialog, frame);
            openReport("SalesByCategoryGpReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_SALES_BY_ITEM_SUBMIT") {
            if (!salesByItemFrame || event.source !== salesByItemFrame.contentWindow) return;
            const payload = data.data || {};
            closeCriteria(salesByItemDialog, salesByItemFrame);
            openReport("SalesByItemReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "report-dialog:submit" && data.report === "invoice-documents") {
            if (!invoiceDocumentsFrame || event.source !== invoiceDocumentsFrame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(invoiceDocumentsDialog, invoiceDocumentsFrame);
            openReport("InvoiceDocumentsReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "supplier-documents") {
            if (!supplierDocumentsFrame || event.source !== supplierDocumentsFrame.contentWindow) return;
            closeCriteria(supplierDocumentsDialog, supplierDocumentsFrame);
            openReport("SupplierInvoiceDocumentsReport", data, data.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "account-listing") {
            if (!ledgerListingFrame || event.source !== ledgerListingFrame.contentWindow) return;
            closeCriteria(ledgerListingDialog, ledgerListingFrame);
            openReport("LedgerAccountListingReport", data, data.printTo);
            return;
        }

        if (data.type === "BACKOFFICE_REPORT_REQUEST" && data.report === "ledger-category-list") {
            if (!ledgerCategoryFrame || event.source !== ledgerCategoryFrame.contentWindow) return;
            closeCriteria(ledgerCategoryDialog, ledgerCategoryFrame);
            openReport("LedgerCategoryListingReport", null, data.printTo);
            return;
        }

        if (data.report === "inventory-category-list" &&
            (data.type === "BACKOFFICE_REPORT_REQUEST" || data.type === "BACKOFFICE_REPORT_CANCEL")) {
            if (!inventoryCategoryFrame || event.source !== inventoryCategoryFrame.contentWindow) return;
            closeCriteria(inventoryCategoryDialog, inventoryCategoryFrame);
            if (data.type === "BACKOFFICE_REPORT_REQUEST") openReport("InventoryCategoryListingReport", null, data.printTo);
            return;
        }

        if (data.type === "BACKOFFICE_OPEN_INVOICE_TAB") {
            const sourceTab = tabs.find(tab => tab.frame.contentWindow === event.source);
            if (!sourceTab) return;

            const payload = {
                docType: Number(data.docType),
                storeFrom: String(data.storeCode || ""),
                storeTo: String(data.storeCode || ""),
                customerFrom: "",
                customerTo: "ZZZZZZZZZZZZZZZZZZZZ",
                documentFrom: String(data.documentNumber || ""),
                documentTo: String(data.documentNumber || ""),
                startDate: String(data.saleDate || "").substring(0, 10),
                endDate: String(data.saleDate || "").substring(0, 10),
                printTo: "screen"
            };

            if (!payload.documentFrom || !payload.storeFrom || !payload.startDate) return;
            openReport("InvoiceDocumentsReport", payload, "screen");
            return;
        }

        if (data.type === "BACKOFFICE_CLOSE_REPORT") {
            const sourceTab = tabs.find(tab => tab.frame.contentWindow === event.source);
            if (!sourceTab) return;
            closeTab(sourceTab.id);
        }
    });

    console.info("[BackOffice Reports] Tabbed workspace integration loaded.");
})();
