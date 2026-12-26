(() => {
    "use strict";

    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    const API_URL = `${API_HOST.apiUrl('api')}/customer-categories`;

    const PERMISSION = "ERPCustomerCategory";
    const DENIED_MESSAGE = "You have no permission to perform this function. Please contact your supervisor.";
    const $ = id => document.getElementById(id);
    const tbody = $("categoryTableBody");
    const searchInput = $("searchInput");
    const emptyState = $("emptyState");
    const recordCount = $("recordCount");
    const message = $("message");
    const addButton = $("addRowBtn");
    const deleteButton = $("deleteRowBtn");
    const saveButton = $("saveBtn");
    const cancelButton = $("cancelBtn");
    const footerStatus = document.getElementById("apiConnectionStatus") || document.querySelector(".table-footer span:last-child");

    let categories = [], original = [], selectedId = null, selectedNewKey = null, loading = false;

    function readJson(key, fallback) {
        try { return JSON.parse(sessionStorage.getItem(key) || JSON.stringify(fallback)); }
        catch { return fallback; }
    }
    function session() {
        const auth = API_HOST.BackOfficeAuth || {};

        return {
            token: auth.token ||
                window.getBackOfficeSessionToken() ||
                null,

            permissions: auth.permissions ||
                readJson("legend_systems_permissions", {})
        };
    }
    function setMessage(text, type = "info") {
        message.textContent = text;
        message.style.color = type === "error" ? "#d9485f" : "#748096";
    }
    function showDenied() {
        void API_HOST.BackOfficePermissions?.require(PERMISSION);
        document.querySelector(".category-page").innerHTML = `
          <div style="max-width:560px;margin:70px auto;padding:28px;text-align:center;background:#fff;border:1px solid #e5e0d4;border-radius:14px">
            <div style="font-size:30px;color:#d9485f;margin-bottom:12px">⛔</div>
            <h2 style="margin:0 0 8px;color:#17243b">Access Denied</h2>
            <p style="margin:0;color:#748096">${DENIED_MESSAGE}</p>
          </div>`;
    }
    function permissionGranted() {
        const auth = session();
        return API_HOST.BackOfficePermissions?.has(PERMISSION) === true;
    }
    async function request(url, options = {}) {

        if (typeof API_HOST.getApiHeaders !== "function") {
            throw new Error(
                "Central API headers function not found. Ensure api-config.js is loaded before customercategory.js."
            );
        }

        let response;

        try {
            const headers = API_HOST.getApiHeaders({
                ...(options.body ? {
                    "Content-Type": "application/json"
                } : {}),
                ...(options.headers || {})
            });

            const workspace = API_HOST.BackOfficeWorkspace;
            const send = workspace?.enabled ? workspace.request : fetch;
            response = await send(url, {
                ...options,
                headers: headers
            });

        } catch (error) {

            if (error.message &&
                (error.message.includes("Selected company") ||
                    error.message.includes("Authentication token") ||
                    error.message.includes("Central API headers"))) {
                throw error;
            }

            console.error("Customer category API network error:", error);

            throw new Error(
                `Cannot connect to Customer Category API (${API_URL}). Check that LegendSystems.API is running and that the configured API URL is accessible.`
            );
        }

        const raw = await response.text();

        let result = {};

        if (raw) {
            try {
                result = JSON.parse(raw);
            } catch {
                result = { message: raw };
            }
        }

        if (response.status === 401) {
            throw new Error(
                "Your login has expired or the API rejected your token. Please sign in again."
            );
        }

        if (response.status === 403) {
            throw new Error(result.message || DENIED_MESSAGE);
        }

        if (!response.ok) {
            throw new Error(
                result.message || `API returned HTTP ${response.status}.`
            );
        }

        return result;
    }
    function setBusy(value) {
        loading = value;
        [addButton, deleteButton, saveButton, cancelButton].forEach(button => button.disabled = value);
        render();
    }
    function filtered() {
        const q = searchInput.value.trim().toLowerCase();
        return categories.map((item, index) => ({ ...item, index })).filter(item =>
            !q || String(item.code || "").toLowerCase().includes(q) ||
            String(item.description || "").toLowerCase().includes(q));
    }
    function selectItem(item) {
        selectedId = item.id;
        selectedNewKey = item.isNew ? item.clientKey : null;
    }
    function render() {
        tbody.replaceChildren();
        for (const item of filtered()) {
            const row = document.createElement("tr");
            if ((!item.isNew && item.id === selectedId) || (item.isNew && item.clientKey === selectedNewKey)) row.classList.add("selected");
            row.addEventListener("click", () => { selectItem(item); render(); });

            const codeCell = document.createElement("td");
            const code = document.createElement("input");
            code.className = "category-input code"; code.maxLength = 10;
            code.value = item.code || ""; code.setAttribute("aria-label", "Customer category code");
            code.disabled = true;
            code.readOnly = true;
            code.title = "Customer category code is generated automatically and cannot be changed.";
            code.addEventListener("focus", () => selectItem(item));
            codeCell.append(code);

            const descCell = document.createElement("td");
            const desc = document.createElement("input");
            desc.className = "category-input"; desc.maxLength = 100;
            desc.value = item.description || ""; desc.setAttribute("aria-label", "Customer category description");
            desc.disabled = loading;
            desc.addEventListener("focus", () => selectItem(item));
            desc.addEventListener("input", () => {
                const start = desc.selectionStart;
                const end = desc.selectionEnd;
                const upper = desc.value.toLocaleUpperCase();
                if (desc.value !== upper) {
                    desc.value = upper;
                    desc.setSelectionRange(start, end);
                }
                categories[item.index].description = upper;
            });
            descCell.append(desc);

            const actionCell = document.createElement("td");
            actionCell.style.textAlign = "center";
            const remove = document.createElement("button");
            remove.type = "button"; remove.className = "row-action"; remove.textContent = "✕";
            remove.title = "Delete category"; remove.disabled = loading;
            remove.addEventListener("click", event => { event.stopPropagation(); selectItem(item); deleteSelected(); });
            actionCell.append(remove);
            row.append(codeCell, descCell, actionCell); tbody.append(row);
        }
        emptyState.hidden = tbody.children.length > 0;
        recordCount.textContent = `${categories.length} categor${categories.length === 1 ? "y" : "ies"}`;
        deleteButton.disabled = loading || (!selectedId && !selectedNewKey);
    }
    async function loadCategories() {
        setBusy(true); setMessage("Connecting to Customer Category API and loading records...");
        if (footerStatus) footerStatus.textContent = "Connecting to API...";
        try {
            const result = await request(API_URL);
            if (!Array.isArray(result.data)) throw new Error("The API did not return the expected data array.");
            categories = result.data.map(item => ({
                id: Number(item.id ?? item.ID),
                code: item.code ?? item.custCatCode ?? item.CustCatCode ?? "",
                description: item.description ?? item.custCatDescription ?? item.CustCatDescription ?? "",
                isNew: false
            }));
            original = categories.map(item => ({ ...item }));
            selectedId = categories.length ? categories[0].id : null;
            selectedNewKey = null;
            setMessage(`Loaded ${categories.length} customer categor${categories.length === 1 ? "y" : "ies"}.`);
            if (footerStatus) footerStatus.textContent = "Live database connection";
        } catch (error) {
            console.error("Customer category load failed:", error);
            setMessage(error.message || "Unable to load customer categories.", "error");
            if (error.message === DENIED_MESSAGE) showDenied();
            if (footerStatus) footerStatus.textContent = "API connection failed";
        } finally { setBusy(false); render(); }
    }
    function getNextCategoryCode() {
        const numericCodes = categories
            .map(item => String(item.code || "").trim())
            .filter(code => /^\d+$/.test(code));

        const highest = numericCodes.reduce((max, code) => {
            const number = Number(code);
            return Number.isSafeInteger(number) && number > max ? number : max;
        }, 0);

        return String(highest + 1).padStart(3, "0");
    }

    function addCategory() {
        const item = {
            id: null,
            code: getNextCategoryCode(),
            description: "",
            isNew: true,
            clientKey: `new-${Date.now()}-${Math.random()}`
        };
        categories.push(item);
        selectedId = null;
        selectedNewKey = item.clientKey;
        searchInput.value = "";
        render();

        const newRow = [...tbody.querySelectorAll("tr")].find(row => row.classList.contains("selected"));
        newRow?.querySelector("td:nth-child(2) input")?.focus();
        setMessage(`Customer category code ${item.code} was generated. Enter the description and select Save.`);
    }
    function validate() {
        for (const item of categories) {
            item.description = String(item.description || "").trim().toLocaleUpperCase();

            if (!item.code) return "A customer category code could not be generated. Refresh the list and try again.";
            if (!item.description) return `Enter a description for customer category ${item.code}.`;
            if (item.code.length > 10) return "Customer category code cannot exceed 10 characters.";
            if (item.description.length > 100) return "Customer category description cannot exceed 100 characters.";
        }
        return null;
    }
    async function save() {
        if (loading) return;
        const validation = validate();
        if (validation) { setMessage(validation, "error"); render(); return; }
        setBusy(true);
        try {
            const oldById = new Map(original.map(item => [item.id, item]));
            for (const item of categories) {
                const body = JSON.stringify({ code: item.code, description: item.description });
                if (item.isNew || !item.id) {
                    const created = await request(API_URL, { method: "POST", body });
                    const savedRecord = created.data || {};
                    item.id = Number(savedRecord.id ?? savedRecord.ID);
                    item.isNew = false;
                    item.clientKey = null;
                    if (!Number.isFinite(item.id) || item.id <= 0) {
                        // The server accepted the insert but did not return its identity.
                        // Refresh immediately so the row is not posted again on a later Save.
                        await loadCategories();
                        throw new Error("Customer category was created, but the API did not return its ID. The list has been refreshed.");
                    }
                } else {
                    const old = oldById.get(item.id);
                    if (old && old.description !== item.description)
                        await request(`${API_URL}/${item.id}`, { method: "PUT", body });
                }
            }
            await loadCategories();
            setMessage("Customer categories saved successfully.");
        } catch (error) {
            setMessage(error.message, "error");
            console.error("Saving customer categories failed:", error);
        } finally { setBusy(false); render(); }
    }
    async function deleteSelected() {
        if (loading) return;
        const index = categories.findIndex(item => selectedNewKey ? item.clientKey === selectedNewKey : item.id === selectedId);
        if (index < 0) { setMessage("Select a customer category to delete.", "error"); return; }
        const item = categories[index];
        if (item.isNew || !item.id) {
            categories.splice(index, 1); selectedNewKey = null; selectedId = null;
            render(); setMessage("New customer category removed."); return;
        }
        if (!window.confirm(`Delete customer category '${item.code} - ${item.description}'?`)) return;
        setBusy(true);
        try {
            const result = await request(`${API_URL}/${item.id}`, { method: "DELETE" });
            setMessage(result.message || "Customer category deleted successfully.");
            await loadCategories();
        } catch (error) { setMessage(error.message, "error"); }
        finally { setBusy(false); render(); }
    }
    function cancel() {
        if (loading) return;
        categories = original.map(item => ({ ...item }));
        selectedId = categories.length ? categories[0].id : null;
        selectedNewKey = null; searchInput.value = "";
        render(); setMessage("Unsaved changes have been discarded.");
    }
    addButton.addEventListener("click", addCategory);
    deleteButton.addEventListener("click", deleteSelected);
    saveButton.addEventListener("click", save);
    cancelButton.addEventListener("click", cancel);
    searchInput.addEventListener("input", render);
    // Always contact the API. The API enforces JWT authentication and
    // ERPCustomerCategory permission; this also exposes the real connection error
    // instead of silently leaving an empty local grid.
    loadCategories();
})();
