(() => {
    "use strict";

    // Use the central API configuration from the parent app when this page is in an iframe.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.apiFetch !== "function") {
        throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded before this page.");
    }

    const API_URL = `${API_HOST.apiUrl("api")}/product-categories`;
    const PERMISSION = "ERPItemCategory";
    const DENIED_MESSAGE =
        "You have no permission to perform this function. Please contact your supervisor.";

    const KEYS = {
        token: "legend_systems_token",
        user: "legend_systems_user",
        permissions: "legend_systems_permissions"
    };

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
    const footerStatus = document.querySelector(".table-footer span:last-child");

    let categories = [];
    let original = [];
    let selectedId = null;
    let selectedNewKey = null;
    let loading = false;

    function readJson(key, fallback) {
        try {
            return JSON.parse(sessionStorage.getItem(key) || JSON.stringify(fallback));
        } catch {
            return fallback;
        }
    }

    function session() {
        // Same-origin iframe can also read the parent app's exposed auth object.
        if (API_HOST.BackOfficeWorkspace?.enabled) return API_HOST.BackOfficeAuth || {};
        const parentAuth = window.parent !== window ? window.parent.BackOfficeAuth : null;
        return {
            token: sessionStorage.getItem(KEYS.token) || parentAuth?.token || null,
            permissions: readJson(KEYS.permissions, parentAuth?.permissions || {})
        };
    }

    function setMessage(text, type = "info") {
        message.textContent = text;
        message.style.color = type === "error" ? "#d9485f" : "#748096";
    }

    function showDenied() {
        void API_HOST.BackOfficePermissions?.require(PERMISSION);
        const page = document.querySelector(".category-page");
        page.innerHTML = `
          <div style="max-width:560px;margin:70px auto;padding:28px;text-align:center;
                      background:#fff;border:1px solid #e5e0d4;border-radius:14px">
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
        const { token } = session();
        if (!API_HOST.BackOfficeWorkspace?.enabled && !token) {
            throw new Error("Your login session was not found. Please sign out and sign in again.");
        }

        let response;
        try {
            const headers = {
                ...(options.body && !(options.body instanceof FormData)
                    ? { "Content-Type": "application/json" }
                    : {}),
                ...(options.headers || {})
            };

            response = await API_HOST.apiFetch(url, {
                ...options,
                headers
            });
        } catch (error) {
            console.error("Inventory category API network error:", error);
            throw new Error(
                `Cannot reach ${API_URL}. Confirm the API is running at the configured API address and check that its HTTPS certificate is trusted and CORS is configured correctly.`
            );
        }

        const raw = await response.text();
        let result = {};
        if (raw) {
            try { result = JSON.parse(raw); }
            catch { result = { message: raw }; }
        }

        if (response.status === 401) {
            throw new Error("Your login has expired or the API rejected your token. Please sign in again.");
        }
        if (response.status === 403) throw new Error(result.message || DENIED_MESSAGE);
        if (!response.ok) {
            throw new Error(result.message || `API returned HTTP ${response.status}.`);
        }
        return result;
    }

    function setBusy(value) {
        loading = value;
        [addButton, deleteButton, saveButton, cancelButton].forEach(button => {
            button.disabled = value;
        });
    }

    function filtered() {
        const q = searchInput.value.trim().toLowerCase();
        return categories.map((item, index) => ({ ...item, index })).filter(item =>
            !q ||
            String(item.code || "").toLowerCase().includes(q) ||
            String(item.description || "").toLowerCase().includes(q)
        );
    }

    function render() {
        tbody.replaceChildren();

        for (const item of filtered()) {
            const row = document.createElement("tr");
            if (item.id === selectedId && !item.isNew) row.classList.add("selected");
            if (item.isNew && item.clientKey === selectedNewKey) row.classList.add("selected");

            row.addEventListener("click", () => {
                selectedId = item.id;
                selectedNewKey = item.isNew ? item.clientKey : null;
                render();
            });

            const codeCell = document.createElement("td");
            const code = document.createElement("input");
            code.className = "category-input code";
            code.maxLength = 45;
            code.value = item.code || "";
            code.setAttribute("aria-label", "Category code");
            code.disabled = true;
            code.readOnly = true;
            code.title = "Category code is generated automatically and cannot be changed.";
            code.addEventListener("focus", () => selectItem(item));
            codeCell.append(code);

            const descriptionCell = document.createElement("td");
            const description = document.createElement("input");
            description.className = "category-input";
            description.maxLength = 45;
            description.value = item.description || "";
            description.setAttribute("aria-label", "Category description");
            description.disabled = loading;
            description.addEventListener("focus", () => selectItem(item));
            description.addEventListener("input", () => {
                const start = description.selectionStart;
                const end = description.selectionEnd;
                const upper = description.value.toLocaleUpperCase();
                if (description.value !== upper) {
                    description.value = upper;
                    description.setSelectionRange(start, end);
                }
                categories[item.index].description = upper;
            });
            descriptionCell.append(description);

            const actionCell = document.createElement("td");
            actionCell.style.textAlign = "center";
            const remove = document.createElement("button");
            remove.type = "button";
            remove.className = "row-action";
            remove.textContent = "✕";
            remove.title = "Delete category";
            remove.disabled = loading;
            remove.addEventListener("click", event => {
                event.stopPropagation();
                selectItem(item);
                deleteSelected();
            });
            actionCell.append(remove);

            row.append(codeCell, descriptionCell, actionCell);
            tbody.append(row);
        }

        emptyState.hidden = tbody.children.length > 0;
        recordCount.textContent =
            `${categories.length} categor${categories.length === 1 ? "y" : "ies"}`;
        deleteButton.disabled = loading || (!selectedId && !selectedNewKey);
    }

    function selectItem(item) {
        selectedId = item.id;
        selectedNewKey = item.isNew ? item.clientKey : null;
    }

    async function loadCategories() {
        setBusy(true);
        setMessage("Loading inventory categories...");
        try {
            const result = await request(`${API_URL}/main`);
            if (!Array.isArray(result.data)) {
                throw new Error("The API responded, but did not return a data array. Expected { success: true, data: [...] }.");
            }

            categories = result.data.map(item => ({
                id: item.code ?? item.Code ?? "",
                code: item.code ?? item.Code ?? "",
                description: item.description ?? item.Description ?? "",
                isNew: false
            }));

            original = categories.map(item => ({ ...item }));
            selectedId = categories.length ? categories[0].id : null;
            selectedNewKey = null;
            render();
            setMessage(`Loaded ${categories.length} inventory categor${categories.length === 1 ? "y" : "ies"}.`);
            if (footerStatus) footerStatus.textContent = "Live database connection";
        } catch (error) {
            console.error("Inventory category load failed:", error);
            setMessage(error.message || "Unable to load inventory categories.", "error");
            if (error.message === DENIED_MESSAGE) showDenied();
            if (footerStatus) footerStatus.textContent = "Database connection failed";
        } finally {
            setBusy(false);
            render();
        }
    }

    function getNextCategoryCode() {
        const numericCodes = categories
            .map(item => String(item.code || "").trim())
            .filter(code => /^\d+$/.test(code));

        const maxCode = numericCodes.reduce((max, code) => {
            const number = Number(code);
            return Number.isSafeInteger(number) && number > max ? number : max;
        }, 0);

        const nextNumber = maxCode + 1;
        // Category codes must always use at least three digits: 001, 002 ... 099, 100.
        return String(nextNumber).padStart(3, "0");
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

        const newRow = [...tbody.querySelectorAll("tr")].find(row =>
            row.classList.contains("selected"));
        newRow?.querySelector("td:nth-child(2) input")?.focus();
        setMessage(`Category code ${item.code} was generated. Enter the description and select Save.`);
    }

    function validate() {
        for (const item of categories) {
            item.description = String(item.description || "").trim().toLocaleUpperCase();

            if (!item.code)
                return "A category code could not be generated. Refresh the category list and try again.";
            if (!item.description)
                return `Enter a description for category ${item.code}.`;
            if (item.description.length > 45)
                return "Category description cannot exceed 45 characters.";
        }
        return null;
    }

    async function save() {
        if (loading) return;
        const validation = validate();
        if (validation) {
            setMessage(validation, "error");
            render();
            return;
        }

        setBusy(true);
        try {
            const oldById = new Map(original.map(item => [item.id, item]));

            for (const item of categories) {
                const body = JSON.stringify({
                    code: item.code,
                    description: item.description
                });

                if (item.isNew || !item.id) {
                    await request(`${API_URL}/main`, { method: "POST", body });
                } else {
                    const old = oldById.get(item.id);
                    if (old && old.description !== item.description) {
                        await request(`${API_URL}/main/${encodeURIComponent(old.code)}`, { method: "PUT", body });
                    }
                }
            }
            await loadCategories();
            setMessage("Inventory categories saved successfully.");
        } catch (error) {
            setMessage(error.message, "error");
            console.error("Saving inventory categories failed:", error);
        } finally {
            setBusy(false);
            render();
        }
    }

    async function deleteSelected() {
        if (loading) return;
        const index = categories.findIndex(item =>
            selectedNewKey ? item.clientKey === selectedNewKey : item.id === selectedId);

        if (index < 0) {
            setMessage("Select a category to delete.", "error");
            return;
        }

        const item = categories[index];
        if (item.isNew || !item.id) {
            categories.splice(index, 1);
            selectedNewKey = null;
            selectedId = null;
            render();
            setMessage("New category removed.");
            return;
        }

        if (!window.confirm(`Delete category '${item.code} - ${item.description}'?`)) return;

        setBusy(true);
        try {
            const result = await request(`${API_URL}/main/${encodeURIComponent(item.code)}`, { method: "DELETE" });
            setMessage(result.message || "Category deleted successfully.");
            await loadCategories();
        } catch (error) {
            setMessage(error.message, "error");
        } finally {
            setBusy(false);
            render();
        }
    }

    function cancel() {
        if (loading) return;
        categories = original.map(item => ({ ...item }));
        selectedId = categories.length ? categories[0].id : null;
        selectedNewKey = null;
        searchInput.value = "";
        render();
        setMessage("Unsaved changes have been discarded.");
    }

    addButton.addEventListener("click", addCategory);
    deleteButton.addEventListener("click", deleteSelected);
    saveButton.addEventListener("click", save);
    cancelButton.addEventListener("click", cancel);
    searchInput.addEventListener("input", render);

    if (!permissionGranted()) {
        showDenied();
        return;
    }

    loadCategories();
})();