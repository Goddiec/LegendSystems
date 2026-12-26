(function () {
    "use strict";

    const $ = id => document.getElementById(id);
    const API_PATH = "/inventory-category-sub/third";
    let rows = [];
    let selectedId = null;
    let isAdding = false;

    // Resolve the central API/auth configuration from the parent app
    // when this page is running inside a same-origin iframe.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    function getApiBase() {
        if (typeof API_HOST.apiUrl !== "function") {
            throw new Error(
                "Central API configuration is unavailable. Ensure api-config.js is loaded before this page."
            );
        }

        return API_HOST.apiUrl("api").replace(/\/+$/, "");
    }

    function getAuthHeaders(json = false, extraHeaders = {}) {
        if (typeof API_HOST.getApiHeaders !== "function") {
            throw new Error(
                "Central authentication configuration is unavailable. Ensure api-config.js is loaded before this page."
            );
        }

        return API_HOST.getApiHeaders({
            ...(json ? { "Content-Type": "application/json" } : {}),
            ...extraHeaders
        });
    }

    async function apiRequest(url, options = {}) {
        const isFormData = typeof FormData !== "undefined" && options.body instanceof FormData;
        const headers = getAuthHeaders(
            Boolean(options.body) && !isFormData,
            options.headers || {}
        );

        const response = await window.backOfficeFetch(url, {
            ...options,
            headers
        });
        const raw = await response.text();

        let result = {};
        try {
            result = raw ? JSON.parse(raw) : {};
        } catch {
            result = { message: raw };
        }

        if (!response.ok || result.success === false) {
            throw new Error(
                result.message ||
                result.Message ||
                `Request failed (${response.status})`
            );
        }

        return result;
    }

    function getList(result) {
        if (Array.isArray(result)) return result;
        return result.data || result.Data || result.items || [];
    }

    function escapeHtml(value) {
        return String(value ?? "").replace(/[&<>"']/g, character => ({
            "&": "&amp;",
            "<": "&lt;",
            ">": "&gt;",
            '"': "&quot;",
            "'": "&#39;"
        })[character]);
    }

    function normalise(row) {
        return {
            id: Number(row.id ?? row.ID ?? 0),
            code: row.code ?? row.Code ?? "",
            description: row.description ?? row.Description ?? ""
        };
    }

    function showMessage(message, isError = false) {
        $("message").textContent = message || "";
        $("message").style.color = isError ? "#cf4657" : "#71829a";
    }

    async function loadRows() {
        showMessage("Loading categories...");

        try {
            const result = await apiRequest(
                `${getApiBase()}${API_PATH}/load`,
                {
                    method: "GET",
                    headers: getAuthHeaders(),
                    cache: "no-store"
                }
            );

            rows = getList(result).map(normalise);
            selectedId = null;
            render();
            showMessage(`${rows.length} category record(s) loaded.`);
        } catch (error) {
            rows = [];
            render();
            showMessage(error.message, true);
        }
    }

    function getNextCategoryCode() {
        const numericCodes = rows
            .map(row => String(row.code ?? "").trim())
            .filter(code => /^\d+$/.test(code));

        const highestNumber = numericCodes.length
            ? Math.max(...numericCodes.map(code => Number(code)))
            : 0;

        const codeWidth = Math.max(3, ...numericCodes.map(code => code.length));

        return String(highestNumber + 1).padStart(codeWidth, "0");
    }

    function render() {
        const search = $("searchInput").value.trim().toLowerCase();

        const filtered = rows.filter(row =>
            `${row.code} ${row.description}`.toLowerCase().includes(search)
        );

        $("categoryTableBody").innerHTML = filtered.map(row => `
            <tr data-id="${row.id}" class="${selectedId === row.id ? "selected" : ""}">
                <td>${escapeHtml(row.code)}</td>
                <td>${escapeHtml(row.description)}</td>
            </tr>
        `).join("");

        if (isAdding) {
            $("categoryTableBody").insertAdjacentHTML("beforeend", `
                <tr class="selected" data-new="true">
                    <td>
                        <input class="category-input code"
                               data-field="code"
                               maxlength="45"
                               value="${escapeHtml(getNextCategoryCode())}"
                               placeholder="Category code"
                               autocomplete="off"
                               readonly
                               aria-label="Automatically generated category code">
                    </td>
                    <td>
                        <input class="category-input"
                               data-field="description"
                               maxlength="500"
                               placeholder="Category description"
                               autocomplete="off">
                    </td>
                </tr>
            `);
        }

        $("emptyState").hidden = filtered.length > 0 || isAdding;
        $("recordCount").textContent =
            `${filtered.length + (isAdding ? 1 : 0)} categories`;

        $("categoryTableBody")
            .querySelectorAll("tr[data-id]")
            .forEach(row => {
                row.addEventListener("click", () => {
                    selectedId = Number(row.dataset.id);
                    render();
                });

                row.addEventListener("dblclick", () => {
                    selectedId = Number(row.dataset.id);
                    deleteSelected();
                });
            });

        if (isAdding) {
            $("categoryTableBody")
                .querySelector('[data-field="code"]')
                ?.focus();
        }
    }

    async function saveNew() {
        const row = $("categoryTableBody").querySelector('tr[data-new="true"]');

        if (!row) {
            showMessage("Click Add to create a category.", true);
            return;
        }

        const item = {
            code: row.querySelector('[data-field="code"]').value.trim(),
            description: row.querySelector('[data-field="description"]').value.trim()
        };

        if (!item.code || !item.description) {
            showMessage("Enter both the category code and description.", true);
            return;
        }

        $("saveBtn").disabled = true;

        try {
            await apiRequest(`${getApiBase()}${API_PATH}/add`, {
                method: "POST",
                headers: getAuthHeaders(true),
                body: JSON.stringify(item)
            });

            isAdding = false;
            $("searchInput").value = "";
            await loadRows();
            showMessage("Category added successfully.");
        } catch (error) {
            showMessage(error.message, true);
        } finally {
            $("saveBtn").disabled = false;
        }
    }

    async function deleteSelected() {
        if (!selectedId) {
            showMessage("Select a category to delete.", true);
            return;
        }

        const category = rows.find(row => row.id === selectedId);
        if (!category) return;

        if (!confirm(`Delete ${category.code} - ${category.description}?`)) {
            return;
        }

        try {
            await apiRequest(
                `${getApiBase()}${API_PATH}/delete/${selectedId}`,
                {
                    method: "DELETE",
                    headers: getAuthHeaders()
                }
            );

            selectedId = null;
            await loadRows();
            showMessage("Category deleted successfully.");
        } catch (error) {
            showMessage(error.message, true);
        }
    }

    function bindEvents() {
        $("addRowBtn").addEventListener("click", () => {
            if (isAdding) return;

            isAdding = true;
            selectedId = null;
            render();

            const descriptionInput = $("categoryTableBody")
                .querySelector('[data-field="description"]');

            if (descriptionInput) {
                descriptionInput.focus();
            }

            showMessage("The next category code has been generated. Enter the description, then click Save.");
        });

        $("saveBtn").addEventListener("click", saveNew);
        $("deleteRowBtn").addEventListener("click", deleteSelected);

        $("cancelBtn").addEventListener("click", async () => {
            isAdding = false;
            $("searchInput").value = "";
            await loadRows();
            showMessage("Changes cancelled.");
        });

        $("searchInput").addEventListener("input", render);

        $("closeCategoryModal").addEventListener("click", closeModal);

        document.addEventListener("keydown", event => {
            if (event.key === "Escape") closeModal();
            if (event.key === "Enter" && isAdding) saveNew();
        });
    }

    function closeModal() {
        if (window.parent && window.parent !== window) {
            window.parent.postMessage({
                type: "BACKOFFICE_CLOSE_MODAL",
                modal: "inventorycategory3"
            }, window.location.origin);
        } else {
            window.close();
        }
    }

    async function init() {
        bindEvents();
        await loadRows();
    }

    document.addEventListener("DOMContentLoaded", init);
})();
