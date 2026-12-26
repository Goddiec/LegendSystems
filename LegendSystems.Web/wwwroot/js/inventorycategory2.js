(function () {
    "use strict";
    const $ = id => document.getElementById(id);
    const API_PATH = "/inventory-category-sub";
    let rows = [], selectedId = null, isAdding = false;

    // Use the central API configuration from the parent app when this page
    // is hosted inside an iframe; otherwise use the current window.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    function apiBase() {
        if (typeof API_HOST.apiUrl !== "function") {
            throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded before this page.");
        }

        return API_HOST.apiUrl("api").replace(/\/+$/, "");
    }

    function authHeaders(json = false, extraHeaders = {}) {
        if (typeof API_HOST.getApiHeaders !== "function") {
            throw new Error("Central authentication configuration is unavailable. Ensure api-config.js is loaded before this page.");
        }

        return API_HOST.getApiHeaders({
            ...(json ? { "Content-Type": "application/json" } : {}),
            ...extraHeaders
        });
    }

    async function request(url, options = {}) {
        const headers = authHeaders(
            Boolean(options.body) && !(options.body instanceof FormData),
            options.headers || {}
        );

        const response = await window.backOfficeFetch(url, {
            ...options,
            headers
        });
        const raw = await response.text();
        let data;
        try { data = raw ? JSON.parse(raw) : {}; } catch { data = { message: raw }; }
        if (!response.ok || data.success === false) {
            throw new Error(data.message || data.Message || `Request failed (${response.status})`);
        }
        return data;
    }

    function listOf(result) {
        if (Array.isArray(result)) return result;
        return result.data || result.Data || result.items || [];
    }
    function esc(v) {
        return String(v ?? "").replace(/[&<>"']/g, c =>
            ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
    }
    function showMessage(text, error = false) {
        $("message").textContent = text || "";
        $("message").style.color = error ? "#cf4657" : "#71829a";
    }
    function normalise(x) {
        return {
            id: Number(x.id ?? x.ID ?? 0), code: x.code ?? x.Code ?? "",
            main: x.main ?? x.Main ?? "", description: x.description ?? x.Description ?? ""
        };
    }

    async function loadRows() {
        showMessage("Loading subcategories...");
        try {
            const data = await request(`${apiBase()}${API_PATH}/load`, {
                headers: authHeaders(),
                cache: "no-store"
            });
            rows = listOf(data).map(normalise);
            selectedId = null;
            render();
            showMessage(`${rows.length} subcategory record(s) loaded.`);
        } catch (e) {
            rows = []; render(); showMessage(e.message, true);
        }
    }

    function render() {
        const term = $("searchInput").value.trim().toLowerCase();
        const filtered = rows.filter(x => `${x.code} ${x.description}`.toLowerCase().includes(term));
        $("categoryTableBody").innerHTML = filtered.map(x => `
        <tr data-id="${x.id}" class="${selectedId === x.id ? "selected" : ""}">
            <td><input class="category-input code" data-field="code" maxlength="45" value="${esc(x.code)}" readonly></td>
            <td><input class="category-input" data-field="description" maxlength="500" value="${esc(x.description)}" readonly></td>
        </tr>`).join("");

        if (isAdding) $("categoryTableBody").insertAdjacentHTML("afterbegin", `
        <tr class="selected" data-new="true">
            <td><input class="category-input code" data-field="code" maxlength="45" placeholder="Subcategory code"></td>
            <td><input class="category-input" data-field="description" maxlength="500" placeholder="Subcategory description"></td>
        </tr>`);

        $("emptyState").hidden = filtered.length > 0 || isAdding;
        $("recordCount").textContent = `${filtered.length + (isAdding ? 1 : 0)} subcategories`;

        $("categoryTableBody").querySelectorAll("tr[data-id]").forEach(tr => tr.addEventListener("click", () => {
            selectedId = Number(tr.dataset.id); render();
        }));
    }

    async function saveNew() {
        const tr = $('categoryTableBody').querySelector('tr[data-new="true"]');
        if (!tr) { showMessage("Click Add to create a subcategory.", true); return; }
        const item = {
            code: tr.querySelector('[data-field="code"]').value.trim(),
            description: tr.querySelector('[data-field="description"]').value.trim()
        };
        if (!item.code || !item.description) {
            showMessage("Enter the category code and description.", true); return;
        }
        $("saveBtn").disabled = true;
        try {
            await request(`${apiBase()}${API_PATH}/add`, {
                method: "POST", headers: authHeaders(true), body: JSON.stringify(item)
            });
            isAdding = false;
            await loadRows();
            showMessage("Subcategory added successfully.");
        } catch (e) { showMessage(e.message, true); }
        finally { $("saveBtn").disabled = false; }
    }

    async function deleteRow(id) {
        const item = rows.find(x => x.id === id);
        if (!item || !confirm(`Delete ${item.code} - ${item.description}?`)) return;
        try {
            await request(`${apiBase()}${API_PATH}/delete/${id}`, {
                method: "DELETE", headers: authHeaders()
            });
            await loadRows();
            showMessage("Subcategory deleted successfully.");
        } catch (e) { showMessage(e.message, true); }
    }

    function bind() {
        $("addRowBtn").addEventListener("click", () => {
            if (isAdding) return;
            isAdding = true; render();
            $("categoryTableBody").querySelector('[data-field="code"]')?.focus();
            showMessage("Enter the subcategory details and click Save.");
        });
        $("saveBtn").addEventListener("click", saveNew);
        $("deleteRowBtn").addEventListener("click", async () => {
            if (!selectedId) { showMessage("Select a subcategory to delete.", true); return; }
            await deleteRow(selectedId);
        });
        $("cancelBtn").addEventListener("click", async () => {
            isAdding = false; $("searchInput").value = ""; await loadRows();
        });
        $("searchInput").addEventListener("input", render);
    }

    async function init() {
        bind();
        try { await loadRows(); }
        catch (e) { showMessage(e.message, true); }
    }
    document.addEventListener("DOMContentLoaded", init);
})();