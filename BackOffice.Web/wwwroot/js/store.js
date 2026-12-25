(() => {
    "use strict";

    const root = document.getElementById("storePage");
    if (!root || root.dataset.initialized === "1") return;
    root.dataset.initialized = "1";

    const API_HOST = window;
    if (typeof API_HOST.apiFetch !== "function") throw new Error("Shared API configuration is unavailable.");
    const API_BASE = API_HOST.apiUrl("api/multistore");

    const $ = id => root.querySelector(`#${CSS.escape(id)}`);
    const tabs = [...root.querySelectorAll(".st-tab")];
    const panels = [...root.querySelectorAll(".st-panel")];

    let stores = [];
    let currentIndex = -1;
    let originalCode = null;
    let isNew = false;
    let busy = false;
    let lastRecord = null;
    let capabilities = {};
    const restricted = new Set(["disabled", "Status", "interStore", "BaseCurrency", "CurrencySymbol", "currencyNumber", "foreign", "country", "tax_regime", "retained_income", "BankDetails", "BOMCode"].map(x => x.toLowerCase()));
    const counters = new Set(["tax_invoice", "credit_note", "quotation", "sales_order", "purchase_order", "supplier_invoice", "grn", "returndebit", "payout", "proforma"]);
    function updateWriteButtons() {
        const allowed = { add: capabilities.canCreate, save: isNew ? capabilities.canCreate : capabilities.canUpdate && !!originalCode, delete: false };
        for (const [action, enabled] of Object.entries(allowed)) {
            const b = root.querySelector(`[data-action="${action}"]`);
            if (b) { b.disabled = busy || !enabled; b.title = action === "delete" ? "Store deletion requires dependency validation." : enabled ? "" : "Operation unavailable for this session or record."; }
        }
        for (const [id, column] of Object.entries({...textFields, internationalStore: "foreign", storeDisabled: "disabled"})) {
            const el = $(id);
            if (el && restricted.has(column.toLowerCase())) el.disabled = !capabilities.canEditRestrictedFields;
        }
        for (const [, column] of prefixes) {
            const el = root.querySelector(`[data-column="${column}"]`);
            if (el) el.disabled = (!isNew && counters.has(column)) || (!capabilities.canEditRestrictedFields && restricted.has(column.toLowerCase()));
        }
    }

    const prefixes = [
        ["Tax Invoice", "tax_invoice"], ["Credit Note", "credit_note"],
        ["Quotation", "quotation"], ["Sales Order", "sales_order"],
        ["Purchase Order", "purchase_order"], ["Supplier Invoice", "supplier_invoice"],
        ["GRN", "grn"], ["Return & Debit", "returndebit"],
        ["Payout", "payout"], ["Proforma", "proforma"], ["BOM", "BOMCode"]
    ];

    const textFields = {
        storeDescription: "description",
        storeInfo1: "Info1", storeInfo2: "Info2", storeInfo3: "Info3",
        storeInfo4: "Info4", storeInfo5: "Info5",
        storeAlias: "alias", storeIsAlias: "is_alias",
        storeRegion: "storeRegion",
        storeWhatsapp: "WhatsAppNumber",
        coreTaxRegime: "address_1",
        storeComplex: "address_2",
        storeStreet: "address_3",
        storeDistrict: "address_4",
        storeCity: "address_5",
        storeProvince: "address_6",
        storePostal: "address_7",
        storeMapAddress: "address_8",
        storeBankingDetails: "BankDetails",
        storeMessage1: "Message1", storeMessage2: "Message2", storeMessage3: "Message3",
        currencySymbol: "CurrencySymbol", baseCurrency: "BaseCurrency",
        storeCulture: "systemCulture",
        storeCountry: "country",
        storeCnpj: "cnpj_number",
        nfeCnpj: "cnpj_number",
        nfeState: "ie_number",
        nfeTaxRegime: "tax_regime"
    };

    const numberFields = {
        storeLatitude: "latitude",
        storeLongitude: "longitude"
    };

    async function api(path = "", options = {}) {
        const extraHeaders = { ...(options.headers || {}) };
        if (options.body && !(options.body instanceof FormData)) {
            extraHeaders["Content-Type"] = extraHeaders["Content-Type"] || "application/json";
        }

        const response = await API_HOST.apiFetch(`${API_BASE}${path}`, {
            ...options,
            headers: { ...extraHeaders, Accept: "application/json" }
        });

        const raw = await response.text();
        let result = null;
        try { result = raw ? JSON.parse(raw) : null; }
        catch { result = raw; }

        if (!response.ok) {
            const message = result?.message || result?.title ||
                (typeof result === "string" && result ? result : `Request failed (${response.status})`);
            throw new Error(message);
        }
        if (result && result.success === false)
            throw new Error(result.message || "The request was not successful.");
        return result;
    }

    function dataOf(result) {
        if (Array.isArray(result)) return result;
        if (Array.isArray(result?.data)) return result.data;
        if (Array.isArray(result?.items)) return result.items;
        return [];
    }

    function valueOf(record, name) {
        if (!record) return undefined;
        const key = Object.keys(record).find(k => k.toLowerCase() === name.toLowerCase());
        return key === undefined ? undefined : record[key];
    }

    function setValue(id, value) {
        const el = $(id);
        if (!el) return;
        if (el.type === "checkbox") {
            el.checked = value === true || value === 1 || value === "1" ||
                String(value).toLowerCase() === "true";
        } else {
            el.value = value == null ? "" : String(value);
        }
    }

    function getValue(id) {
        const el = $(id);
        if (!el) return "";
        if (el.type === "checkbox") return el.checked ? 1 : 0;
        return el.value.trim();
    }

    // Country names stored in tblmultistore are mapped to ISO 3166-1 alpha-2
    // codes used by FlagCDN. Add entries here when new countries are added.
    const countryFlagCodes = {
        "south africa": "za",
        "angola": "ao",
        "zimbabwe": "zw",
        "botswana": "bw",
        "namibia": "na",
        "mozambique": "mz"
    };

    function updateCountryFlag() {
        const country = $("storeCountry")?.value?.trim() || "";
        const flag = $("storeFlag");
        if (!flag) return;

        const code = countryFlagCodes[country.toLowerCase()];
        if (!code) {
            flag.removeAttribute("src");
            flag.style.visibility = "hidden";
            flag.alt = country ? `Flag unavailable for ${country}` : "No country selected";
            return;
        }

        flag.style.visibility = "visible";
        flag.alt = `${country} flag`;
        flag.src = `https://flagcdn.com/w40/${code}.png`;
    }

    function notify(message, isError = false) {
        let toast = root.querySelector(".store-toast");
        if (!toast) {
            toast = document.createElement("div");
            toast.className = "store-toast";
            toast.setAttribute("role", "status");
            toast.style.cssText = "position:fixed;right:24px;top:24px;z-index:99999;max-width:360px;padding:12px 18px;border-radius:8px;color:#fff;font:13px Segoe UI,Arial,sans-serif;box-shadow:0 5px 18px rgba(0,0,0,.18);opacity:0;transform:translateY(-8px);transition:opacity .2s,transform .2s;pointer-events:none";
            document.body.appendChild(toast);
        }
        toast.textContent = message;
        toast.style.background = isError ? "#b42332" : "#16845b";
        toast.style.opacity = "1";
        toast.style.transform = "translateY(0)";
        clearTimeout(toast._hideTimer);
        toast._hideTimer = setTimeout(() => {
            toast.style.opacity = "0";
            toast.style.transform = "translateY(-8px)";
        }, 3500);
    }

    function ensureStoreLookup() {
        let overlay = document.getElementById("storeLookupOverlay");
        if (overlay) return overlay;

        overlay = document.createElement("div");
        overlay.id = "storeLookupOverlay";
        overlay.innerHTML = `<div id="storeLookupDialog" class="erp-modal" role="dialog" aria-modal="true" aria-label="Store lookup">
            <iframe id="storeLookupFrame" title="Store lookup"></iframe>
        </div>`;
        overlay.addEventListener("click", event => {
            if (event.target === overlay) closeStoreLookup();
        });
        document.body.appendChild(overlay);
        return overlay;
    }

    function openStoreLookup() {
        const overlay = ensureStoreLookup();
        const frame = overlay.querySelector("#storeLookupFrame");
        // Resolve relative to the currently loaded Store Maintenance page.
        frame.src = new URL("store_list.html", document.baseURI).href;
        overlay.style.display = "flex";
    }

    function closeStoreLookup() {
        const overlay = document.getElementById("storeLookupOverlay");
        if (!overlay) return;
        const frame = overlay.querySelector("#storeLookupFrame");
        if (frame) frame.src = "about:blank";
        overlay.style.display = "none";
    }

    window.addEventListener("message", async event => {
        const data = event.data;
        if (data?.type === "store:lookup-close") {
            closeStoreLookup();
            return;
        }
        if (!data || data.type !== "store:selected" || !data.store) return;

        const selectedCode = String(data.store.code ?? data.store.Code ?? "").trim();
        if (!selectedCode) return;

        closeStoreLookup();
        const searchBox = $("storeSearch");
        searchBox.value = selectedCode;

        try {
            setBusy(true, "Loading selected store...");

            // Keep the navigation index in sync with the selected code, then
            // load that exact record. Do not re-run a description-based filter
            // against a possibly stale list from the maintenance endpoint.
            const index = stores.findIndex(store =>
                String(valueOf(store, "code") ?? "").trim().toLowerCase() === selectedCode.toLowerCase()
            );
            currentIndex = index;

            await loadDetails(selectedCode);
            updateNavigation();
        } catch (error) {
            notify(error.message || "Could not load the selected store.", true);
        } finally {
            setBusy(false);
        }
    });

    function askConfirmation(message) {
        return new Promise(resolve => {
            const overlay = document.createElement("div");
            overlay.style.cssText = "position:fixed;inset:0;z-index:100000;background:rgba(15,23,42,.35);display:flex;align-items:center;justify-content:center;padding:20px";
            const panel = document.createElement("div");
            panel.className = "erp-modal erp-modal--compact";
            panel.style.cssText = "background:#fff;border-radius:10px;padding:20px;box-shadow:0 12px 35px rgba(0,0,0,.22);font:13px Segoe UI,Arial,sans-serif;color:#1e293b";
            const text = document.createElement("div");
            text.textContent = message;
            text.style.cssText = "margin-bottom:20px;line-height:1.5";
            const actions = document.createElement("div");
            actions.style.cssText = "display:flex;justify-content:flex-end;gap:8px";
            const cancel = document.createElement("button");
            cancel.type = "button"; cancel.textContent = "Cancel";
            const yes = document.createElement("button");
            yes.type = "button"; yes.textContent = "Delete";
            [cancel, yes].forEach(btn => btn.style.cssText = "border:0;border-radius:6px;padding:8px 14px;cursor:pointer;font:13px Segoe UI,Arial,sans-serif");
            cancel.style.background = "#e9eef5"; cancel.style.color = "#334155";
            yes.style.background = "#b42332"; yes.style.color = "#fff";
            const finish = value => { overlay.remove(); resolve(value); };
            cancel.addEventListener("click", () => finish(false));
            yes.addEventListener("click", () => finish(true));
            overlay.addEventListener("click", event => { if (event.target === overlay) finish(false); });
            actions.append(cancel, yes); panel.append(text, actions); overlay.appendChild(panel);
            document.body.appendChild(overlay);
            cancel.focus();
        });
    }

    function ensureLoadingOverlay() {
        let overlay = document.getElementById("storeLoadingOverlay");
        if (overlay) return overlay;
        const style = document.createElement("style");
        style.textContent = `
            @keyframes storeLoadingSpin { to { transform: rotate(360deg); } }
            #storeLoadingOverlay { position:fixed; inset:0; z-index:200000; display:none;
                align-items:center; justify-content:center; padding:20px;
                background:rgba(20,32,52,.32); -webkit-backdrop-filter:blur(3px); backdrop-filter:blur(3px); }
            #storeLoadingOverlay .store-loading-card { width:min(245px,calc(100vw - 40px)); min-height:142px;
                box-sizing:border-box; display:flex; flex-direction:column; align-items:center;
                justify-content:center; gap:12px; padding:24px 20px; border-radius:15px;
                background:#fff; color:#172b4d; box-shadow:0 14px 38px rgba(15,23,42,.20);
                font-family:Segoe UI,Arial,sans-serif; text-align:center; }
            #storeLoadingOverlay .store-loading-spinner { width:32px; height:32px; border-radius:50%;
                border:3px solid #e7edf5; border-top-color:#d49a2a; border-right-color:#172b4d;
                animation:storeLoadingSpin .8s linear infinite; }
            #storeLoadingOverlay .store-loading-title { font-size:13px; font-weight:700; line-height:1.2; }
            #storeLoadingOverlay .store-loading-message { color:#71809a; font-size:11px; line-height:1.4; }
        `;
        document.head.appendChild(style);
        overlay = document.createElement("div");
        overlay.id = "storeLoadingOverlay";
        overlay.setAttribute("role", "status");
        overlay.setAttribute("aria-live", "polite");
        overlay.innerHTML = `<div class="store-loading-card">
            <div class="store-loading-spinner" aria-hidden="true"></div>
            <div class="store-loading-title">Please wait</div>
            <div class="store-loading-message">Loading store details...</div>
        </div>`;
        document.body.appendChild(overlay);
        return overlay;
    }

    function setBusy(value, message = "Loading store details...") {
        busy = value;
        const overlay = ensureLoadingOverlay();
        overlay.querySelector(".store-loading-message").textContent = message;
        overlay.style.display = value ? "flex" : "none";
        root.setAttribute("aria-busy", String(value));
        updateWriteButtons();
    }

    function activateTab(tabId) {
        tabs.forEach(tab => {
            const active = tab.dataset.tab === tabId;
            tab.classList.toggle("active", active);
            tab.setAttribute("aria-selected", String(active));
        });
        panels.forEach(panel => panel.classList.toggle("active", panel.id === tabId));
    }

    tabs.forEach(tab => tab.addEventListener("click", () => activateTab(tab.dataset.tab)));

    function buildPrefixFields() {
        const host = $("storePrefixFields");
        if (!host) return;
        const markup = prefixes.map(([label, field]) => {
            const id = `prefix_${field}`;
            return `<div class="st-prefix-row"><label for="${id}">${label}</label><input id="${id}" data-column="${field}"></div>`;
        }).join("");
        host.innerHTML = markup +
            '<div class="st-prefix-row"><label for="currencySymbol">Currency Symbol</label><input id="currencySymbol"></div>' +
            '<div class="st-prefix-row"><label for="baseCurrency">Base Currency</label><input id="baseCurrency"></div>' +
            '<div class="st-prefix-row"><label for="storeCulture">Culture</label><input id="storeCulture"></div>';
    }

    function buildLedgerFields() {
        const left = ["Sales", "Adjustments", "COS", "Inventory", "Count", "Purchase", "Cash", "Voucher", "Credit Card", "Supplier", "Supplier CB", "Tax Control", "Retained Income"];
        const right = ["EFT", "Cheque", "Cash-up", "Discount", "Snap Scan", "Zapper", "FNB QR", "Uber Eats", "GRN Control", "Customer", "Customer CB", "Cash Customer"];
        function markup(items, prefix) {
            return items.map((name, i) =>
                `<div class="st-field" style="grid-template-columns:78px 88px minmax(100px,1fr);gap:5px">
                    <label>${name}</label>
                    <input aria-label="${name} ledger account code" id="${prefix}Code${i}" placeholder="Code">
                    <input aria-label="${name} ledger account description" id="${prefix}Desc${i}" placeholder="Account description">
                </div>`).join("");
        }
        $("ledgerLeft").innerHTML = markup(left, "ledgerL");
        $("ledgerRight").innerHTML = markup(right, "ledgerR");
    }

    function clearForm() {
        root.querySelectorAll("input:not([type=checkbox]):not([type=file]), textarea").forEach(el => {
            if (el.id !== "storeSearch") el.value = "";
        });
        root.querySelectorAll('input[type="checkbox"]').forEach(el => el.checked = false);
        prefixes.forEach(([, field]) => {
            const el = root.querySelector(`[data-column="${field}"]`);
            if (el) el.value = "";
        });
        setValue("currencySymbol", "R");
        setValue("baseCurrency", "ZAR");
        setValue("storeCulture", "en-ZA");
        $("storeLatitude").value = "0";
        $("storeLongitude").value = "0";
        if ($("storeCountry")) $("storeCountry").value = "";
        updateCountryFlag();
        $("inventoryLinkRows").innerHTML =
            '<tr><td colspan="5" style="text-align:center;color:#71809a;padding:24px">No linked inventory items loaded.</td></tr>';
        root.querySelectorAll("#ledgerLeft input, #ledgerRight input").forEach(el => el.value = "");
    }

    function populate(record) {
        lastRecord = record;
        const code = valueOf(record, "code");
        setValue("storeCode", code);
        setValue("storeDescription", valueOf(record, "description"));

        Object.entries(textFields).forEach(([id, column]) => {
            if (id === "nfeCnpj") return; // CNPJ is displayed in the main store field.
            setValue(id, valueOf(record, column));
        });
        updateCountryFlag();
        Object.entries(numberFields).forEach(([id, column]) => setValue(id, valueOf(record, column)));

        setValue("internationalStore", valueOf(record, "foreign"));
        setValue("storeDisabled", valueOf(record, "disabled"));
        setValue("storeGroup", valueOf(record, "category"));
        setValue("ledgerStoreGroup", valueOf(record, "category"));
        setValue("linkStore", code);
        setValue("inventoryGroup", valueOf(record, "category"));

        prefixes.forEach(([, field]) => {
            const el = root.querySelector(`[data-column="${field}"]`);
            if (el) el.value = valueOf(record, field) ?? "";
        });

        // These columns exist in tblmultistore but do not have a dedicated control on this page.
        setValue("nfeCnpj", valueOf(record, "cnpj_number"));
        setValue("nfeState", valueOf(record, "ie_number"));
        setValue("nfeTaxRegime", valueOf(record, "tax_regime"));

        originalCode = code == null ? null : String(code);
        isNew = false;
        $("storeCode").readOnly = false;
        $("storeCode").disabled = true;
        $("storeCode").title = "Store code can only be entered when adding a new store.";
        updateNavigation();
    }

    function makePayload() {
        const code = getValue("storeCode");
        if (!code) throw new Error("Store code is required.");
        const payload = { code };

        Object.entries(textFields).forEach(([id, column]) => {
            if (id === "nfeCnpj") return;
            payload[column] = getValue(id);
        });
        Object.entries(numberFields).forEach(([id, column]) => {
            const raw = getValue(id);
            payload[column] = raw === "" ? 0 : Number(raw);
            if (!Number.isFinite(payload[column]))
                throw new Error(`${id} must be a valid number.`);
        });

        payload.foreign = getValue("internationalStore");
        payload.disabled = getValue("storeDisabled");
        payload.category = getValue("storeGroup");

        prefixes.forEach(([, field]) => {
            const el = root.querySelector(`[data-column="${field}"]`);
            if (el) payload[field] = el.value.trim();
        });

        if (!isNew) {
            for (const key of Object.keys(payload)) {
                if (counters.has(key) || (!capabilities.canEditRestrictedFields && restricted.has(key.toLowerCase()))) delete payload[key];
            }
        }
        // The API update uses the route code. Never change code in the update body.
        if (!isNew) delete payload.code;
        return payload;
    }

    function updateNavigation() {
        updateWriteButtons();
        const hasRows = stores.length > 0 && currentIndex >= 0;
        ["first", "previous"].forEach(a => {
            const b = root.querySelector(`[data-action="${a}"]`);
            if (b) b.disabled = !hasRows || currentIndex <= 0;
        });
        ["next", "last"].forEach(a => {
            const b = root.querySelector(`[data-action="${a}"]`);
            if (b) b.disabled = !hasRows || currentIndex >= stores.length - 1;
        });
    }

    async function loadList(preferredCode = null) {
        const result = await api("/list");
        stores = dataOf(result);
        const search = $("storeSearch").value.trim().toLowerCase();
        const filtered = stores.filter(s => {
            const code = String(valueOf(s, "code") ?? "").toLowerCase();
            const desc = String(valueOf(s, "description") ?? "").toLowerCase();
            return !search || code.includes(search) || desc.includes(search);
        });
        if (!filtered.length) {
            currentIndex = -1;
            clearForm();
            originalCode = null;
            lastRecord = null;
            isNew = false;
            updateNavigation();
            return;
        }
        const wanted = preferredCode ?? (currentIndex >= 0 ? valueOf(stores[currentIndex], "code") : null);
        let selected = wanted == null ? -1 : filtered.findIndex(s =>
            String(valueOf(s, "code")) === String(wanted));
        if (selected < 0) selected = 0;
        const selectedCode = valueOf(filtered[selected], "code");
        currentIndex = stores.findIndex(s => String(valueOf(s, "code")) === String(selectedCode));
        await loadDetails(selectedCode, false);
    }

    async function loadDetails(code, showErrors = true) {
        if (!code) return;
        try {
            const result = await api(`/details/${encodeURIComponent(code)}`);
            const record = result?.data ?? result;
            if (!record || typeof record !== "object") throw new Error("Store details were not returned.");
            populate(record);
        } catch (error) {
            if (showErrors) notify(error.message, true);
            throw error;
        }
    }

    async function save() {
        const payload = makePayload();
        if (isNew) {
            const result = await api("/create", { method: "POST", body: JSON.stringify(payload) });
            const savedCode = payload.code;
            await loadList(savedCode);
            notify(result?.message || "Store created successfully.");
        } else {
            // The form may already contain a loaded store even if the selection
            // tracker was reset by a module refresh. Recover the key from the
            // loaded record first, then from the disabled Store Code field.
            const selectedCode = originalCode ||
                (lastRecord ? valueOf(lastRecord, "code") : null) ||
                getValue("storeCode");

            if (!selectedCode) {
                throw new Error("Select an existing store before saving, or click Add to create a new store.");
            }

            const updateCode = String(selectedCode).trim();
            const result = await api(`/update/${encodeURIComponent(updateCode)}`, {
                method: "PUT", body: JSON.stringify(payload)
            });

            originalCode = updateCode;
            await loadList(updateCode);
            notify(result?.message || "Store updated successfully.");
        }
    }

    async function remove() {
        if (isNew || !originalCode) throw new Error("Select an existing store before deleting.");
        if (!await askConfirmation(`Delete store ${originalCode}? This action cannot be undone.`)) return;
        const result = await api(`/delete/${encodeURIComponent(originalCode)}`, { method: "DELETE" });
        stores = stores.filter(s => String(valueOf(s, "code")) !== originalCode);
        currentIndex = -1;
        await loadList();
        notify(result?.message || "Store deleted successfully.");
    }

    function startNew() {
        clearForm();
        isNew = true;
        originalCode = null;
        currentIndex = -1;
        $("storeCode").readOnly = false;
        $("storeCode").disabled = false;
        $("storeCode").title = "Enter a unique store code for the new store.";
        $("storeCode").focus();
        $("storeCode").select();
        updateNavigation();
    }

    async function reject() {
        if (isNew) {
            if (stores.length) { await loadList(); return; }
            else clearForm();
            isNew = false;
            originalCode = null;
            $("storeCode").readOnly = false;
            $("storeCode").disabled = true;
            $("storeCode").title = "Store code can only be entered when adding a new store.";
            return;
        }
        if (originalCode) await loadDetails(originalCode);
    }

    async function navigate(action) {
        if (!stores.length) return;
        const index = action === "first" ? 0 :
            action === "last" ? stores.length - 1 :
                action === "previous" ? Math.max(0, currentIndex - 1) :
                    Math.min(stores.length - 1, currentIndex + 1);
        const code = valueOf(stores[index], "code");
        currentIndex = index;
        await loadDetails(code);
    }

    function dispatchHostAction(action) {
        root.dispatchEvent(new CustomEvent(`store:${action}`, {
            bubbles: true, detail: { action, code: originalCode || getValue("storeCode") }
        }));
    }

    root.querySelectorAll("[data-action]").forEach(button => {
        button.addEventListener("click", async () => {
            if (busy) return;
            const action = button.dataset.action;
            try {
                if (action === "close") {
                    window.parent?.postMessage({ type: "backoffice:close-module", page: "StoreMaintenance" }, "*");
                    dispatchHostAction(action);
                } else if (action === "lookup") {
                    openStoreLookup();
                } else if (action === "add") startNew();
                else if (action === "save") {
                    setBusy(true);
                    await save();
                } else if (action === "delete") {
                    setBusy(true);
                    await remove();
                } else if (action === "reject") {
                    setBusy(true);
                    await reject();
                } else if (["first", "previous", "next", "last"].includes(action)) {
                    setBusy(true);
                    await navigate(action);
                } else if (action === "select-all" || action === "select-none") {
                    root.querySelectorAll("#inventoryLinkRows input[type=checkbox]")
                        .forEach(c => c.checked = action === "select-all");
                } else {
                    // These operations need their own tables/endpoints and are deliberately not faked.
                    dispatchHostAction(action);
                    notify(`${button.textContent.trim()} is not connected yet. It needs its own API/database implementation.`);
                }
            } catch (error) {
                notify(error.message || "An unexpected error occurred.", true);
            } finally {
                setBusy(false);
            }
        });
    });

    $("storeSearch").addEventListener("input", () => {
        const query = $("storeSearch").value.trim().toLowerCase();
        const matches = stores.filter(s =>
            String(valueOf(s, "code") ?? "").toLowerCase().includes(query) ||
            String(valueOf(s, "description") ?? "").toLowerCase().includes(query));
        if (!matches.length) {
            currentIndex = -1;
            updateNavigation();
            return;
        }
        const code = valueOf(matches[0], "code");
        currentIndex = stores.findIndex(s => String(valueOf(s, "code")) === String(code));
        loadDetails(code).catch(() => { });
    });

    $("storeCode").addEventListener("input", () => {
        if (isNew) $("storeCode").value = $("storeCode").value.trim().toUpperCase();
    });

    $("storeCountry").addEventListener("change", updateCountryFlag);

    function preview(inputId, previewId) {
        const input = $(inputId), previewBox = $(previewId);
        input.addEventListener("change", () => {
            previewBox.innerHTML = "";
            const files = [...input.files];
            if (!files.length) {
                previewBox.textContent = "No image selected";
                return;
            }
            files.forEach(file => {
                const img = document.createElement("img");
                img.src = URL.createObjectURL(file);
                img.alt = file.name;
                img.style.cssText = "max-width:100%;max-height:170px;object-fit:contain;margin:5px";
                previewBox.appendChild(img);
            });
        });
    }

    buildPrefixFields();
    buildLedgerFields();
    updateCountryFlag();
    preview("branchLogo", "branchLogoPreview");
    preview("branchImages", "branchImagesPreview");
    $("storeCode").readOnly = false;
    $("storeCode").disabled = true;

    clearForm();
    setBusy(true);
    (async () => {
        try { capabilities = await api("/capabilities") || {}; }
        catch (error) { notify("Store write permissions unavailable: " + error.message, true); }
        await loadList();
    })().catch(error => notify(error.message || "Could not load stores.", true))
        .finally(() => setBusy(false));
})();
