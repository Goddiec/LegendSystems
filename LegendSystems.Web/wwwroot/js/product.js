
/* ============================================================
   BACKOFFICE ERP - PRODUCT MAINTENANCE
   Tables:
       tblinventory
       tblmultistoretrn

   API:
       GET  /api/products?store=001&search=...&limit=100
       GET  /api/products/{itemCode}?store=001
       POST /api/products/save  (API checks item existence and inserts/updates)

   Events:
       storeChanged
       productLoaded
   ============================================================ */

(function () {
    "use strict";

    // Use the central API configuration from the host application.
    // Product maintenance may be displayed inside a same-origin iframe/modal.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.getApiHeaders !== "function" ||
        typeof API_HOST.apiFetch !== "function") {
        throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded before product.js.");
    }

    const API_BASE_URL = API_HOST.apiUrl("api")
        .replace(/\/+$/, "")
        .replace(/\/api$/i, "");
    const API_URL = `${API_BASE_URL}/api/products`;

    const state = {
        products: [],
        totalProducts: 0,
        pageOffset: 0,
        activeSearch: "",
        unresolvedSelections: new Map(),
        hideCostPrice: false,
        priceLists: null,
        priceListsPromise: null,
        currentIndex: -1,
        currentProduct: null,
        currentStore: "",
        searchTimer: null,
        requestController: null,
        loading: false,
        busyCount: 0,
        initialBusyRelease: null,
        imageChanged: false,
        deletedImage: false,
        financialPeriods: [],
        referralItems: [],
        lookupMode: "product",
        selectedReferralIndex: -1
    };

    const $ = id => document.getElementById(id);

    function setItemCodeEditable(editable) {
        const itemCode = $("itemCode");

        if (!itemCode) return;

        itemCode.disabled = !editable;
        itemCode.readOnly = false;

        itemCode.title = editable
            ? "Enter a new item code"
            : "Item code cannot be changed for an existing product";
    }

    // ========================================================
    // PRODUCT PAGE LOADING OVERLAY
    // ========================================================

    function updateProductBusyState(message) {
        const overlay = $("productLoadingOverlay");
        const page = $("productPage");
        const messageElement = $("productLoadingMessage");

        if (messageElement && message) {
            messageElement.textContent = message;
        }

        const busy = state.busyCount > 0;

        if (overlay) {
            overlay.classList.toggle("active", busy);
            overlay.setAttribute("aria-hidden", busy ? "false" : "true");
        }

        if (page) {
            page.inert = busy;
            page.setAttribute("aria-busy", busy ? "true" : "false");
        }
    }

    function beginProductBusy(message = "Please wait...") {
        state.busyCount++;
        updateProductBusyState(message);

        let finished = false;

        return function endProductBusy() {
            if (finished) return;
            finished = true;

            state.busyCount = Math.max(0, state.busyCount - 1);
            updateProductBusyState();
        };
    }

    // ========================================================
    // AUTHENTICATION
    // ========================================================

    function getStoreCode() {
        const store = $("store");
        if (!store || store.selectedIndex < 0) return "";

        const option = store.selectedOptions?.[0];
        const value = String(option?.value ?? "").trim();
        const text = String(option?.textContent ?? "").trim();

        // Store dropdowns normally use the store code as option.value.
        if (/^\d{3}$/.test(value)) return value;

        // Support dropdowns whose value contains the display text.
        const source = value || text;
        const match = source.match(/^\s*(\d{3})\b/);
        return match ? match[1] : "";
    }

    // ========================================================
    // API REQUEST
    // ========================================================

    async function apiRequest(url, options = {}) {
        const started = performance.now();
        const { method = "GET", body = null, signal } = options;

        // getApiHeaders() supplies both the current bearer token and the
        // selected company's database name in X-Company.
        const headers = API_HOST.getApiHeaders({
            ...(body !== null ? { "Content-Type": "application/json" } : {}),
            ...(options.headers || {})
        });

        const response = await API_HOST.apiFetch(url, {
            method,
            headers,
            cache: "no-store",
            signal,
            body: body !== null ? JSON.stringify(body) : undefined
        });

        const raw = await response.text();
        console.debug(`[Product timing] ${method} ${new URL(url, location.href).pathname}: ${Math.round(performance.now() - started)} ms; ${raw.length} characters`);
        let payload = {};
        if (raw) {
            try {
                payload = JSON.parse(raw);
            } catch {
                throw new Error(`The API returned an invalid response (HTTP ${response.status}).`);
            }
        }

        if (response.status === 401) {
            throw new Error("Your session has expired. Please log in again.");
        }
        if (response.status === 403) {
            throw new Error(payload.message || `Access denied (403): ${new URL(url, location.href).pathname}`);
        }
        if (!response.ok) {
            throw new Error(payload.message || `API error ${response.status}.`);
        }
        if (payload.success === false) {
            throw new Error(payload.message || "The product request failed.");
        }

        return payload;
    }

    // ========================================================
    // FINANCIAL PERIODS
    // ========================================================

    async function loadFinancialPeriods() {
        try {
            const result = await apiRequest(
                `${API_BASE_URL}/api/periods/current-year`
            );

            const periods = result.data?.periods;

            state.financialPeriods = Array.isArray(periods)
                ? periods
                : [];

            // The product may have loaded before the period descriptions.
            // Refresh the History tab once the financial periods arrive.
            const inventoryData = state.currentProduct?.inventory;
            const storeData = state.currentProduct?.store;

            if (inventoryData && storeData) {
                buildHistoryRows(inventoryData, storeData);
            }
        } catch (error) {
            // Keep the History tab usable with Period 01-13 labels
            // if period configuration is unavailable.
            console.warn("Financial periods could not be loaded:", error.message);
            state.financialPeriods = [];
        }
    }

    // ========================================================
    // GENERAL HELPERS
    // ========================================================

    function setValue(id, value) {
        const element = $(id);

        if (!element) return;

        if (value === null || value === undefined) {
            element.value = "";
            return;
        }

        if (element.type === "checkbox") {
            setCheckbox(id, value);
            return;
        }

        element.value = value;
    }

    function setCheckbox(id, value) {
        const element = $(id);

        if (!element) return;

        element.checked =
            value === true ||
            value === 1 ||
            value === "1" ||
            String(value).toUpperCase() === "Y";
    }

    function setDate(id, value) {
        const element = $(id);

        if (!element) return;

        if (!value) {
            element.value = "";
            return;
        }

        const date = String(value).substring(0, 10);

        element.value = date;
    }

    function getProductCurrencySettings() {
        const parameters =
            window.parent?.BackOfficeParameters ||
            window.BackOfficeParameters ||
            {};

        const getParameter = name => {
            const key = Object.keys(parameters).find(
                item => item.toLowerCase() === name.toLowerCase()
            );
            return key ? parameters[key] : null;
        };

        return {
            symbol: String(getParameter("CurrencySymbol") ?? "R").trim() || "R",
            culture: String(getParameter("culture_info") ?? "en-ZA").trim() || "en-ZA"
        };
    }

    function formatCompanyNumber(value) {
        const amount = Number(value ?? 0);
        const safeAmount = Number.isFinite(amount) ? amount : 0;
        const culture = getProductCurrencySettings().culture;

        try {
            return new Intl.NumberFormat(culture, {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(safeAmount);
        } catch {
            return new Intl.NumberFormat("en-ZA", {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(safeAmount);
        }
    }

    function formatCompanyMoney(value) {
        return `${getProductCurrencySettings().symbol}${formatCompanyNumber(value)}`;
    }

    function parseCompanyNumber(value) {
        let text = String(value ?? "").trim();
        if (!text) return 0;

        const settings = getProductCurrencySettings();
        if (settings.symbol) {
            text = text.split(settings.symbol).join("");
        }

        text = text.replace(/[\s\u00A0\u202F]/g, "");

        let decimalSeparator = ".";
        let groupSeparator = ",";

        try {
            const parts = new Intl.NumberFormat(settings.culture)
                .formatToParts(12345.6);
            decimalSeparator = parts.find(part => part.type === "decimal")?.value || ".";
            groupSeparator = parts.find(part => part.type === "group")?.value || ",";
        } catch {
            // Retain the en-ZA-compatible fallback separators.
        }

        if (decimalSeparator === ",") {
            if (text.includes(",")) {
                if (groupSeparator) {
                    text = text.split(groupSeparator).join("");
                }
                text = text.replace(",", ".");
            }
        } else if (groupSeparator) {
            text = text.split(groupSeparator).join("");
        }

        // Also accept a plain dot-decimal value typed into an input.
        const parsed = Number(text);
        return Number.isFinite(parsed) ? parsed : 0;
    }

    function formatMoney(value) {
        return formatCompanyNumber(value);
    }

    function formatProductCostFields() {
        const lastCost = $("lastCost");
        const averageCost = $("averageCost");
        if (state.hideCostPrice) {
            for (const field of [lastCost, averageCost]) {
                if (field) { field.value = "---.--"; field.readOnly = true; }
            }
            return;
        }
        if (lastCost) lastCost.readOnly = false;

        if (lastCost && document.activeElement !== lastCost) {
            lastCost.value = state.hideCostPrice ? "---.--" : formatCompanyMoney(parseCompanyNumber(lastCost.value));
        }

        if (averageCost) {
            averageCost.value = formatCompanyMoney(parseCompanyNumber(averageCost.value));
        }
    }

    function initialiseProductCostFormatting() {
        const lastCost = $("lastCost");
        const averageCost = $("averageCost");

        if (lastCost && !lastCost.dataset.currencyFormattingBound) {
            lastCost.dataset.currencyFormattingBound = "true";

            lastCost.addEventListener("focus", () => {
                if (!state.hideCostPrice) lastCost.value = formatCompanyNumber(parseCompanyNumber(lastCost.value));
            });

            lastCost.addEventListener("blur", () => {
                lastCost.value = state.hideCostPrice ? "---.--" : formatCompanyMoney(parseCompanyNumber(lastCost.value));
            });
        }

        if (averageCost) {
            averageCost.value = formatCompanyMoney(parseCompanyNumber(averageCost.value));
        }
    }

    function setStatus(message) {
        const status = document.querySelector(".p-status");

        if (status) {
            status.textContent = message;
        }
    }

    function showError(message) {
        console.error("Product Maintenance:", message);
        setStatus("● " + message);
    }

    function getBooleanValue(value) {
        return value === true ||
            value === 1 ||
            value === "1" ||
            String(value).toUpperCase() === "Y";
    }

    // ========================================================
    // DROPDOWN SELECTION
    // ========================================================

    function ensureFirstMainCategorySelected() {
        const select = $("comboCatMain");

        if (!select) return;

        // Remove the empty placeholder if another script adds it.
        Array.from(select.options).forEach(option => {
            if (
                !String(option.value).trim() &&
                option.textContent.trim().toLowerCase() === "select main category"
            ) {
                option.remove();
            }
        });

        // Preserve an existing selection.
        if (String(select.value).trim()) return;

        // Select the first available actual category.
        const firstCategory = Array.from(select.options).find(option =>
            !option.disabled && String(option.value).trim() !== ""
        );

        if (!firstCategory) return;

        select.value = firstCategory.value;

        // Trigger existing dependent-category loading.
        select.dispatchEvent(new Event("change", {
            bubbles: true
        }));
    }

    function setSelectValueWhenOptionExists(
        id,
        value,
        timeoutMs = 3000,
        signal
    ) {
        return new Promise(resolve => {
            const select = $(id);
            const target = String(value ?? "").trim();

            if (!select || !target || signal?.aborted) {
                resolve(false);
                return;
            }

            function trySelect() {
                const optionExists = Array.from(select.options).some(
                    option =>
                        String(option.value).trim() === target
                );

                if (!optionExists) return false;

                select.value = target;

                select.dispatchEvent(
                    new Event("change", {
                        bubbles: true
                    })
                );

                return true;
            }

            if (trySelect()) {
                resolve(true);
                return;
            }

            const observer = new MutationObserver(() => {
                if (signal?.aborted) { finish(false); return; }
                if (trySelect()) {
                    finish(true);
                }
            });

            observer.observe(select, {
                childList: true,
                subtree: true
            });

            function finish(ok) {
                observer.disconnect();
                clearTimeout(timer);
                signal?.removeEventListener("abort", abort);
                resolve(ok);
            }
            function abort() { finish(false); }
            const timer = setTimeout(() => {
                if (!signal?.aborted) {
                    console.warn(`Option ${target} was not found in #${id}`);
                    state.unresolvedSelections.set(id, target);
                }
                finish(false);
            }, timeoutMs);
            signal?.addEventListener("abort", abort, { once: true });
        });
    }

    // ========================================================
    // CLEAR FORM
    // ========================================================

    function clearForm() {
        const page = $("productPage");

        if (!page) return;

        page.querySelectorAll(
            "input:not([type=button]):not([type=radio]):not([type=file]), textarea"
        ).forEach(element => {

            if (element.type === "checkbox") {
                element.checked = false;
            } else if (element.id !== "store") {
                element.value = "";
            }
        });

        const commission = $("commissionGroup");
        if (commission) {
            for (const option of Array.from(commission.options)) {
                if (option.dataset.savedCommission === "true") option.remove();
            }
        }

        page.querySelectorAll("select").forEach(element => {
            if (element.id !== "store") {
                element.selectedIndex = 0;
            }
        });

        const physicalRadio = document.querySelector(
            'input[name="itemType"][value="physical"]'
        );

        if (physicalRadio) {
            physicalRadio.checked = true;
        }

        const preview = $("productImagePreview");
        const placeholder = $("imagePlaceholder");

        if (preview) {
            preview.removeAttribute("src");
            preview.style.display = "none";
        }

        if (placeholder) {
            placeholder.style.display = "block";
        }

        [
            "priceRows",
            "historyRows",
            "reorderRows",
            "referralRows",
            "recipeRows",
            "serialRows"
        ].forEach(id => {
            const element = $(id);

            if (element) {
                element.innerHTML = "";
            }
        });

        if ($("recipeTotal")) {
            $("recipeTotal").textContent = formatCompanyMoney(0);
        }

        state.referralItems = [];
        state.selectedReferralIndex = -1;
        if ($("isReferralsMainItem")) $("isReferralsMainItem").checked = false;
        renderReferralRows();

        if ($("productImageFile")) {
            $("productImageFile").value = "";
        }

        if ($("averageCost")) {
            $("averageCost").value = state.hideCostPrice ? "---.--" : formatCompanyMoney(0);
        }

        if (state.hideCostPrice) formatProductCostFields();
        for (const key of ["main", "sub", "last", "fourth"]) window.BackOfficeCategories.setSaved(key, null);
        state.unresolvedSelections.clear();
        state.currentProduct = null;
        state.imageChanged = false;
        state.deletedImage = false;

        // Keep the Prices and History grids visible when the form is cleared
        // or when the user starts a new product. They are rebuilt with
        // default values here and populated again when an existing product loads.
        buildPriceRows({});
        buildHistoryRows({}, {});

        setItemCodeEditable(true);
    }

    // ========================================================
    // LOAD PRODUCT LIST
    // ========================================================

    async function loadProductList(search = "", targetIndex = 0, anchor = "") {
        const storeCode = getStoreCode();

        if (!storeCode) {
            state.products = [];
            state.totalProducts = 0;
            state.pageOffset = 0;
            state.currentIndex = -1;
            clearForm();
            setStatus("● Select a store");
            return;
        }

        if (state.requestController) {
            state.requestController.abort();
        }

        const controller = new AbortController();
        state.requestController = controller;
        state.loading = true;
        const endBusy = beginProductBusy("Loading product list...");

        try {
            // ProductsController exposes GET /api/products and expects
            // the query parameter "store" (not "storeCode").
            const query = new URLSearchParams({
                store: storeCode,
                search: search,
                limit: "100",
                offset: String(Math.floor(Math.max(0, targetIndex) / 100) * 100)
            });

            if (anchor) query.set("anchor", anchor);
            const url = `${API_URL}?${query.toString()}`;

            setStatus("● Loading products...");

            const result = await apiRequest(url, {
                signal: controller.signal
            });

            if (state.requestController !== controller) return;

            if (getStoreCode() !== storeCode) return;

            const rows = result.data ?? result.items ?? result;
            state.products = Array.isArray(rows) ? rows : [];
            if (!Number.isSafeInteger(result.total) || !Number.isSafeInteger(result.offset)) {
                throw new Error("Product navigation requires the updated ProductsController.");
            }
            state.totalProducts = result.total;
            state.pageOffset = result.offset;
            state.activeSearch = search;

            state.currentStore = storeCode;

            if (state.products.length === 0) {
                state.currentIndex = -1;
                clearForm();
                setStatus("● No products found");
                return;
            }

            let index = Math.min(state.totalProducts - 1, Math.max(0, targetIndex));
            if (anchor) {
                const found = state.products.findIndex(p => String(p.item_code ?? p.itemCode ?? p.ItemCode ?? p.code).toUpperCase() === anchor.toUpperCase());
                if (found < 0) throw new Error("Selected product was not found in this store.");
                index = state.pageOffset + found;
            }
            await loadProductAt(index);

        } catch (error) {
            if (error.name !== "AbortError" && state.requestController === controller) {
                clearForm();
                state.currentIndex = -1;
                state.products = [];
                state.totalProducts = 0;
                state.pageOffset = 0;
                showError(error.message);
            }
        } finally {
            if (state.requestController === controller) {
                state.requestController = null;
                state.loading = false;
            }
            endBusy();
        }
    }

    // ========================================================
    // LOAD ONE PRODUCT
    // ========================================================

    async function loadProductAt(index) {
        if (index < 0 || index >= state.totalProducts) {
            return;
        }

        const storeCode = getStoreCode();
        if (index < state.pageOffset || index >= state.pageOffset + state.products.length) {
            return loadProductList(state.activeSearch, index);
        }
        const product = state.products[index - state.pageOffset];

        const itemCode =
            product.itemCode ??
            product.item_code ??
            product.ItemCode ??
            product.code;

        if (!itemCode || !storeCode) return;

        if (state.requestController) {
            state.requestController.abort();
        }

        const controller = new AbortController();

        state.requestController = controller;
        state.loading = true;
        const endBusy = beginProductBusy("Loading product details...");

        try {
            setStatus("● Loading product...");

            const url =
                `${API_URL}/${encodeURIComponent(itemCode)}` +
                `?store=${encodeURIComponent(storeCode)}`;

            const result = await apiRequest(url, {
                signal: controller.signal
            });

            if (state.requestController !== controller) return;

            if (getStoreCode() !== storeCode) return;

            if (!result.data ||
                !result.data.inventory ||
                !result.data.store) {

                throw new Error(
                    "Invalid product details response."
                );
            }

            state.hideCostPrice = result.data.hideCostPrice === true;
            state.currentIndex = index;
            state.currentProduct = result.data;

            await populateProduct(
                result.data.inventory,
                result.data.store, controller.signal
            );

            if (controller.signal.aborted || state.requestController !== controller) return;

            // populateProduct clears the form first, so restore the
            // loaded record after the controls have been populated.
            state.currentProduct = result.data;

            // Restore the main-item referral flag directly from tblinventory
            // first, then load the linked rows from tblproductattributes.
            // This keeps the checkbox correct even if the recommendations
            // endpoint returns an empty list.
            const referralFlag = Number(
                result.data.inventory.referral ??
                result.data.inventory.Referral ??
                0
            ) === 1;
            if ($("isReferralsMainItem")) {
                $("isReferralsMainItem").checked = referralFlag;
            }

            await loadReferralItems(itemCode, controller.signal);
            if (state.requestController !== controller) return;

            // A product has been successfully loaded.
            // Disable Item Code.
            setItemCodeEditable(true);

            const itemCodeControl = $("itemCode");

            if (itemCodeControl) {
                itemCodeControl.disabled = true;
            }

            setStatus(
                `● Product ${index + 1} of ${state.totalProducts}`
            );

            document.dispatchEvent(
                new CustomEvent("productLoaded", {
                    detail: {
                        itemCode,
                        storeCode,
                        product: result.data
                    }
                })
            );

        } catch (error) {
            if (error.name !== "AbortError" && state.requestController === controller) {
                clearForm();
                state.currentIndex = -1;
                showError(error.message);
            }
        } finally {
            if (state.requestController === controller) {
                state.requestController = null;
                state.loading = false;
            }
            endBusy();
        }
    }

    // ========================================================
    // POPULATE PRODUCT CONTROLS
    // ========================================================

    async function populateProduct(i, m, signal) {

        // Clear the previous product first.
        clearForm();

        // ----------------------------------------------------
        // MAIN PRODUCT DETAILS - tblinventory
        // ----------------------------------------------------

        const inventoryFields = {
            item_code: "itemCode",
            description_1: "description1",
            description_2: "description2",
            barcode: "barcode",
            unit_size: "unit",
            bin_number: "binNumber",
            net_mass: "netMass",

            user_define_1: "userDefine1",
            user_define_2: "userDefine2",
            user_define_3: "userDefine3",
            user_define_4: "userDefine4",
            user_define_5: "userDefine5",

            max_discount: "maxDiscount",
            shelf_life: "shelfLife",
            row_num: "rowNumber",
            shelf_num: "shelfNumber",

            item_classification: "classification",

            unit_weight: "weight",
            unit_length: "length",
            unit_width: "width",
            unit_height: "height",

            cbm_per_unit: "cbm",
            min_order_qty: "moq",
            full_container_qty: "fcq",
            hs_code: "hsCode",

            special_type: "specialType",

            single_item: "recipeCode"
        };

        Object.entries(inventoryFields).forEach(
            ([field, id]) => {
                if (i[field] !== undefined) {
                    setValue(id, i[field]);
                }
            }
        );

        setItemCodeEditable(false);
        // Commodity code is separate from classification.
        // The current HTML has no separate commodity-code control.
        // Do not put commodity_code into classification.

        // ----------------------------------------------------
        // MAIN CATEGORY
        // ----------------------------------------------------

        const selectStarted = performance.now();
        const select = (id, value) => setSelectValueWhenOptionExists(id, value, 3000, signal);
        const categories = window.BackOfficeCategories;
        categories.setSaved("main", i.category_main);
        categories.setSaved("sub", i.category_sub);
        categories.setSaved("last", i.category_last);
        categories.setSaved("fourth", i.cate_Four ?? i.cate_four);
        const priceListsReady = loadPriceLists().catch(error => {
            console.warn("Price lists unavailable:", error.message);
        });
        // Commission group is display-only in the current save contract.
        // Preserve historical codes without delaying or blocking unrelated saves.
        const commission = $("commissionGroup");
        if (commission) {
            for (const option of Array.from(commission.options)) {
                if (option.dataset.savedCommission === "true") option.remove();
            }
            const code = String(i.comm_group ?? "").trim();
            if (!Array.from(commission.options).some(option => option.value === code)) {
                const option = new Option(code ? `${code} - Saved group (lookup unavailable)` : "Not assigned", code);
                option.dataset.savedCommission = "true";
                commission.add(option);
            }
            commission.value = code;
        }
        await Promise.all([
            select("salesVat", i.sales_tax_type),
            select("purchaseVat", i.purchase_tax_type),
            select("productGroup", m.group_num)
        ]);
        if (signal?.aborted) return;
        console.debug(`[Product timing] Dropdowns: ${Math.round(performance.now() - selectStarted)} ms`);

        // ----------------------------------------------------
        // CHECKBOXES - tblinventory
        // ----------------------------------------------------

        const inventoryChecks = {
            blocked: "blocked",
            allow_tax: "vatExempt",
            return_only: "returnOnly",
            recipe_item: "recipeItem",
            commission_item: "commissionItem",
            weight_pos: "weighedAtPos",
            serial_item: "serialItem",
            hide_lookup: "hideLookup",
            hide_look_up: "hideLookup",
            print_kitchen: "printKitchen",
            allow_fraction: "allowFractions",
            delivery_item: "deliveryItem",
            scale_item: "scaleItem",
            lot_item: "lotTracked",
            open_item: "changeWhileInvoicing"
        };

        Object.entries(inventoryChecks).forEach(
            ([field, id]) => {
                if (i[field] !== undefined) {
                    setCheckbox(id, i[field]);
                }
            }
        );

        // UseRecipe is Y/N. It is not the recipe_item checkbox.
        if (i.UseRecipe !== undefined) {
            setCheckbox(
                "recipeItem",
                i.recipe_item
            );
        }

        // Expiry required is a select, not a checkbox.
        if (i.expiry_item !== undefined && $("expiryRequired")) {
            $("expiryRequired").value =
                getBooleanValue(i.expiry_item)
                    ? "Yes"
                    : "No";
        }

        // ----------------------------------------------------
        // PHYSICAL / SERVICE RADIO
        // ----------------------------------------------------

        const physicalRadio = document.querySelector(
            'input[name="itemType"][value="physical"]'
        );

        const serviceRadio = document.querySelector(
            'input[name="itemType"][value="service"]'
        );

        if (physicalRadio && serviceRadio) {
            const physical = getBooleanValue(i.physical_item);

            physicalRadio.checked = physical;
            serviceRadio.checked = !physical;
        }

        // ----------------------------------------------------
        // DATES - tblinventory
        // ----------------------------------------------------

        setDate("creationDate", i.c_date);
        setDate("modifiedDate", i.m_date);
        setDate("expiryDate", i.exipiry_date);

        // ----------------------------------------------------
        // STORE GROUP
        // ----------------------------------------------------



        // ----------------------------------------------------
        // STORE-SPECIFIC DATA - tblmultistoretrn
        // ----------------------------------------------------

        const storeFields = {
            last_purchase_amnt: "lastCost",
            cost_this_13: "averageCost",
            reorder_min: "minimum",
            reorder_max: "maximum"
        };

        Object.entries(storeFields).forEach(
            ([field, id]) => {
                if (m[field] !== undefined) {
                    setValue(id, m[field]);
                }
            }
        );

        formatProductCostFields();

        // Last purchase and last sale dates.
        setDate("lastPurchase", m.last_purchase_date);
        setDate("lastInvoiced", m.last_sale_date);

        // ----------------------------------------------------
        // SPECIAL PRICE SETTINGS
        // ----------------------------------------------------

        // Special type belongs to tblinventory.
        setValue("specialType", i.special_type);

        // Special dates: use inventory special dates.
        // If the store record has separate special dates,
        // those take precedence.
        setDate(
            "specialFrom",
            m.special_date_from ?? i.special_from
        );

        setDate(
            "specialTo",
            m.special_date_to ?? i.special_to
        );

        // ----------------------------------------------------
        // IMAGE
        // ----------------------------------------------------

        displayProductImage(i.image);

        // ----------------------------------------------------
        // PRICE TABLE
        // ----------------------------------------------------

        // Load price-list descriptions from tblpricelist.
        // If the endpoint fails, retain the standard Price 1-10 labels
        // so the rest of product maintenance can still load.
        await priceListsReady;
        if (signal?.aborted) return;

        buildPriceRows(m);
        updateAllInclusivePrices();

        // ----------------------------------------------------
        // HISTORY TABLE
        // ----------------------------------------------------

        buildHistoryRows(i, m);

        // ----------------------------------------------------
        // REORDER TABLE
        // ----------------------------------------------------

        buildReorderRows(m);

        // ----------------------------------------------------
        // OTHER FIELDS NOT AVAILABLE IN THE SUPPLIED TABLES
        // ----------------------------------------------------

        // The following controls require separate database
        // tables or columns not present in the supplied schemas:
        //
        // countryOrigin
        // supplier referral records
        // recipeDescription / recipeQuantity / recipeCost
        // lotPrefix / expiryWarning
        // userDefine6
        // serialRows
        // nfeCode / ncmCode / cestCode / taxGroup / originCode
        // ESL ID / ESL template / kitchen printer
        // onHand / salesOrder / purchaseOrder
        //
        // These are intentionally not assigned invented values.

        // Product details have been successfully populated.
        // Lock the item code for existing products.
        setItemCodeEditable(false);
    }

    // ========================================================
    // PRICE LIST API
    // ========================================================

    async function loadPriceLists() {
        if (Array.isArray(state.priceLists)) {
            return state.priceLists;
        }

        if (state.priceListsPromise) {
            return state.priceListsPromise;
        }

        state.priceListsPromise = (async () => {
            const result = await apiRequest(`${API_URL}/price-list`);
            const rows = result.data ?? result.items ?? [];

            state.priceLists = Array.isArray(rows)
                ? rows.slice().sort((a, b) =>
                    Number(a.id ?? a.Id ?? 0) - Number(b.id ?? b.Id ?? 0)
                )
                : [];

            return state.priceLists;
        })();

        try {
            return await state.priceListsPromise;
        } catch (error) {
            state.priceListsPromise = null;
            throw error;
        }
    }

    // ========================================================
    // VAT-BASED PRICE CALCULATIONS
    // ========================================================

    function getSelectedSalesVatRate() {
        const salesVat = $("salesVat");

        // VAT dropdown is populated asynchronously by vat.js.
        if (!salesVat || salesVat.disabled || salesVat.selectedIndex < 0) {
            return null;
        }

        const selectedOption = salesVat.options[salesVat.selectedIndex];
        if (!selectedOption || !selectedOption.value) {
            return null;
        }

        if ($("vatExempt")?.checked) {
            return 0;
        }

        const taxValue = Number(selectedOption.dataset.taxValue ?? 0);
        return Number.isFinite(taxValue) ? taxValue : 0;
    }

    function updateInclusivePrice(priceNumber) {
        const rate = getSelectedSalesVatRate();
        if (rate === null) return;

        const exclusiveInput = $(`sellingPrice${priceNumber}`);
        const inclusiveInput = $(`sellingInclusive${priceNumber}`);

        if (!exclusiveInput || !inclusiveInput) return;

        const exclusive = decimalValue(`sellingPrice${priceNumber}`);
        const inclusive = exclusive * (1 + rate / 100);

        inclusiveInput.textContent = formatCompanyMoney(inclusive);
    }

    function updateExclusivePrice(priceNumber, row) {
        const rate = getSelectedSalesVatRate();
        if (rate === null) return;

        const exclusiveInput = $(`sellingPrice${priceNumber}`);
        const inclusiveInput = $(`sellingInclusive${priceNumber}`);

        if (!exclusiveInput || !inclusiveInput) return;

        const inclusive = decimalValue(`sellingInclusive${priceNumber}`);
        const exclusive = inclusive / (1 + rate / 100);

        exclusiveInput.textContent = formatCompanyMoney(exclusive);

        // GP and markup are based on the exclusive selling price.
        if (row) {
            if (typeof row.__updatePriceCalculations === "function") {
                row.__updatePriceCalculations(row, exclusive);
            }
        }
    }

    function updateSpecialInclusivePrice() {
        const rate = getSelectedSalesVatRate();
        if (rate === null) return;

        const exclusiveInput = $("specialPriceExclusive");
        const inclusiveInput = $("specialPriceInclusive");
        if (!exclusiveInput || !inclusiveInput) return;

        const exclusive = decimalValue("specialPriceExclusive");
        inclusiveInput.textContent = formatCompanyMoney(exclusive * (1 + rate / 100));
    }

    function updateSpecialExclusivePrice() {
        const rate = getSelectedSalesVatRate();
        if (rate === null) return;

        const exclusiveInput = $("specialPriceExclusive");
        const inclusiveInput = $("specialPriceInclusive");
        if (!exclusiveInput || !inclusiveInput) return;

        const inclusive = decimalValue("specialPriceInclusive");
        exclusiveInput.textContent = formatCompanyMoney(inclusive / (1 + rate / 100));
    }

    function updateAllInclusivePrices() {
        for (let n = 1; n <= 10; n++) {
            updateInclusivePrice(n);
        }
        updateSpecialInclusivePrice();
    }

    function initialisePriceVatEvents() {
        // vat.js dispatches this after the VAT dropdowns are populated.
        document.addEventListener("vatLoaded", function () {
            updateAllInclusivePrices();
        });

        // vat.js dispatches this when the user changes Sales VAT.
        document.addEventListener("salesVatChanged", function () {
            updateAllInclusivePrices();
        });

        const vatExempt = $("vatExempt");
        if (vatExempt) {
            vatExempt.addEventListener("change", updateAllInclusivePrices);
        }

        // Product may be loaded after vat.js has already finished.
        const salesVat = $("salesVat");
        if (salesVat) {
            salesVat.addEventListener("change", updateAllInclusivePrices);
        }
    }

    // ========================================================
    // PRICE TABLE
    // ========================================================

    function buildPriceRows(m) {
        const tbody = $("priceRows");
        if (!tbody) return;

        tbody.innerHTML = "";
        const cost = Number(m.cost_last || 0);

        function createEditableCell(id, value, label, className = "") {
            const cell = document.createElement("td");
            cell.id = id;
            cell.className = `price-grid-editable ${className}`.trim();
            cell.contentEditable = "true";
            cell.setAttribute("role", "textbox");
            cell.setAttribute("aria-label", label);
            cell.setAttribute("inputmode", "decimal");
            cell.setAttribute("spellcheck", "false");
            cell.dataset.numeric = "true";
            cell.textContent = formatCompanyMoney(value);
            cell.title = `Click to edit ${label}`;

            cell.addEventListener("focus", () => {
                const current = parseCompanyNumber(cell.textContent);
                cell.textContent = formatCompanyNumber(current);
                if (current === 0) {
                    const selection = window.getSelection();
                    const range = document.createRange();
                    range.selectNodeContents(cell);
                    selection.removeAllRanges();
                    selection.addRange(range);
                }
            });

            cell.addEventListener("input", () => {
                cell.classList.add("price-grid-dirty");
                if (typeof cell.__onValueChanged === "function") {
                    cell.__onValueChanged();
                }
            });

            cell.addEventListener("keydown", event => {
                if (event.key === "Enter") {
                    event.preventDefault();
                    cell.blur();
                }
            });

            cell.addEventListener("blur", () => {
                const raw = cell.textContent.trim();
                const parsed = raw === "" ? 0 : parseCompanyNumber(raw);
                cell.textContent = formatCompanyMoney(parsed);
                cell.classList.remove("price-grid-dirty");
                if (typeof cell.__onValueChanged === "function") {
                    cell.__onValueChanged();
                }
            });

            return cell;
        }

        function updateCalculatedCells(row, exclusiveValue) {
            if (state.hideCostPrice) {
                for (const selector of [".price-gp-percent", ".price-gp-amount", ".price-markup"]) {
                    row.querySelector(selector).textContent = "---.--";
                }
                return;
            }
            const exclusive = Number(exclusiveValue || 0);
            const gpAmount = exclusive - cost;
            const gpPercent = exclusive > 0 ? (gpAmount / exclusive) * 100 : 0;
            const markup = cost > 0 ? (gpAmount / cost) * 100 : 0;

            row.querySelector(".price-gp-percent").textContent = gpPercent.toFixed(2) + "%";
            row.querySelector(".price-gp-amount").textContent = formatCompanyMoney(gpAmount);
            row.querySelector(".price-markup").textContent = markup.toFixed(2) + "%";
        }

        for (let n = 1; n <= 10; n++) {
            const exclusive = Number(m[`selling_excl_${n}`] || 0);
            const inclusive = Number(m[`selling_incl_${n}`] || 0);
            const row = document.createElement("tr");
            row.className = "price-list-row";
            row.__updatePriceCalculations = updateCalculatedCells;

            const priceList = state.priceLists?.[n - 1];
            const priceDescription = priceList?.description ?? priceList?.Description ?? `Price ${n}`;

            const descriptionCell = document.createElement("td");
            descriptionCell.className = "price-description";
            descriptionCell.textContent = String(priceDescription).trim() || `Price ${n}`;
            row.appendChild(descriptionCell);

            const exclusiveCell = createEditableCell(
                `sellingPrice${n}`, exclusive, `${priceDescription} exclusive price`
            );
            const inclusiveCell = createEditableCell(
                `sellingInclusive${n}`, inclusive, `${priceDescription} inclusive price`
            );

            exclusiveCell.__onValueChanged = () => {
                updateCalculatedCells(row, decimalValue(`sellingPrice${n}`));
                updateInclusivePrice(n);
            };
            inclusiveCell.__onValueChanged = () => updateExclusivePrice(n, row);

            row.appendChild(exclusiveCell);
            row.appendChild(inclusiveCell);

            const gpPercentCell = document.createElement("td");
            gpPercentCell.className = "price-calculated price-gp-percent";
            row.appendChild(gpPercentCell);

            const gpAmountCell = document.createElement("td");
            gpAmountCell.className = "price-calculated price-gp-amount";
            row.appendChild(gpAmountCell);

            const markupCell = document.createElement("td");
            markupCell.className = "price-calculated price-markup";
            row.appendChild(markupCell);

            updateCalculatedCells(row, exclusive);
            tbody.appendChild(row);
        }

        // Special Price remains part of the same compact grid.
        const specialRow = document.createElement("tr");
        specialRow.className = "price-special-row";

        const specialDescription = document.createElement("td");
        specialDescription.className = "price-description";
        specialDescription.textContent = "Special Price";
        specialRow.appendChild(specialDescription);

        const specialExclusive = createEditableCell(
            "specialPriceExclusive", m.special_price_excl, "Special price exclusive"
        );
        const specialInclusive = createEditableCell(
            "specialPriceInclusive", m.special_price_incl, "Special price inclusive"
        );
        specialExclusive.__onValueChanged = updateSpecialInclusivePrice;
        specialInclusive.__onValueChanged = updateSpecialExclusivePrice;
        specialRow.appendChild(specialExclusive);
        specialRow.appendChild(specialInclusive);

        for (let i = 0; i < 3; i++) {
            const calculatedCell = document.createElement("td");
            calculatedCell.className = "price-calculated";
            calculatedCell.textContent = "—";
            specialRow.appendChild(calculatedCell);
        }

        tbody.appendChild(specialRow);
    }

    // ========================================================
    // HISTORY TABLE
    // ========================================================

    function buildHistoryRows(i, m) {
        const tbody = $("historyRows");
        const totals = $("historyTotals");

        if (!tbody) return;

        tbody.innerHTML = "";
        if (totals) totals.innerHTML = "";

        let totalPurchaseQty = 0;
        let totalAdjustQty = 0;
        let totalSalesQty = 0;
        let totalSalesValue = 0;
        let weightedCostTotal = 0;
        let weightedCostQty = 0;

        // Opening stock is displayed in the Adjust Qty column only.
        // These fields come from the store-specific tblmultistoretrn data.
        // Prefer the store-specific values; fall back to inventory values
        // if a field is not present in tblmultistoretrn.
        const openingQty =
            Number(m.opening_qty ?? i.opening_qty ?? 0) +
            Number(m.qty_buy_last ?? i.qty_buy_last ?? 0) +
            Number(m.qty_adjust_last ?? i.qty_adjust_last ?? 0) -
            Number(m.qty_sell_last ?? i.qty_sell_last ?? 0);

        const openingRow = document.createElement("tr");
        openingRow.className = "history-opening-row";

        const openingValues = [
            "Opening",
            "—",
            formatMoney(openingQty),
            "—",
            formatMoney(openingQty),
            "",
            ""
        ];

        openingValues.forEach(value => {
            const td = document.createElement("td");
            td.textContent = value;
            openingRow.appendChild(td);
        });

        tbody.appendChild(openingRow);

        // Include the Opening quantity in the Adjust Qty total because
        // the Opening row displays its quantity in the Adjust Qty column.
        totalAdjustQty += openingQty;

        const periodsByNumber = new Map(
            state.financialPeriods.map(period => [
                Number(period.periodNumber),
                period
            ])
        );

        // Opening stock is the starting SOH. Each financial period carries
        // the previous period's closing SOH forward.
        let runningStockOnHand = openingQty;

        for (let n = 1; n <= 13; n++) {
            const suffix = String(n).padStart(2, "0");
            const period = periodsByNumber.get(n);

            const purchaseQty = Number(m[`qty_buy_this_${suffix}`] || 0);
            const adjustQty = Number(m[`qty_adjust_this_${suffix}`] || 0);
            const salesQty = Number(m[`qty_sell_this_${suffix}`] || 0);
            const averageCost = Number(m[`cost_this_${suffix}`] || 0);
            const salesValue = Number(m[`amnt_sell_this_${suffix}`] || 0);

            // Closing SOH = previous SOH + purchases + adjustments - sales.
            runningStockOnHand += purchaseQty + adjustQty - salesQty;

            totalPurchaseQty += purchaseQty;
            totalAdjustQty += adjustQty;
            totalSalesQty += salesQty;
            totalSalesValue += salesValue;

            // Average cost is not additive. Calculate a weighted average
            // using the purchase quantity for each period.
            if (purchaseQty > 0 && averageCost > 0) {
                weightedCostTotal += purchaseQty * averageCost;
                weightedCostQty += purchaseQty;
            }

            const row = document.createElement("tr");
            const periodCell = document.createElement("td");

            periodCell.textContent = period?.description?.trim()
                ? period.description.trim()
                : `Period ${suffix}`;

            if (period?.startDate && period?.endDate) {
                periodCell.title = `${period.startDate} to ${period.endDate}`;
            }

            row.appendChild(periodCell);

            [
                purchaseQty,
                adjustQty,
                salesQty,
                runningStockOnHand,
                averageCost,
                salesValue
            ].forEach((value, index) => {
                const td = document.createElement("td");

                if (index === 4 && state.hideCostPrice) {
                    td.textContent = "---.--";
                } else if (value === null) {
                    td.textContent = "—";
                } else {
                    td.textContent = index >= 4
                        ? formatCompanyMoney(value)
                        : formatMoney(value);
                }

                if (index < 4 && String(i.item_code ?? "").trim()) {
                    const button = document.createElement("button");
                    button.type = "button";
                    button.className = "history-drill-link";
                    button.textContent = td.textContent;
                    const drillType = ["purchase", "adjust", "sales", "onhand"][index];
                    button.title = drillType === "onhand" ? `View all stock movements for period ${suffix}` : `View ${drillType} transactions for period ${suffix}`;
                    button.addEventListener("click", () => {
                        const itemCode = $("itemCode").value.trim();
                        const storeCode = getStoreCode();
                        if (!itemCode || !storeCode || itemCode !== String(i.item_code ?? "").trim()) {
                            alert("Please select a saved product and store first.");
                            return;
                        }
                        API_HOST.postMessage({type: "BACKOFFICE_ITEM_HISTORY", itemCode, storeCode, periodNumber: n, drillType}, location.origin);
                    });
                    td.replaceChildren(button);
                    td.style.cursor = "pointer";
                    td.addEventListener("click", event => { if (!button.contains(event.target)) button.click(); });
                }
                row.appendChild(td);
            });

            tbody.appendChild(row);
        }

        if (totals) {
            const weightedAverageCost = weightedCostQty > 0
                ? weightedCostTotal / weightedCostQty
                : 0;

            const totalRow = document.createElement("tr");
            totalRow.className = "history-total-row";

            [
                "TOTAL",
                formatMoney(totalPurchaseQty),
                formatMoney(totalAdjustQty),
                formatMoney(totalSalesQty),
                formatMoney(runningStockOnHand),
                state.hideCostPrice ? "---.--" : formatCompanyMoney(weightedAverageCost),
                formatCompanyMoney(totalSalesValue)
            ].forEach(value => {
                const td = document.createElement("td");
                td.textContent = value;
                totalRow.appendChild(td);
            });

            totals.appendChild(totalRow);
        }
    }

    // ========================================================
    // REORDER TABLE
    // ========================================================

    function buildReorderRows(m) {
        const tbody = $("reorderRows");

        if (!tbody) return;

        tbody.innerHTML = "";

        const row = document.createElement("tr");

        [
            m.store_code ?? "",
            formatMoney(m.reorder_min),
            formatMoney(m.reorder_max),
            "—",
            "—"
        ].forEach(value => {
            const td = document.createElement("td");
            td.textContent = value ?? "";
            row.appendChild(td);
        });

        tbody.appendChild(row);

        // These require stock balance / order aggregation data.
        setValue("onHand", "");
        setValue("salesOrder", "");
        setValue("purchaseOrder", "");
    }

    // ========================================================
    // PRODUCT IMAGE
    // ========================================================

    function displayProductImage(imageData) {
        const preview = $("productImagePreview");
        const placeholder = $("imagePlaceholder");

        if (!preview || !placeholder) return;

        if (!imageData) {
            preview.removeAttribute("src");
            preview.style.display = "none";
            placeholder.style.display = "block";
            return;
        }

        let base64 = imageData;

        if (Array.isArray(imageData)) {
            let binary = "";

            for (let i = 0; i < imageData.length; i++) {
                binary += String.fromCharCode(imageData[i]);
            }

            base64 = btoa(binary);
        }

        if (typeof base64 !== "string") {
            preview.removeAttribute("src");
            preview.style.display = "none";
            placeholder.style.display = "block";
            return;
        }

        // Handle a value that already contains a data URL.
        if (base64.startsWith("data:image/")) {
            preview.src = base64;
        } else {
            preview.src =
                `data:image/jpeg;base64,${base64}`;
        }

        preview.style.display = "block";
        placeholder.style.display = "none";
    }


    // ========================================================
    // SAVE PRODUCT
    // ========================================================

    function controlValue(id, fallback = "") {
        const element = $(id);
        return element ? String(element.value ?? "").trim() : fallback;
    }

    function decimalValue(id, fallback = 0) {
        const element = $(id);
        if (!element) return fallback;

        // Price cells are editable grid cells (contenteditable), not textboxes.
        const sourceValue = element.isContentEditable
            ? element.textContent
            : element.value;

        const raw = String(sourceValue ?? "").trim();
        if (raw === "") return 0;

        const value = parseCompanyNumber(raw);
        if (!Number.isFinite(value)) {
            throw new Error(`Please enter a valid number for ${id}.`);
        }
        return value;
    }

    function checkboxValue(id, fallback = 0) {
        const element = $(id);
        return element ? (element.checked ? 1 : 0) : fallback;
    }

    function radioValue(name, value, fallback = 0) {
        const element = document.querySelector(
            `input[name="${name}"][value="${value}"]`
        );
        if (!element) return fallback;

        const selected = document.querySelector(
            `input[name="${name}"]:checked`
        );
        return selected ? (selected.value === value ? 1 : 0) : fallback;
    }

    function getPriceValues() {
        const values = {};
        for (let n = 1; n <= 10; n++) {
            values[`Price${n}`] = decimalValue(`sellingPrice${n}`);
            values[`PriceIncl${n}`] = decimalValue(`sellingInclusive${n}`);
        }

        values.SpecialPriceExcl = decimalValue("specialPriceExclusive");
        values.SpecialPriceIncl = decimalValue("specialPriceInclusive");

        return values;
    }

    function buildCreatePayload() {
        const itemCode = controlValue("itemCode");
        const description1 = controlValue("description1");
        const storeCode = getStoreCode();
        const groupNum = controlValue("productGroup");

        if (!itemCode) throw new Error("Item Code is required.");
        if (itemCode.length > 20) throw new Error("Item Code cannot exceed 20 characters.");
        if (!description1) throw new Error("Description 1 is required.");
        if (description1.length > 100) throw new Error("Description 1 cannot exceed 100 characters.");
        if (!storeCode) throw new Error("Please select a store.");
        if (!groupNum) throw new Error("Please select a product group.");

        return {
            ItemCode: itemCode,
            Description1: description1,
            Description2: controlValue("description2"),
            Barcode: controlValue("barcode"),
            UnitSize: controlValue("unit"),
            CategoryMain: controlValue("comboCatMain"),
            CategorySub: controlValue("comboCatSub"),
            CategoryLast: controlValue("comboCatLast"),
            CategoryFour: controlValue("comboCatFourth", "001"),
            RowNumber: controlValue("rowNumber"),
            ShelfNumber: controlValue("shelfNumber"),
            ShelfLife: decimalValue("shelfLife", 0),
            StoreCode: storeCode,
            GroupNum: groupNum
        };
    }

    function buildUpdatePayload() {
        const currentInventory = state.currentProduct?.inventory || {};
        const currentStore = state.currentProduct?.store || {};

        const itemCode = controlValue("itemCode");
        const groupNum = controlValue("productGroup");

        if (!itemCode) throw new Error("Item Code is required.");
        if (!groupNum) throw new Error("Please select a product group.");

        const payload = {
            // tblinventory fields supported by UpdateProductRequest
            Description1: controlValue("description1", currentInventory.description_1 || ""),
            Description2: controlValue("description2", currentInventory.description_2 || ""),
            Barcode: controlValue("barcode", currentInventory.barcode || ""),
            UnitSize: controlValue("unit", currentInventory.unit_size || ""),
            CommodityCode: currentInventory.commodity_code || "",
            ItemClassification: currentInventory.item_classification || "",
            CategoryMain: window.BackOfficeCategories.valueForSave("main"),
            CategorySub: window.BackOfficeCategories.valueForSave("sub"),
            CategoryLast: window.BackOfficeCategories.valueForSave("last"),
            CategoryFour: window.BackOfficeCategories.valueForSave("fourth"),
            SalesTaxType: controlValue("salesVat", currentInventory.sales_tax_type || "001"),
            PurchaseTaxType: controlValue("purchaseVat", currentInventory.purchase_tax_type || "001"),
            BinNumber: controlValue("binNumber", currentInventory.bin_number || ""),
            Supplier: currentInventory.supplier || "",

            Blocked: checkboxValue("blocked", Number(currentInventory.blocked || 0)),
            PhysicalItem: radioValue("itemType", "physical", Number(currentInventory.physical_item || 0)),
            AllowTax: checkboxValue("vatExempt", Number(currentInventory.allow_tax || 0)),
            ReturnOnly: checkboxValue("returnOnly", Number(currentInventory.return_only || 0)),
            RecipeItem: checkboxValue("recipeItem", Number(currentInventory.recipe_item || 0)),
            LotItem: checkboxValue("lotTracked", Number(currentInventory.lot_item || 0)),
            SerialItem: checkboxValue("serialItem", Number(currentInventory.serial_item || 0)),
            CommissionItem: checkboxValue("commissionItem", Number(currentInventory.commission_item || 0)),
            AllowFraction: checkboxValue("allowFractions", Number(currentInventory.allow_fraction || 0)),

            NetMass: decimalValue("netMass", Number(currentInventory.net_mass || 0)),
            RowNumber: controlValue("rowNumber", currentInventory.row_num || ""),
            ShelfNumber: controlValue("shelfNumber", currentInventory.shelf_num || ""),
            ShelfLife: decimalValue("shelfLife", Number(currentInventory.shelf_life || 0)),
            UnitWeight: decimalValue("weight", Number(currentInventory.unit_weight || 0)),
            UnitLength: decimalValue("length", Number(currentInventory.unit_length || 0)),
            UnitWidth: decimalValue("width", Number(currentInventory.unit_width || 0)),
            UnitHeight: decimalValue("height", Number(currentInventory.unit_height || 0)),
            CbmPerUnit: decimalValue("cbm", Number(currentInventory.cbm_per_unit || 0)),
            MinOrderQty: decimalValue("moq", Number(currentInventory.min_order_qty || 0)),
            FullContainerQty: decimalValue("fcq", Number(currentInventory.full_container_qty || 0)),

            // tblmultistoretrn: only the approved editable fields
            GroupNum: groupNum,
            LastPurchaseAmount: decimalValue("lastCost", Number(currentStore.last_purchase_amnt || 0)),
            ...getPriceValues()
        };

        if (!payload.Description1) throw new Error("Description 1 is required.");
        return payload;
    }

    async function saveProduct() {
        if (state.loading) return;
        for (const [id, value] of state.unresolvedSelections) {
            if (String($(id)?.value ?? "").trim() !== value) {
                showError(`Cannot save: ${id} value ${value} did not load. Reload the product and check its lookup configuration.`);
                return;
            }
        }
        if (state.hideCostPrice) {
            showError("Saving is restricted by the current product cost permissions.");
            return;
        }

        const storeCode = getStoreCode();
        if (!storeCode) {
            alert("Please select a store before saving.");
            return;
        }

        const itemCode = controlValue("itemCode");
        if (!itemCode) {
            alert("Item Code is required.");
            return;
        }

        // The API, not the browser, decides whether this is an INSERT
        // or UPDATE by checking tblinventory for the item code.
        const isEditingLoadedItem = !!(
            state.currentProduct &&
            state.currentProduct.inventory &&
            String(state.currentProduct.inventory.item_code || "").toLowerCase() === itemCode.toLowerCase()
        );

        const saveButton = document.querySelector('[data-action="save"]');
        if (saveButton) saveButton.disabled = true;

        const endBusy = beginProductBusy("Saving product...");
        try {
            setStatus("● Saving product...");

            // Use the complete editable field set for both new and existing
            // items. Existing values are used as fallbacks when controls
            // are not present on this version of the page.
            const payload = buildUpdatePayload();
            payload.ItemCode = itemCode;
            payload.StoreCode = storeCode;

            const result = await apiRequest(`${API_URL}/save`, {
                method: "POST",
                body: payload
            });

            const actionMessage = result.message ||
                (result.action === "updated"
                    ? "Product updated successfully."
                    : "Product saved successfully.");

            setStatus("● " + actionMessage);

            // Save the referral flag and its linked items after the product itself
            // has been saved, so the main item exists before referral records are written.
            try {
                await saveReferralItems(itemCode);
            } catch (referralError) {
                throw new Error(`Product saved successfully, but referrals could not be saved: ${referralError.message}`);
            }

            const search = $("productSearch");
            if (search) search.value = "";

            await loadProductList("", 0, itemCode);

            state.imageChanged = false;
            state.deletedImage = false;
        } catch (error) {
            showError(error.message);
            alert(error.message);
        } finally {
            if (saveButton) saveButton.disabled = false;
            endBusy();
        }
    }

    // ========================================================
    // ========================================================
    // PRODUCT REFERRALS
    // ========================================================

    async function loadReferralItems(mainItemCode, signal) {
        const code = String(mainItemCode || "").trim();
        state.referralItems = [];
        state.selectedReferralIndex = -1;

        if (!code) {
            if ($("isReferralsMainItem")) $("isReferralsMainItem").checked = false;
            renderReferralRows();
            return;
        }

        // ReferralController reads tblproductattributes and returns the
        // main-item flag from tblinventory together with the linked items.
        const result = await apiRequest(
            `${API_BASE_URL}/api/items/recommendations/${encodeURIComponent(code)}`,
            { signal }
        );

        if (signal?.aborted) return;

        const inventoryFlag = Number(
            state.currentProduct?.inventory?.referral ??
            state.currentProduct?.inventory?.Referral ??
            0
        ) === 1;
        const apiFlag = result.isReferralMainItem ?? result.referral;

        if ($("isReferralsMainItem")) {
            $("isReferralsMainItem").checked = apiFlag === undefined
                ? inventoryFlag
                : (apiFlag === true || Number(apiFlag) === 1);
        }

        // Support the controller response (data) and the common legacy
        // response shapes (recommendations/items) without losing saved rows.
        let rows = result.data ?? result.recommendations ?? result.items ?? [];
        if (!Array.isArray(rows) && rows && typeof rows === "object") {
            rows = rows.items ?? rows.recommendations ?? rows.data ?? [];
        }

        state.referralItems = Array.isArray(rows) ? rows.map(item => ({
            itemCode: String(
                item.itemCode ?? item.ItemCode ?? item.item_code ?? item.code ?? ""
            ).trim(),
            description: String(
                item.description ?? item.Description ?? item.description_1 ?? item.description1 ?? ""
            ).trim()
        })).filter(item => item.itemCode) : [];

        state.selectedReferralIndex = -1;
        renderReferralRows();
    }

    async function saveReferralItems(mainItemCode) {
        const isMain = !!$("isReferralsMainItem")?.checked;
        const recommendedItemCodes = isMain
            ? state.referralItems.map(item => String(item.itemCode || "").trim()).filter(Boolean)
            : [];

        return await apiRequest(`${API_BASE_URL}/api/items/save-recommendations`, {
            method: "POST",
            body: {
                MainItemCode: mainItemCode,
                IsReferralMainItem: isMain,
                RecommendedItemCodes: recommendedItemCodes
            }
        });
    }

    function renderReferralRows() {
        const body = $("referralRows");
        if (!body) return;
        body.innerHTML = "";

        if (!state.referralItems.length) {
            const row = document.createElement("tr");
            row.className = "p-empty-row";
            const cell = document.createElement("td");
            cell.colSpan = 3;
            cell.textContent = "No referral items added.";
            row.appendChild(cell);
            body.appendChild(row);
            return;
        }

        state.referralItems.forEach((item, index) => {
            const row = document.createElement("tr");
            row.style.cursor = "pointer";
            if (state.selectedReferralIndex === index) {
                row.style.background = "#e8eef7";
            }
            row.addEventListener("click", () => {
                state.selectedReferralIndex = index;
                renderReferralRows();
            });
            const code = document.createElement("td");
            code.textContent = item.itemCode;
            const description = document.createElement("td");
            description.textContent = item.description || "";
            const action = document.createElement("td");
            action.style.textAlign = "right";
            const remove = document.createElement("button");
            remove.type = "button";
            remove.className = "p-small-btn alt";
            remove.textContent = "Delete";
            remove.addEventListener("click", () => {
                state.referralItems.splice(index, 1);
                state.selectedReferralIndex = -1;
                renderReferralRows();
            });
            action.appendChild(remove);
            row.append(code, description, action);
            body.appendChild(row);
        });
    }

    function openReferralItemLookup() {
        const mainCode = String($("itemCode")?.value || "").trim();
        if (!mainCode) {
            showError("Please select or enter the main item before adding referral items.");
            return;
        }
        if (!$("isReferralsMainItem")?.checked) {
            showError("Please tick 'This Item is a Referrals Main Item' before adding referral items.");
            return;
        }
        state.lookupMode = "referral";
        openProductItemLookup();
    }

    function initialiseReferrals() {
        $("addReferralLine")?.addEventListener("click", openReferralItemLookup);
        $("deleteReferralLine")?.addEventListener("click", () => {
            if (state.selectedReferralIndex < 0 || state.selectedReferralIndex >= state.referralItems.length) {
                showError("Please select a referral line to delete.");
                return;
            }
            state.referralItems.splice(state.selectedReferralIndex, 1);
            state.selectedReferralIndex = -1;
            renderReferralRows();
        });
        $("isReferralsMainItem")?.addEventListener("change", event => {
            if (!event.target.checked) {
                state.referralItems = [];
                state.selectedReferralIndex = -1;
                renderReferralRows();
            }
        });
        renderReferralRows();
    }

    // SEARCH
    // ========================================================

    function openProductItemLookup() {
        if (state.lookupMode !== "referral") state.lookupMode = "product";
        const modal = $("productItemLookupModal");
        const frame = $("productItemLookupFrame");

        if (!modal || !frame) {
            showError("The item lookup window could not be found.");
            return;
        }

        const storeCode = getStoreCode();
        if (!storeCode) {
            showError("Please select a store before browsing inventory items.");
            return;
        }

        // Use the existing shared inventory lookup. Pass the current store
        // so the lookup opens with the correct store context.
        frame.src = `itemlist_lookup.html?storeCode=${encodeURIComponent(storeCode)}`;
        modal.classList.add("show");
    }

    function closeProductItemLookup() {
        const modal = $("productItemLookupModal");
        const frame = $("productItemLookupFrame");

        modal?.classList.remove("show");
        if (frame) frame.src = "about:blank";
        state.lookupMode = "product";
    }

    function initialiseProductItemLookup() {
        const button = $("productSearchLookup");
        const modal = $("productItemLookupModal");

        button?.addEventListener("click", openProductItemLookup);

        modal?.addEventListener("click", event => {
            if (event.target === modal) closeProductItemLookup();
        });

        window.addEventListener("message", async event => {
            const frame = $("productItemLookupFrame");
            if (!frame?.contentWindow || event.source !== frame.contentWindow) return;
            if (!event.data) return;

            if (event.data.type === "item-lookup:close") {
                closeProductItemLookup();
                return;
            }

            if (event.data.type !== "item-lookup:selected") return;

            const itemCode = String(event.data.item?.itemCode || "").trim();
            if (!itemCode) {
                showError("The selected inventory item did not contain an item code.");
                return;
            }

            if (state.lookupMode === "referral") {
                const mainCode = String($("itemCode")?.value || "").trim().toUpperCase();
                const selectedCode = itemCode.toUpperCase();

                if (selectedCode === mainCode) {
                    closeProductItemLookup();
                    showError("The main item cannot be added as its own referral item.");
                    return;
                }
                if (state.referralItems.some(x => String(x.itemCode).toUpperCase() === selectedCode)) {
                    closeProductItemLookup();
                    showError("This referral item has already been added.");
                    return;
                }

                state.referralItems.push({
                    itemCode,
                    description: String(event.data.item?.description || "").trim()
                });
                closeProductItemLookup();
                renderReferralRows();
                setStatus("● Referral item added.");
                return;
            }

            closeProductItemLookup();

            const search = $("productSearch");
            if (search) search.value = "";

            // Immediately search and load the selected item in Product Maintenance.
            clearTimeout(state.searchTimer);
            await loadProductList("", 0, itemCode);
        });
    }

    function initialiseSearch() {
        const search = $("productSearch");

        if (!search) return;

        search.addEventListener("input", function () {
            clearTimeout(state.searchTimer);

            state.searchTimer = setTimeout(() => {
                loadProductList(search.value.trim());
            }, 400);
        });

        search.addEventListener("keydown", function (event) {
            if (event.key === "Enter") {
                event.preventDefault();

                clearTimeout(state.searchTimer);

                loadProductList(search.value.trim());
            }
        });
    }

    // ========================================================
    // NAVIGATION
    // ========================================================

    async function navigate(action) {
        if (state.loading) return;

        const count = state.totalProducts;

        if (count === 0) {
            await loadProductList();
            return;
        }

        let index = state.currentIndex;

        switch (action) {
            case "first":
                index = 0;
                break;

            case "previous":
                index = Math.max(0, index - 1);
                break;

            case "next":
                index = Math.min(count - 1, index + 1);
                break;

            case "last":
                index = count - 1;
                break;

            default:
                return;
        }

        await loadProductAt(index);
    }

    // ========================================================
    // IMAGE UPLOAD PREVIEW
    // ========================================================

    function initialiseImage() {
        const fileInput = $("productImageFile");

        if (!fileInput) return;

        fileInput.addEventListener("change", function () {
            const file = fileInput.files[0];

            if (!file) return;

            if (!file.type.startsWith("image/")) {
                alert("Please select a valid image.");

                fileInput.value = "";
                return;
            }

            const reader = new FileReader();

            reader.onload = function (event) {
                displayProductImage(event.target.result);

                state.imageChanged = true;
                state.deletedImage = false;
            };

            reader.readAsDataURL(file);
        });
    }

    // ========================================================
    // TAB NAVIGATION
    // ========================================================

    function initialiseTabs() {
        document.querySelectorAll(".p-tab").forEach(tab => {

            tab.addEventListener("click", function () {
                const tabName = tab.dataset.tab;

                document.querySelectorAll(".p-tab").forEach(item => {
                    item.classList.remove("active");

                    item.setAttribute(
                        "aria-selected",
                        "false"
                    );
                });

                document.querySelectorAll(".p-panel").forEach(panel => {
                    panel.classList.remove("active");
                });

                tab.classList.add("active");

                tab.setAttribute(
                    "aria-selected",
                    "true"
                );

                const panel = $("panel-" + tabName);

                if (panel) {
                    panel.classList.add("active");
                }
            });
        });
    }

    // ========================================================
    // GLOBAL STOCK QUANTITIES
    // ========================================================

    const globalStockState = {
        lines: [],
        filtered: [],
        page: 1,
        pageSize: 10,
        totals: null,
        selectedStore: ""
    };

    function formatStockNumber(value) {
        return (Number(value) || 0).toLocaleString(undefined, {
            minimumFractionDigits: 2,
            maximumFractionDigits: 2
        });
    }

    function formatStockMoney(value) {
        return formatCompanyMoney(value);
    }

    function formatStockDate(value) {
        if (!value) return "—";
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return "—";
        return date.toLocaleDateString("en-ZA", {
            year: "numeric", month: "2-digit", day: "2-digit"
        });
    }

    function closeGlobalStockModal() {
        const modal = $("globalStockModal");
        if (modal) modal.hidden = true;
    }

    function renderGlobalStockRows() {
        const rows = $("globalStockRows");
        const totals = $("globalStockTotals");
        if (!rows || !totals) return;

        const totalPages = Math.max(1, Math.ceil(globalStockState.filtered.length / globalStockState.pageSize));
        globalStockState.page = Math.min(Math.max(1, globalStockState.page), totalPages);
        const start = (globalStockState.page - 1) * globalStockState.pageSize;
        const pageRows = globalStockState.filtered.slice(start, start + globalStockState.pageSize);

        rows.replaceChildren();

        if (!pageRows.length) {
            const tr = document.createElement("tr");
            const td = document.createElement("td");
            td.colSpan = 9;
            td.className = "global-stock-empty";
            td.textContent = globalStockState.lines.length
                ? "No stores match your search."
                : "No store stock records were found for this item.";
            tr.appendChild(td);
            rows.appendChild(tr);
        } else {
            for (const line of pageRows) {
                const storeName = line.store ?? line.Store ?? line.storeName ?? line.StoreName ?? "";
                const tr = document.createElement("tr");
                if (String(storeName) === String(globalStockState.selectedStore)) tr.classList.add("selected");
                const values = [
                    [storeName, ""],
                    [formatStockNumber(line.qtyBuy ?? line.QtyBuy), "num"],
                    [formatStockNumber(line.qtyAdjust ?? line.QtyAdjust), "num"],
                    [formatStockNumber(line.qtySell ?? line.QtySell), "num"],
                    [formatStockNumber(line.onHand ?? line.OnHand), "num"],
                    [state.hideCostPrice ? "---.--" : formatStockMoney(line.cost ?? line.Cost), "num"],
                    [formatStockMoney(line.amountSell ?? line.AmountSell), "num"],
                    [formatStockDate(line.lastSaleDate ?? line.LastSaleDate), ""],
                    [formatStockDate(line.lastPurchaseDate ?? line.LastPurchaseDate), ""]
                ];
                for (const [value, className] of values) {
                    const td = document.createElement("td");
                    td.textContent = value;
                    if (className) td.className = className;
                    tr.appendChild(td);
                }
                tr.addEventListener("click", () => {
                    globalStockState.selectedStore = String(storeName);
                    rows.querySelectorAll("tr").forEach(row => row.classList.remove("selected"));
                    tr.classList.add("selected");
                });
                rows.appendChild(tr);
            }
        }

        const data = globalStockState.totals || {};
        const totalRow = document.createElement("tr");
        const totalValues = [
            "Total Movement",
            formatStockNumber(data.totalQtyBuy ?? data.TotalQtyBuy),
            formatStockNumber(data.totalQtyAdjust ?? data.TotalQtyAdjust),
            formatStockNumber(data.totalQtySell ?? data.TotalQtySell),
            formatStockNumber(data.totalOnHand ?? data.TotalOnHand),
            "—",
            formatStockMoney(data.totalAmountSell ?? data.TotalAmountSell),
            "",
            ""
        ];
        totalValues.forEach((value, index) => {
            const td = document.createElement("td");
            td.textContent = value;
            if (index > 0 && index < 7) td.className = "num";
            totalRow.appendChild(td);
        });
        totals.replaceChildren(totalRow);

        $("globalStockCount").textContent = `${globalStockState.filtered.length.toLocaleString()} ${globalStockState.filtered.length === 1 ? "store" : "stores"}`;
        $("globalStockPageLabel").textContent = `Page ${globalStockState.page} of ${totalPages}`;
        $("globalStockPrev").disabled = globalStockState.page <= 1;
        $("globalStockNext").disabled = globalStockState.page >= totalPages;
    }

    function filterGlobalStockRows() {
        const term = $("globalStockSearch")?.value?.trim().toLowerCase() || "";
        globalStockState.filtered = globalStockState.lines.filter(line => {
            const store = String(line.store ?? line.Store ?? line.storeName ?? line.StoreName ?? "").toLowerCase();
            return !term || store.includes(term);
        });
        globalStockState.page = 1;
        renderGlobalStockRows();
    }

    async function openGlobalStockModal() {
        const itemCode = $("itemCode")?.value?.trim() || "";
        if (!itemCode) {
            showError("Please load or save a product before viewing global stock quantities.");
            return;
        }

        const modal = $("globalStockModal");
        const rows = $("globalStockRows");
        const totals = $("globalStockTotals");
        if (!modal || !rows || !totals) {
            showError("The Global Stock Quantities window is missing from product.html.");
            return;
        }

        $("globalStockItemCode").value = itemCode;
        $("globalStockDescription").value = $("description1")?.value?.trim() || "";
        $("globalStockCategory").value = "";
        $("globalStockSearch").value = "";
        $("globalStockCount").textContent = "Loading stores...";
        $("globalStockStatus").textContent = "Loading global stock information...";
        $("globalStockPageLabel").textContent = "Page 1 of 1";
        rows.innerHTML = '<tr><td colspan="9" class="global-stock-empty">Loading stock information...</td></tr>';
        totals.replaceChildren();
        globalStockState.lines = [];
        globalStockState.filtered = [];
        globalStockState.totals = null;
        globalStockState.page = 1;
        globalStockState.selectedStore = "";
        modal.hidden = false;

        const endBusy = beginProductBusy("Loading global stock quantities...");
        try {
            const url = `${API_BASE_URL}/api/items/global-stock-qty/${encodeURIComponent(itemCode)}`;
            const payload = await apiRequest(url);
            const data = payload.data || payload;
            const lines = Array.isArray(data.lines) ? data.lines : [];

            $("globalStockDescription").value = data.description || $("description1")?.value?.trim() || "";
            $("globalStockCategory").value = data.category || "";

            globalStockState.lines = lines;
            globalStockState.filtered = lines.slice();
            globalStockState.totals = data;
            renderGlobalStockRows();

            $("globalStockStatus").textContent = lines.length
                ? `Global stock information for ${itemCode}.`
                : "No stock records returned.";
        } catch (error) {
            rows.innerHTML = '<tr><td colspan="9" class="global-stock-empty">Unable to load global stock information.</td></tr>';
            $("globalStockCount").textContent = "0 stores";
            $("globalStockStatus").textContent = error.message || "An error occurred while loading global stock.";
        } finally {
            endBusy();
        }
    }

    function initialiseGlobalStock() {
        $("globalStockClose")?.addEventListener("click", closeGlobalStockModal);
        $("globalStockDone")?.addEventListener("click", closeGlobalStockModal);
        $("globalStockSearch")?.addEventListener("input", filterGlobalStockRows);
        $("globalStockPrev")?.addEventListener("click", () => {
            if (globalStockState.page > 1) {
                globalStockState.page--;
                renderGlobalStockRows();
            }
        });
        $("globalStockNext")?.addEventListener("click", () => {
            const pages = Math.max(1, Math.ceil(globalStockState.filtered.length / globalStockState.pageSize));
            if (globalStockState.page < pages) {
                globalStockState.page++;
                renderGlobalStockRows();
            }
        });
        $("globalStockModal")?.addEventListener("click", event => {
            if (event.target === $("globalStockModal")) closeGlobalStockModal();
        });
        document.addEventListener("keydown", event => {
            if (event.key === "Escape" && $("globalStockModal") && !$("globalStockModal").hidden) {
                closeGlobalStockModal();
            }
        });
    }

    // ========================================================
    // TOOLBAR ACTIONS
    // ========================================================

    function initialiseToolbar() {
        document.querySelectorAll("[data-action]").forEach(button => {

            button.addEventListener("click", async function () {
                const action = button.dataset.action;

                switch (action) {

                    case "global-stock":
                        await openGlobalStockModal();
                        break;

                    case "first":
                    case "previous":
                    case "next":
                    case "last":
                        await navigate(action);
                        break;

                    case "browse-image":
                        $("productImageFile")?.click();
                        break;

                    case "delete-image":
                        displayProductImage(null);

                        state.imageChanged = true;
                        state.deletedImage = true;
                        break;

                    case "add": {
                        if (state.loading) return;

                        const endBusy = beginProductBusy("Preparing a new product...");
                        try {
                            clearForm();

                            state.currentIndex = -1;
                            state.currentProduct = null;

                            setItemCodeEditable(true);

                            setStatus("● New product");

                            // Allow the browser to apply the cleared form before
                            // releasing the overlay.
                            await new Promise(resolve => requestAnimationFrame(resolve));
                        } finally {
                            endBusy();
                        }

                        $("itemCode")?.focus();
                        break;
                    }

                    case "reject":
                        // Reject: return to the first product in the list.
                        if (state.products.length > 0) {
                            await loadProductAt(0);
                        } else {
                            await loadProductList();
                        }
                        break;

                    case "cancel":
                        // Cancel: reload the currently selected product.
                        if (state.currentIndex >= 0) {
                            await loadProductAt(state.currentIndex);
                        } else {
                            clearForm();
                        }
                        break;

                    case "close":
                        window.history.back();
                        break;

                    case "save":
                        await saveProduct();
                        break;

                    case "delete":
                        alert(
                            "Product deletion has not been connected yet."
                        );
                        break;

                    case "calculate-markup":
                        alert(
                            "Price calculation will be connected " +
                            "when editable price controls are implemented."
                        );
                        break;

                    default:
                        console.info(
                            "Action not yet implemented:",
                            action
                        );
                        break;
                }
            });
        });
    }

    // ========================================================
    // STORE CHANGE
    // ========================================================

    function handleStoreChanged(event) {
        const storeCode =
            event.detail?.storeCode ||
            getStoreCode();

        if (!storeCode) return;

        if (state.requestController) {
            state.requestController.abort();
        }

        state.currentStore = storeCode;
        state.products = [];
            state.totalProducts = 0;
            state.pageOffset = 0;
        state.currentIndex = -1;

        loadProductList();
    }

    // ========================================================
    // INITIALISE
    // ========================================================

    function initialise() {
        if ($("recipeTotal")) {
            $("recipeTotal").textContent = formatCompanyMoney(0);
        }

        const endInitialBusy = beginProductBusy("Preparing product screen...");
        let initialBusyReleased = false;

        function releaseInitialBusy() {
            if (initialBusyReleased) return;
            initialBusyReleased = true;
            endInitialBusy();
        }

        initialiseSearch();
        initialiseProductItemLookup();
        initialiseReferrals();
        initialiseImage();
        loadFinancialPeriods();
        initialiseTabs();
        initialiseToolbar();
        initialiseGlobalStock();
        initialisePriceVatEvents();
        initialiseProductCostFormatting();

        const storeSelect = $("store");

        if (!storeSelect) {
            releaseInitialBusy();
            showError("Store dropdown #store was not found.");
            return;
        }

        let lastStore = "";

        function checkStoreAndLoad() {
            const storeCode = getStoreCode();
            if (!storeCode || storeCode === lastStore) return;
            lastStore = storeCode;
            state.currentStore = storeCode;
            state.products = [];
            state.totalProducts = 0;
            state.pageOffset = 0;
            state.currentIndex = -1;
            clearForm();
            const pending = loadProductList($("productSearch")?.value?.trim() || "");
            releaseInitialBusy();
            return pending;
        }

        function reportStoreFailure(message) {
            state.requestController?.abort();
            state.requestController = null;
            state.products = [];
            state.totalProducts = 0;
            state.pageOffset = 0;
            state.currentIndex = -1;
            lastStore = "";
            clearForm();
            showError(message);
            releaseInitialBusy();
        }

        storeSelect.addEventListener("change", checkStoreAndLoad);
        document.addEventListener("storeChanged", checkStoreAndLoad);
        document.addEventListener("storesLoaded", checkStoreAndLoad);
        document.addEventListener("storesLoadError", event => {
            reportStoreFailure(event.detail?.message || "Unable to load stores.");
        });
        const observer = new MutationObserver(() => {
            if (getStoreCode()) checkStoreAndLoad();
            else if (storeSelect.options[0]?.textContent === "No stores available.") {
                reportStoreFailure("No stores assigned or available for this company.");
            }
        });
        observer.observe(storeSelect, { childList: true });
        checkStoreAndLoad();
        if (storeSelect.options[0]?.textContent === "No stores available.") {
            reportStoreFailure("No stores assigned or available for this company.");
        }
        setTimeout(() => {
            if (!getStoreCode() && !initialBusyReleased) {
                reportStoreFailure("Store loading has not completed. Check company store access.");
            }
        }, 15000);

        console.info("Product Maintenance initialised.");
    }

    // ========================================================
    // PUBLIC API
    // ========================================================

    window.BackOfficeProducts = {

        load: function () {
            loadProductList();
        },

        search: function (value) {
            loadProductList(value || "");
        },

        next: function () {
            navigate("next");
        },

        previous: function () {
            navigate("previous");
        },

        first: function () {
            navigate("first");
        },

        last: function () {
            navigate("last");
        },

        getCurrentProduct: function () {
            return state.currentProduct;
        },

        getCurrentIndex: function () {
            return state.currentIndex;
        },

        getProducts: function () {
            return state.products;
        },

        reload: function () {
            loadProductAt(state.currentIndex);
        }
    };

    // ========================================================
    // START
    // ========================================================

    if (document.readyState === "loading") {
        document.addEventListener(
            "DOMContentLoaded",
            initialise,
            { once: true }
        );
    } else {
        initialise();
    }

})();
