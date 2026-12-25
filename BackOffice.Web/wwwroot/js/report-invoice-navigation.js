(() => {
    "use strict";

    document.addEventListener("click", event => {
        const anchor = event.target && event.target.closest
            ? event.target.closest('a[href^="backoffice-invoice://open"]')
            : null;

        if (!anchor) return;

        event.preventDefault();
        event.stopPropagation();

        let link;
        try {
            link = new URL(anchor.getAttribute("href"));
        } catch {
            console.error("[BackOffice Invoice] Invalid invoice link.");
            return;
        }

        const documentNumber = (link.searchParams.get("doc") || "").trim();
        const documentType = Number(link.searchParams.get("type"));
        const store = (link.searchParams.get("store") || "").trim();
        const saleDate = (link.searchParams.get("date") || "").trim();

        if (!documentNumber || !Number.isInteger(documentType) || !store || !saleDate) {
            console.error("[BackOffice Invoice] The report link is missing document details.");
            return;
        }

        if (window.parent && window.parent !== window) {
            window.parent.postMessage({
                type: "BACKOFFICE_OPEN_INVOICE",
                documentNumber,
                documentType,
                store,
                saleDate
            }, window.location.origin);
        }
    }, true);
})();