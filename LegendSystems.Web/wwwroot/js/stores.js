
/* ============================================================
   BACKOFFICE ERP - STORE LOADER
   API: GET ${window.parent.apiUrl('api')}/stores
   TABLE: tblmultistore

   DISPLAY:
   code - alias

   If alias is NULL, empty or whitespace:
   code - description

   AUTOMATIC SELECTION:
   First store returned by API.
   ============================================================ */

(function () {
    "use strict";

    // ========================================================
    // CONFIGURATION
    // ========================================================

    // Use the central configuration from the parent application when this
    // page is hosted in an iframe; otherwise use the current window.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.getApiHeaders !== "function") {
        throw new Error(
            "Central API configuration is unavailable. Ensure api-config.js is loaded before stores.js."
        );
    }

    // apiUrl("api") already includes the /api path.
    const API_BASE_URL = API_HOST.apiUrl("api").replace(/\/+$/, "");
    const STORES_ENDPOINT = `${API_BASE_URL}/stores`;

    const STORE_SELECT_ID = "store";

    // ========================================================
    // HELPERS
    // ========================================================

    function getStoreSelect() {
        return document.getElementById(STORE_SELECT_ID);
    }

    function setStoreMessage(message) {
        const select = getStoreSelect();

        if (!select) {
            console.error(`Dropdown #${STORE_SELECT_ID} was not found.`);
            return;
        }

        select.innerHTML = "";

        const option = document.createElement("option");
        option.value = "";
        option.textContent = message;

        select.appendChild(option);
        select.disabled = true;
    }

    function getDisplayName(store) {
        const alias = String(store.alias ?? "").trim();
        const description = String(store.description ?? "").trim();

        return alias || description || "Unnamed Store";
    }

    function notifyStoreChanged(storeCode, storeName) {
        document.dispatchEvent(
            new CustomEvent("storeChanged", {
                detail: {
                    storeCode: storeCode,
                    storeName: storeName
                }
            })
        );
    }

    // ========================================================
    // LOAD STORES
    // ========================================================

    async function loadStores() {
        const select = getStoreSelect();

        if (!select) {
            console.error(
                `Cannot load stores. HTML element #${STORE_SELECT_ID} was not found.`
            );
            return;
        }

        select.disabled = true;
        select.innerHTML = '<option value="">Loading stores...</option>';

        try {
            const response = await API_HOST.apiFetch(STORES_ENDPOINT, {
                method: "GET",
                headers: API_HOST.getApiHeaders({
                    "Accept": "application/json"
                }),
                cache: "no-store"
            });

            // Authentication errors
            if (response.status === 401) {
                throw new Error(
                    "Authentication failed. Please log in again."
                );
            }

            if (response.status === 403) {
                throw new Error(
                    "You do not have permission to access stores."
                );
            }

            // Other API errors
            if (!response.ok) {
                const responseText = await response.text();

                throw new Error(
                    `API error ${response.status}: ${responseText || response.statusText
                    }`
                );
            }

            const result = await response.json();

            if (!result || result.success !== true) {
                throw new Error(
                    result?.message || "Unable to retrieve stores."
                );
            }

            if (!Array.isArray(result.data)) {
                throw new Error(
                    "Invalid API response. Expected a stores array."
                );
            }

            // Remove Loading stores...
            select.innerHTML = "";

            // Filter out records without a store code
            const stores = result.data.filter(function (store) {
                return String(store.code ?? "").trim() !== "";
            });

            if (stores.length === 0) {
                setStoreMessage("No stores available.");
                return;
            }

            // Populate dropdown
            stores.forEach(function (store) {
                const code = String(store.code ?? "").trim();
                const displayName = getDisplayName(store);

                const option = document.createElement("option");

                // Selected value is the store code
                option.value = code;

                // Visible text: code - alias/description
                option.textContent = `${code} - ${displayName}`;

                // Retain original data
                option.dataset.alias = store.alias ?? "";
                option.dataset.description = store.description ?? "";

                select.appendChild(option);
            });

            // Automatically select the FIRST store
            select.selectedIndex = 0;
            select.disabled = false;

            const firstStore = select.options[0];

            // Trigger normal change event
            select.dispatchEvent(
                new Event("change", { bubbles: true })
            );

            // Notify other modules
            notifyStoreChanged(
                firstStore.value,
                firstStore.textContent
            );

            // TEMPORARY DEBUG: Enable Group dropdown
            const groupSelect = document.getElementById("productGroup");

            if (groupSelect) {
                groupSelect.disabled = false;

                console.log(
                    "Group dropdown enabled. Current options:",
                    groupSelect.options.length
                );
            } else {
                console.error("Group dropdown #productGroup was not found.");
            }

            // Notify scripts that all stores have loaded
            document.dispatchEvent(
                new CustomEvent("storesLoaded", {
                    detail: {
                        stores: stores,
                        selectedStore: firstStore.value
                    }
                })
            );

            console.info(
                `Successfully loaded ${stores.length} stores.`
            );

            console.info(
                "Default selected store:",
                firstStore.textContent
            );

        } catch (error) {
            console.error("Failed to load stores:", error);

            setStoreMessage("Unable to load stores.");

            document.dispatchEvent(
                new CustomEvent("storesLoadError", {
                    detail: {
                        message: error.message
                    }
                })
            );
        }
    }

    // ========================================================
    // STORE SELECTION
    // ========================================================

    function initialiseStoreSelection() {
        const select = getStoreSelect();

        if (!select) {
            return;
        }

        // Prevent duplicate event listeners
        if (select.dataset.storeListenerAttached === "true") {
            return;
        }

        select.dataset.storeListenerAttached = "true";

        select.addEventListener("change", function () {
            const selectedCode = this.value;

            if (!selectedCode) {
                return;
            }

            const selectedOption =
                this.options[this.selectedIndex];

            const selectedName = selectedOption.textContent;

            console.info("Selected store:", selectedCode);

            notifyStoreChanged(
                selectedCode,
                selectedName
            );
        });
    }

    // ========================================================
    // INITIALISE
    // ========================================================

    function initialiseStores() {
        const select = getStoreSelect();

        if (!select) {
            console.error(
                "Store dropdown was not found. Check product.html."
            );
            return;
        }

        initialiseStoreSelection();
        loadStores();
    }

    // ========================================================
    // PUBLIC FUNCTIONS
    // ========================================================

    window.BackOfficeStores = {
        load: loadStores,

        getSelectedStore: function () {
            const select = getStoreSelect();
            return select ? select.value : "";
        },

        getSelectedStoreName: function () {
            const select = getStoreSelect();

            if (!select || select.selectedIndex < 0) {
                return "";
            }

            return select.options[select.selectedIndex].textContent;
        }
    };

    // ========================================================
    // START
    // ========================================================

    if (document.readyState === "loading") {
        document.addEventListener(
            "DOMContentLoaded",
            initialiseStores,
            { once: true }
        );
    } else {
        initialiseStores();
    }

})();
