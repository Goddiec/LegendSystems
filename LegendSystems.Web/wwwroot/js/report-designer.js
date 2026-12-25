(() => {
    "use strict";

    const designerElement = document.getElementById("reportDesigner");
    const loadingElement = document.getElementById("designerLoading");
    const errorElement = document.getElementById("designerError");
    const closeButton = document.getElementById("closeDesigner");

    function showError(message) {
        if (loadingElement) loadingElement.hidden = true;
        if (errorElement) {
            errorElement.hidden = false;
            errorElement.textContent = message;
        }
        console.error("[REPORT DESIGNER]", message);
    }

    function getParentValue(name) {
        try {
            if (window.parent && window.parent !== window && typeof window.parent[name] !== "undefined") {
                return window.parent[name];
            }
        } catch (error) {
            console.warn("Could not read ERP parent context:", error);
        }
        return undefined;
    }

    function getApiBaseUrl() {
        const parentApiUrl = getParentValue("apiUrl");
        if (typeof parentApiUrl === "function") {
            return parentApiUrl("api").replace(/\/api\/?$/i, "") + "/";
        }

        const configuredBase = getParentValue("API_BASE_URL") || window.API_BASE_URL;
        if (configuredBase) return String(configuredBase).replace(/\/+$/, "") + "/";

        throw new Error("The BackOffice API URL is unavailable. Open the designer from the ERP menu.");
    }

    function getRequestHeaders() {
        const parentHeaders = getParentValue("getApiHeaders");
        if (typeof parentHeaders === "function") {
            return parentHeaders();
        }

        const token = window.getBackOfficeSessionToken();
        const company = sessionStorage.getItem("legend_systems_company_database") ||
            localStorage.getItem("legend_systems_company_database");

        if (!token) throw new Error("Your BackOffice session has expired. Sign in again.");
        if (!company || !/^[A-Za-z0-9_]+$/.test(company)) {
            throw new Error("Select a company in BackOffice before opening the Report Designer.");
        }

        return {
            Authorization: "Bearer " + token,
            "X-Company": company
        };
    }

    function closeDesigner() {
        try {
            if (window.parent && window.parent !== window) {
                window.parent.history.back();
                return;
            }
        } catch (error) {
            console.warn("Could not return to the ERP page:", error);
        }
        window.location.href = "index.html";
    }

    if (closeButton) closeButton.addEventListener("click", closeDesigner);

    if (!designerElement) {
        showError("The Report Designer container was not found.");
        return;
    }

    if (!window.jQuery || !window.ko || !window.DevExpress) {
        showError("DevExpress libraries are missing. Install the matching 22.1.15 client packages and copy their files into wwwroot/lib.");
        return;
    }

    try {
        const headers = getRequestHeaders();
        const host = getApiBaseUrl();
        const requestedReport = new URLSearchParams(window.location.search).get("report") || "NewReport";

        // DevExpress uses jQuery AJAX for designer, query-builder and preview requests.
        // Supply both JWT authentication and the selected company database.
        window.jQuery.ajaxSetup({ headers });

        const designerOptions = {
            reportUrl: requestedReport,
            requestOptions: {
                host,
                getDesignerModelAction: "DXXRD/GetDesignerModel"
            },
            callbacks: {
                BeforeRender: function () {
                    if (loadingElement) loadingElement.hidden = true;
                }
            },
            designerModelSettings: {
                wizardSettings: {
                    useFullscreenWizard: false
                }
            }
        };

        window.ko.applyBindings(designerOptions, designerElement);
    } catch (error) {
        showError(error && error.message ? error.message : String(error));
    }

    window.addEventListener("beforeunload", () => {
        try {
            window.ko.cleanNode(designerElement);
        } catch (_) {
            // The page may be closing before Knockout finishes initialization.
        }
    });
})();
