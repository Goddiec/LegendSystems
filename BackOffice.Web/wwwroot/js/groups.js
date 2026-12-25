
document.addEventListener("DOMContentLoaded", function () {

    // Use the central API configuration and selected-company headers
    // provided by api-config.js in the parent BackOffice page.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function") {
        throw new Error(
            "Central API configuration was not found. Ensure api-config.js is loaded before groups.js."
        );
    }

    const API_BASE_URL = String(API_HOST.apiUrl("api"))
        .replace(/\/+$/, "")
        .replace(/\/api$/i, "");
    const GROUPS_API_URL = `${API_BASE_URL}/api/groups`;

    const storeSelect = document.getElementById("store");
    const groupSelect = document.getElementById("productGroup");

    let currentRequest = null;

    if (!storeSelect || !groupSelect) {
        console.error("Groups.js: Store or Product Group dropdown was not found.");
        return;
    }

    // --------------------------------------------------
    // Get selected store code
    // Supports:
    // value = "001"
    // text  = "001 - BitDenver"
    // --------------------------------------------------
    function getSelectedStoreCode() {

        const selectedValue = (storeSelect.value || "").trim();

        if (!selectedValue) {
            return "";
        }

        // Prefer the selected option's value when it is a
        // three-character store code.
        if (/^\d{3}$/.test(selectedValue)) {
            return selectedValue;
        }

        // Otherwise extract the code from the option text.
        const selectedOption =
            storeSelect.options[storeSelect.selectedIndex];

        if (selectedOption) {

            const selectedText = selectedOption.text.trim();

            const match = selectedText.match(/^([A-Za-z0-9]{3})/);

            if (match) {
                return match[1];
            }
        }

        // Fallback to the first three characters.
        return selectedValue.substring(0, 3);
    }

    // --------------------------------------------------
    // Reset group dropdown
    // --------------------------------------------------
    function resetGroups(message) {

        groupSelect.innerHTML = "";

        const option = document.createElement("option");
        option.value = "";
        option.textContent = message;

        groupSelect.appendChild(option);
        groupSelect.disabled = true;
    }

    // --------------------------------------------------
    // Load product groups for selected store
    // --------------------------------------------------
    async function loadProductGroups(storeCode) {

        if (!storeCode) {
            resetGroups("Select store first");
            return;
        }

        // Cancel previous request if the store changes
        if (currentRequest) {
            currentRequest.abort();
        }

        currentRequest = new AbortController();

        const signal = currentRequest.signal;

        resetGroups("Loading groups...");

        try {

            if (typeof API_HOST.getApiHeaders !== "function") {
                throw new Error(
                    "Central API headers function was not found. Ensure api-config.js is loaded before groups.js."
                );
            }

            const url =
                `${GROUPS_API_URL}?store=${encodeURIComponent(storeCode)}`;

            console.log("Loading product groups:", url);

            // Includes both Authorization and the selected company's X-Company header.
            const response = await API_HOST.apiFetch(url, {
                method: "GET",
                headers: API_HOST.getApiHeaders(),
                cache: "no-store",
                signal: signal
            });

            if (response.status === 401 || response.status === 403) {
                resetGroups("Authentication failed");
                console.error("Groups.js: API authentication failed.");
                return;
            }

            if (!response.ok) {
                throw new Error(
                    `API request failed: ${response.status} ${response.statusText}`
                );
            }

            const result = await response.json();

            if (result.success !== true || !Array.isArray(result.data)) {
                throw new Error("Invalid groups API response.");
            }

            // Ignore results if the user has selected another store
            if (getSelectedStoreCode() !== storeCode) {
                return;
            }

            groupSelect.innerHTML = "";

            if (result.data.length === 0) {

                const option = document.createElement("option");
                option.value = "";
                option.textContent = "No groups found";

                groupSelect.appendChild(option);
                groupSelect.disabled = true;

                console.log("No product groups found for store:", storeCode);
                return;
            }

            // Populate groups
            result.data.forEach(function (group) {

                const code = group.code ?? group.Code ?? "";
                const description =
                    group.description ?? group.Description ?? "";

                if (!code) {
                    return;
                }

                const option = document.createElement("option");

                option.value = code;
                option.textContent = description
                    ? `${code} - ${description}`
                    : code;

                groupSelect.appendChild(option);
            });

            if (groupSelect.options.length > 0) {
                groupSelect.disabled = false;
                groupSelect.selectedIndex = 0;
            } else {
                resetGroups("No valid groups found");
            }

            console.log(
                `Loaded ${groupSelect.options.length} product groups for store ${storeCode}.`
            );

            groupSelect.dispatchEvent(new Event("productGroupChanged"));

        }
        catch (error) {

            if (error.name === "AbortError") {
                return;
            }

            console.error("Groups.js error:", error);

            resetGroups("Error loading groups");
        }
        finally {

            currentRequest = null;
        }
    }

    // --------------------------------------------------
    // Store selection committed
    // --------------------------------------------------
    storeSelect.addEventListener("change", function () {

        const storeCode = getSelectedStoreCode();

        console.log("Committed store selection:", storeCode);

        if (!storeCode) {
            resetGroups("Select store first");
            return;
        }

        loadProductGroups(storeCode);
    });

    // --------------------------------------------------
    // Initial state
    // --------------------------------------------------
    resetGroups("Select store first");

    // If stores.js has already loaded and selected a store,
    // load its groups immediately.
    const initialStoreCode = getSelectedStoreCode();

    if (initialStoreCode) {
        loadProductGroups(initialStoreCode);
    }

    // --------------------------------------------------
    // Public functions
    // --------------------------------------------------
    window.BackOfficeGroups = {
        load: function () {
            const storeCode = getSelectedStoreCode();

            if (storeCode) {
                loadProductGroups(storeCode);
            }
        },

        getSelectedGroup: function () {
            return groupSelect.value;
        },

        getSelectedStore: function () {
            return getSelectedStoreCode();
        }
    };

});
