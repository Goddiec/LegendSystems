/* ============================================================
   BACKOFFICE ERP - PRODUCT STORE LINKING
   Loads store-link status through GET /api/productlinking/linkstore-list
   and links the current item through POST /api/productlinking/store-item-save.
   ============================================================ */
(() => {
    "use strict";

    const $ = id => document.getElementById(id);

    const API_HOST = (() => {
        try {
            return window.parent && window.parent !== window
                ? window.parent
                : window;
        } catch {
            return window;
        }
    })();

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.getApiHeaders !== "function") {
        throw new Error(
            "Central API configuration is unavailable. Ensure api-config.js is loaded before this page."
        );
    }

    function getApiBase() {
        return API_HOST.apiUrl("api").replace(/\/+$/, "");
    }

    function requestHeaders(json = false) {
        return API_HOST.getApiHeaders(
            json ? { "Content-Type": "application/json" } : {}
        );
    }

    async function readResponse(response, label) {
        const raw = await response.text();
        let data = {};

        try {
            data = raw ? JSON.parse(raw) : {};
        } catch {
            throw new Error(
                `${label} returned an invalid response (HTTP ${response.status}).`
            );
        }

        if (response.status === 401) {
            throw new Error("Your session has expired. Please sign in again.");
        }

        if (response.status === 403) {
            throw new Error("You do not have permission to link products to stores.");
        }

        if (!response.ok || data.success === false) {
            throw new Error(
                data.message || data.title || `${label} failed (HTTP ${response.status}).`
            );
        }

        return data;
    }

    function setStatus(message, error = false) {
        const el = $("productLinkMessage") || $("productLinkStatus");
        if (el) {
            el.textContent = message;
            el.style.color = error ? "#c74755" : "";
        }
    }

    function currentItemCode() {
        return $("itemCode")?.value?.trim() || "";
    }

    function selectedCodes(modal) {
        return [...modal.querySelectorAll(".product-link-store:checked")]
            .map(input => input.value);
    }

    function updateSelectedCount(modal) {
        const count = selectedCodes(modal).length;
        const countEl = $("productLinkSelectedCount");
        if (countEl) countEl.textContent = `${count} selected`;
    }

    function renderStores(modal, stores) {
        const tbody = $("productLinkStoreRows");

        if (!tbody) {
            setStatus("The store linking table is missing from product.html.", true);
            return;
        }

        tbody.replaceChildren();

        const total = $("productLinkTotal");
        if (total) total.textContent = `${stores.length.toLocaleString()} stores`;

        if (!stores.length) {
            const tr = document.createElement("tr");
            const td = document.createElement("td");
            td.colSpan = 3;
            td.className = "product-link-empty";
            td.textContent = "No stores were returned by the Stores API.";
            tr.appendChild(td);
            tbody.appendChild(tr);
            updateSelectedCount(modal);
            return;
        }

        stores.forEach(store => {
            const code = String(store.storeCode ?? store.StoreCode ?? "").trim();
            const description = String(
                store.storeDescription ?? store.StoreDescription ?? ""
            ).trim();

            const hasItemValue = store.hasItem ?? store.HasItem ?? false;
            const hasItem =
                hasItemValue === true ||
                hasItemValue === 1 ||
                hasItemValue === "1";

            if (!code) return;

            const tr = document.createElement("tr");

            const codeCell = document.createElement("td");
            codeCell.textContent = code;

            const descriptionCell = document.createElement("td");
            descriptionCell.textContent = description;

            const selectCell = document.createElement("td");
            selectCell.className = "select-cell";

            const checkbox = document.createElement("input");
            checkbox.type = "checkbox";
            checkbox.className = "product-link-store";
            checkbox.value = code;
            checkbox.checked = hasItem;
            checkbox.setAttribute(
                "aria-label",
                `Link item to ${code} ${description}`
            );
            checkbox.addEventListener("change", () => updateSelectedCount(modal));

            selectCell.appendChild(checkbox);
            tr.append(codeCell, descriptionCell, selectCell);
            tbody.appendChild(tr);
        });

        updateSelectedCount(modal);
    }

    function filterStores(modal) {
        const term = ($("productLinkSearch")?.value || "").trim().toLowerCase();

        modal.querySelectorAll("#productLinkStoreRows tr").forEach(row => {
            row.hidden = !row.textContent.toLowerCase().includes(term);
        });
    }

    async function apiPost(url, payload, label) {
        let response;

        try {
            response = await API_HOST.apiFetch(url, {
                method: "POST",
                headers: requestHeaders(true),
                cache: "no-store",
                body: JSON.stringify(payload)
            });
        } catch (error) {
            const pageOrigin = window.location.origin || "unknown origin";
            throw new Error(
                `Could not reach the Legend Systems API. API: ${url}. ` +
                `App origin: ${pageOrigin}. ` +
                "Confirm LegendSystems.API is running, the HTTPS certificate is trusted, " +
                "and the API CORS policy allows this localhost/Electron origin. " +
                `Browser detail: ${error?.message || "Network request failed."}`
            );
        }

        return readResponse(response, label);
    }

    function initialise() {
        const modal = $("productLinkModal");

        // Do not stop the whole script when this page has not rendered the modal yet.
        if (!modal) {
            console.error("Product Store Linking: #productLinkModal was not found.");
            return;
        }

        let stores = [];
        let busy = false;
        const apiBase = getApiBase();

        function setBusy(value) {
            busy = value;

            [
                "productLinkSelectAll",
                "productLinkSelectNone",
                "productLinkSave",
                "productLinkCancel",
                "productLinkX"
            ].forEach(id => {
                const button = $(id);
                if (button) button.disabled = value;
            });
        }

        async function loadStores() {
            const itemCode = currentItemCode();

            if (!itemCode) {
                throw new Error("No product is currently selected.");
            }

            setStatus("Loading store linking status...");

            const rows = $("productLinkStoreRows");
            if (!rows) {
                throw new Error("The store linking table is missing from product.html.");
            }

            rows.innerHTML =
                '<tr><td colspan="3" class="product-link-empty">Loading stores...</td></tr>';

            const headers = requestHeaders(true);
            if (!headers.Authorization || !headers["X-Company"]) {
                throw new Error(
                    "Your session or selected company is missing. Please sign in again and select a company."
                );
            }

            const query = new URLSearchParams({ itemCode });
            const response = await API_HOST.apiFetch(apiBase + "/productlinking/linkstore-list?" + query);
            const result = await response.json();
            if (!response.ok || result.success === false)
                throw new Error(result.message || "Could not load store linking status.");

            stores = Array.isArray(result) ? result :
                Array.isArray(result.data) ? result.data :
                    Array.isArray(result.stores) ? result.stores :
                        Array.isArray(result.items) ? result.items : [];

            renderStores(modal, stores);
            filterStores(modal);

            const linked = stores.filter(store => {
                const value = store.hasItem ?? store.HasItem ?? false;
                return value === true || value === 1 || value === "1";
            }).length;

            setStatus(`${stores.length} stores loaded. ${linked} already linked to this item.`);
        }

        function openModal() {
            const itemCode = currentItemCode();

            if (!itemCode) {
                alert("Please load or save a product before linking it to stores.");
                return;
            }

            const itemCodeEl = $("productLinkItemCode");
            if (itemCodeEl) itemCodeEl.textContent = itemCode;

            const search = $("productLinkSearch");
            if (search) search.value = "";

            modal.hidden = false;
            document.body.style.overflow = "hidden";

            loadStores().catch(error => {
                console.error("Product store-link list failed:", error);
                setStatus(error.message, true);
            });

            $("productLinkCancel")?.focus();
        }

        function closeModal() {
            if (busy) return;
            modal.hidden = true;
            document.body.style.overflow = "";
        }

        async function linkStores() {
            const itemCode = currentItemCode();
            const storeCodes = selectedCodes(modal);

            if (!itemCode) {
                setStatus("No product is currently selected.", true);
                return;
            }

            if (!storeCodes.length) {
                setStatus("Select at least one store.", true);
                return;
            }

            setBusy(true);
            setStatus("Linking item to selected stores...");

            try {
                const result = await apiPost(
                    `${apiBase}/productlinking/store-item-save`,
                    { itemCode, storeCodes },
                    "Product linking"
                );

                const inserted = Number(result.inserted ?? 0);
                const skipped = Number(result.skipped ?? 0);

                setStatus(`Completed: ${inserted} linked, ${skipped} already existed.`);
                closeModal();
            } catch (error) {
                console.error("Product store-link save failed:", error);
                setStatus(error.message, true);
                alert(error.message);
            } finally {
                setBusy(false);
            }
        }

        document.querySelector("[data-product-link-open]")?.addEventListener(
            "click",
            event => {
                event.preventDefault();
                event.stopPropagation();
                openModal();
            }
        );

        $("productLinkSelectAll")?.addEventListener("click", () => {
            modal.querySelectorAll(".product-link-store")
                .forEach(input => input.checked = true);
            updateSelectedCount(modal);
        });

        $("productLinkSelectNone")?.addEventListener("click", () => {
            modal.querySelectorAll(".product-link-store")
                .forEach(input => input.checked = false);
            updateSelectedCount(modal);
        });

        $("productLinkSave")?.addEventListener("click", linkStores);
        $("productLinkSearch")?.addEventListener("input", () => filterStores(modal));
        $("productLinkCancel")?.addEventListener("click", closeModal);
        $("productLinkX")?.addEventListener("click", closeModal);

        modal.addEventListener("click", event => {
            if (event.target === modal) closeModal();
        });

        document.addEventListener("keydown", event => {
            if (event.key === "Escape" && !modal.hidden) closeModal();
        });
    }

    // Important: product.html may append this script before the modal markup.
    // Waiting for DOMContentLoaded prevents the module from exiting before it
    // registers the Store Link button handler.
    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initialise, { once: true });
    } else {
        initialise();
    }
})();
