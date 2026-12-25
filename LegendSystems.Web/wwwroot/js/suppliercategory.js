(() => {
    "use strict";

    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.getApiHeaders !== "function") {
        throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded before this page.");
    }

    const API_URL = `${API_HOST.apiUrl("api").replace(/\/+$/, "")}/supplier-categories`;
    const $ = id => document.getElementById(id);
    const tbody = $("categoryTableBody");
    const searchInput = $("searchInput");
    const emptyState = $("emptyState");
    const recordCount = $("recordCount");
    const message = $("message");
    const footerStatus = $("apiConnectionStatus");
    const buttons = ["addRowBtn", "deleteRowBtn", "saveBtn", "cancelBtn"].map($);

    let categories = [];
    let original = [];
    let selectedId = null;
    let selectedNewKey = null;
    let loading = false;

    function setMessage(text, error = false) {
        message.textContent = text;
        message.style.color = error ? "#d9485f" : "#748096";
    }

    async function request(url, options = {}) {
        let response;
        try {
            const headers = API_HOST.getApiHeaders({
                Accept: "application/json",
                ...(options.body && !(options.body instanceof FormData)
                    ? { "Content-Type": "application/json" }
                    : {}),
                ...(options.headers || {})
            });

            const workspace = API_HOST.BackOfficeWorkspace;
            const send = workspace?.enabled ? workspace.request : fetch;
            response = await send(url, {
                ...options,
                headers
            });
        } catch (error) {
            console.error("Supplier category API network error:", error);
            throw new Error(`Cannot connect to Supplier Category API (${API_URL}). Check that LegendSystems.API is running and that CORS allows this frontend.`);
        }

        const raw = await response.text();
        let result = {};
        if (raw) {
            try { result = JSON.parse(raw); }
            catch { result = { message: raw }; }
        }

        if (response.status === 401) throw new Error("Your login session has expired. Please sign in again.");
        if (response.status === 403) throw new Error(result.message || "You do not have permission to manage supplier categories.");
        if (!response.ok) throw new Error(result.message || `API returned HTTP ${response.status}.`);
        return result;
    }

    function setBusy(value) {
        loading = value;
        buttons.forEach(button => button.disabled = value);
        render();
    }

    function filteredRows() {
        const query = searchInput.value.trim().toLowerCase();
        return categories.map((item, index) => ({ ...item, index })).filter(item =>
            !query ||
            String(item.code || "").toLowerCase().includes(query) ||
            String(item.description || "").toLowerCase().includes(query));
    }

    function selectItem(item) {
        selectedId = item.id ?? null;
        selectedNewKey = item.isNew ? item.clientKey : null;
    }

    function render() {
        tbody.replaceChildren();

        for (const item of filteredRows()) {
            const row = document.createElement("tr");
            if ((item.isNew && item.clientKey === selectedNewKey) || (!item.isNew && item.id === selectedId))
                row.classList.add("selected");

            row.addEventListener("click", () => {
                selectItem(item);
                render();
            });

            const codeCell = document.createElement("td");
            const codeInput = document.createElement("input");
            codeInput.className = "category-input code";
            codeInput.value = item.code;
            codeInput.maxLength = 10;
            codeInput.readOnly = true;
            codeInput.disabled = true;
            codeInput.title = "Supplier category code is generated automatically and cannot be changed.";
            codeInput.setAttribute("aria-label", "Supplier category code");
            codeCell.append(codeInput);

            const descriptionCell = document.createElement("td");
            const descriptionInput = document.createElement("input");
            descriptionInput.className = "category-input";
            descriptionInput.value = item.description;
            descriptionInput.maxLength = 100;
            descriptionInput.disabled = loading;
            descriptionInput.setAttribute("aria-label", "Supplier category description");
            descriptionInput.addEventListener("focus", () => selectItem(item));
            descriptionInput.addEventListener("input", () => {
                const start = descriptionInput.selectionStart;
                const end = descriptionInput.selectionEnd;
                const upper = descriptionInput.value.toLocaleUpperCase();
                if (descriptionInput.value !== upper) {
                    descriptionInput.value = upper;
                    descriptionInput.setSelectionRange(start, end);
                }
                categories[item.index].description = upper;
            });
            descriptionCell.append(descriptionInput);

            const actionCell = document.createElement("td");
            actionCell.style.textAlign = "center";
            const removeButton = document.createElement("button");
            removeButton.type = "button";
            removeButton.className = "row-action";
            removeButton.title = "Delete supplier category";
            removeButton.setAttribute("aria-label", "Delete supplier category");
            removeButton.textContent = "✕";
            removeButton.disabled = loading;
            removeButton.addEventListener("click", event => {
                event.stopPropagation();
                selectItem(item);
                deleteSelected();
            });
            actionCell.append(removeButton);

            row.append(codeCell, descriptionCell, actionCell);
            tbody.append(row);
        }

        emptyState.hidden = filteredRows().length !== 0;
        recordCount.textContent = `${categories.length} categor${categories.length === 1 ? "y" : "ies"}`;
    }

    async function loadCategories() {
        setBusy(true);
        setMessage("Loading supplier categories...");
        footerStatus.textContent = "Connecting to API...";
        try {
            const result = await request(API_URL);
            if (!Array.isArray(result.data))
                throw new Error("The API did not return the expected supplier category list.");

            categories = result.data.map(item => ({
                id: Number(item.id ?? item.ID),
                code: String(item.code ?? item.supCatCode ?? item.SupCatCode ?? ""),
                description: String(item.description ?? item.supCatDescription ?? item.SupCatDescription ?? "").toLocaleUpperCase(),
                isNew: false
            }));
            original = categories.map(item => ({ ...item }));
            selectedId = categories.length ? categories[0].id : null;
            selectedNewKey = null;
            setMessage(`Loaded ${categories.length} supplier categor${categories.length === 1 ? "y" : "ies"}.`);
            footerStatus.textContent = "Live database connection";
        } catch (error) {
            console.error("Supplier category load failed:", error);
            setMessage(error.message || "Unable to load supplier categories.", true);
            footerStatus.textContent = "API connection failed";
        } finally {
            setBusy(false);
            render();
        }
    }

    function getNextCode() {
        const numbers = categories
            .map(item => String(item.code || "").trim())
            .filter(code => /^\d+$/.test(code))
            .map(Number)
            .filter(number => Number.isSafeInteger(number));

        const highest = numbers.length ? Math.max(...numbers) : 0;
        return String(highest + 1).padStart(3, "0");
    }

    function addCategory() {
        if (loading) return;
        const code = getNextCode();
        if (categories.some(item => item.code === code)) {
            setMessage(`Supplier category code ${code} already exists. Refresh the list before adding another category.`, true);
            return;
        }

        const item = {
            id: null,
            code,
            description: "",
            isNew: true,
            clientKey: `new-${Date.now()}-${Math.random()}`
        };
        categories.push(item);
        selectedId = null;
        selectedNewKey = item.clientKey;
        searchInput.value = "";
        render();

        const row = [...tbody.querySelectorAll("tr")].find(element => element.classList.contains("selected"));
        row?.querySelector("td:nth-child(2) input")?.focus();
        setMessage(`Supplier category code ${code} was generated. Enter the description and select Save.`);
    }

    function validate() {
        const seenCodes = new Set();
        for (const item of categories) {
            item.code = String(item.code || "").trim();
            item.description = String(item.description || "").trim().toLocaleUpperCase();

            if (!item.code) return "A supplier category code could not be generated. Refresh and try again.";
            if (!item.description) return `Enter a description for supplier category ${item.code}.`;
            if (item.code.length > 10) return "Supplier category code cannot exceed 10 characters.";
            if (item.description.length > 100) return "Supplier category description cannot exceed 100 characters.";

            const key = item.code.toUpperCase();
            if (seenCodes.has(key)) return `Duplicate supplier category code: ${item.code}`;
            seenCodes.add(key);
        }
        return null;
    }

    async function saveCategories() {
        if (loading) return;
        const validation = validate();
        if (validation) {
            setMessage(validation, true);
            render();
            return;
        }

        setBusy(true);
        try {
            for (const item of categories) {
                const body = {
                    code: item.code,
                    description: item.description.toLocaleUpperCase()
                };

                if (item.isNew || !item.id) {
                    const result = await request(API_URL, {
                        method: "POST",
                        body: JSON.stringify(body)
                    });
                    const saved = result.data || {};
                    item.id = Number(saved.id ?? saved.ID);
                    if (!Number.isFinite(item.id) || item.id <= 0) {
                        await loadCategories();
                        throw new Error(`Supplier category ${item.code} was created, but the API did not return its ID. The list has been refreshed.`);
                    }
                    item.isNew = false;
                    item.clientKey = null;
                } else {
                    const old = original.find(record => record.id === item.id);
                    if (old && (old.code !== item.code || old.description !== item.description)) {
                        await request(`${API_URL}/${item.id}`, {
                            method: "PUT",
                            body: JSON.stringify(body)
                        });
                    }
                }
            }

            await loadCategories();
            setMessage("Supplier categories saved successfully.");
        } catch (error) {
            console.error("Supplier category save failed:", error);
            setMessage(error.message || "Unable to save supplier categories.", true);
            setBusy(false);
            render();
        }
    }

    async function deleteSelected() {
        if (loading) return;
        const item = categories.find(category =>
            (category.isNew && category.clientKey === selectedNewKey) ||
            (!category.isNew && category.id === selectedId));

        if (!item) {
            setMessage("Select a supplier category to delete.", true);
            return;
        }

        if (!window.confirm(`Delete supplier category ${item.code} - ${item.description}?`))
            return;

        if (item.isNew || !item.id) {
            categories = categories.filter(category => category !== item);
            selectedId = null;
            selectedNewKey = null;
            render();
            setMessage("Unsaved supplier category removed.");
            return;
        }

        setBusy(true);
        try {
            await request(`${API_URL}/${item.id}`, { method: "DELETE" });
            await loadCategories();
            setMessage("Supplier category deleted successfully.");
        } catch (error) {
            console.error("Supplier category delete failed:", error);
            setMessage(error.message || "Unable to delete supplier category.", true);
            setBusy(false);
            render();
        }
    }

    function cancelChanges() {
        if (loading) return;
        categories = original.map(item => ({ ...item }));
        selectedId = categories.length ? categories[0].id : null;
        selectedNewKey = null;
        searchInput.value = "";
        render();
        setMessage("Unsaved changes have been discarded.");
    }

    $("addRowBtn").addEventListener("click", addCategory);
    $("deleteRowBtn").addEventListener("click", deleteSelected);
    $("saveBtn").addEventListener("click", saveCategories);
    $("cancelBtn").addEventListener("click", cancelChanges);
    searchInput.addEventListener("input", render);

    loadCategories();
})();
