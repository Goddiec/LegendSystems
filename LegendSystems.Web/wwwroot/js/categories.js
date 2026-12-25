/* ============================================================
   BACKOFFICE ERP - INVENTORY CATEGORY LOADER

   All four category dropdowns load independently.
   No category is filtered by another category.

   API:
       GET /api/categories/main
       GET /api/categories/sub
       GET /api/categories/last
       GET /api/categories/fourth

   HTML ELEMENTS:
       comboCatMain
       comboCatSub
       comboCatLast
       comboCatFourth
   ============================================================ */

(function () {
    "use strict";

    // Central API URL is managed by index.html.
    const API_BASE = (() => {
        const host = window.parent && window.parent !== window
            ? window.parent
            : window;

        if (typeof host.apiUrl === "function") {
            return String(host.apiUrl("api")).replace(/\/+$/, "");
        }

        const configured = host.API_BASE_URL
            || host.BackOfficeAuth?.apiBaseUrl
            || host.BackOfficeConfig?.apiBaseUrl
            || host.API_BASE;

        if (configured) {
            const base = String(configured).trim().replace(/\/+$/, "");
            return /\/api$/i.test(base) ? base : base + "/api";
        }

        if (typeof window.apiUrl === "function") {
            return String(window.apiUrl("api")).replace(/\/+$/, "");
        }

        throw new Error(
            "Central API configuration was not found. Open this page through index.html."
        );
    })();

    const API_URL = `${API_BASE}/categories`;

    // Use the central authentication/company header helper from index.html.
    // This ensures every category request includes the selected company database
    // in the X-Company header.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    function getApiHeaders(extraHeaders = {}) {
        if (typeof API_HOST.getApiHeaders !== "function") {
            throw new Error(
                "Central API headers helper was not found. Ensure api-config.js is loaded before categories.js."
            );
        }

        return API_HOST.getApiHeaders(extraHeaders);
    }

    const SELECTS = {
        main: "comboCatMain",
        sub: "comboCatSub",
        last: "comboCatLast",
        fourth: "comboCatFourth"
    };

    function getSelect(key) {
        return document.getElementById(SELECTS[key]);
    }

    const savedCodes = new WeakMap();
    const requests = new WeakMap();

    function showSavedCode(select, code) {
        select.querySelector("option[data-saved-category]")?.remove();
        if (code && !Array.from(select.options).some(option => option.value === code)) {
            const option = document.createElement("option");
            option.value = code;
            option.textContent = code + " - Saved category (unavailable)";
            option.dataset.savedCategory = "true";
            option.disabled = true;
            select.appendChild(option);
        }
        select.value = code;
    }

    function setSaved(key, value) {
        const select = getSelect(key);
        if (!select) return;
        const code = String(value ?? "").trim();
        savedCodes.set(select, code);
        showSavedCode(select, code);
    }

    function valueForSave(key) {
        const select = getSelect(key);
        if (!select || select.disabled) return null;
        const saved = savedCodes.get(select) ?? "";
        if (select.value === saved) return null;

        const option = select.selectedOptions[0];
        if (!option || option.disabled || option.dataset.savedCategory) {
            throw new Error("Select an available category before saving.");
        }
        return option.value;
    }

    function populateSelect(select, records, placeholder) {
        if (!select) return;

        const previousValue = String(select.value || "").trim();
        select.innerHTML = "";

        const placeholderOption = document.createElement("option");
        placeholderOption.value = "";
        placeholderOption.textContent = placeholder;
        select.appendChild(placeholderOption);

        (Array.isArray(records) ? records : []).forEach(record => {
            const code = String(record.code ?? "").trim();
            const description = String(record.description ?? "").trim();
            if (!code) return;

            const option = document.createElement("option");
            option.value = code;
            option.textContent = `${code} - ${description || "Unnamed category"}`;
            option.dataset.description = description;
            select.appendChild(option);
        });

        select.disabled = false;

        showSavedCode(select, previousValue || savedCodes.get(select) || "");
    }

    async function apiGet(endpoint) {
        const response = await API_HOST.apiFetch(`${API_URL}${endpoint}`, {
            method: "GET",
            headers: getApiHeaders(),
            cache: "no-store"
        });

        if (response.status === 401) throw new Error("Authentication failed. Please log in again.");
        if (response.status === 403) throw new Error("You do not have permission to access categories.");
        if (!response.ok) {
            const errorText = await response.text();
            throw new Error(`API error ${response.status}: ${errorText || response.statusText}`);
        }

        const result = await response.json();
        if (!result || result.success !== true || !Array.isArray(result.data)) {
            throw new Error(result?.message || "Invalid category API response.");
        }
        return result.data;
    }

    async function loadCategory(key, endpoint, label) {
        const select = getSelect(key);
        if (!select) return;

        const request = {};
        requests.set(select, request);
        select.innerHTML = `<option value="">Loading ${label.toLowerCase()}...</option>`;
        showSavedCode(select, savedCodes.get(select) || "");
        select.disabled = true;

        try {
            const records = await apiGet(endpoint);
            if (requests.get(select) !== request) return;
            populateSelect(select, records, `Select ${label.toLowerCase()}`);
            document.dispatchEvent(new CustomEvent(`${key}CategoriesLoaded`, {
                detail: { categories: records }
            }));
            console.info(`Loaded ${records.length} ${label.toLowerCase()}.`);
        } catch (error) {
            if (requests.get(select) !== request) return;
            console.error(`Failed to load ${label.toLowerCase()}:`, error);
            select.innerHTML = `<option value="">Unable to load ${label.toLowerCase()}</option>`;
            select.disabled = true;
            showSavedCode(select, savedCodes.get(select) || "");
            document.dispatchEvent(new CustomEvent("categoriesLoadError", {
                detail: { category: key, message: error.message }
            }));
        }
    }

    function loadMainCategories() {
        return loadCategory("main", "/main", "Main categories");
    }

    function loadSubCategories() {
        return loadCategory("sub", "/sub", "Second categories");
    }

    function loadLastCategories() {
        return loadCategory("last", "/last", "Third categories");
    }

    function loadFourthCategories() {
        return loadCategory("fourth", "/fourth", "Fourth categories");
    }

    function initialiseCategories() {
        // Each dropdown loads its complete list independently.
        loadMainCategories();
        loadSubCategories();
        loadLastCategories();
        loadFourthCategories();
    }

    window.BackOfficeCategories = {
        setSaved,
        valueForSave,
        load: loadMainCategories,
        loadSub: loadSubCategories,
        loadLast: loadLastCategories,
        loadFourth: loadFourthCategories,
        getMainCode: () => getSelect("main")?.value || "",
        getSubCode: () => getSelect("sub")?.value || "",
        getLastCode: () => getSelect("last")?.value || "",
        getFourthCode: () => getSelect("fourth")?.value || ""
    };

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initialiseCategories, { once: true });
    } else {
        initialiseCategories();
    }
})();
