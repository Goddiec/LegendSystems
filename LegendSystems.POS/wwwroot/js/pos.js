async function loadStoreReceiptDetails() {
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/parameters`, {
            headers: getAuthHeaders(), cache: 'no-store', signal: AbortSignal.timeout(5000)
        });
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        const result = await response.json();
        const data = result.data ?? result.Data;
        const store = data?.ReceiptStore ?? data?.receiptStore;
        if (!store || typeof store !== 'object' || Array.isArray(store) || String(store.code ?? store.Code) !== '001') {
            throw new Error('ReceiptStore 001 missing');
        }
        const value = store.Message3 ?? store.message3 ?? '';
        return { receiptStore: store, footer: String(value).trim(), companyLogo: data?.com_logo ?? data?.COM_LOGO ?? null };
    } catch (error) {
        console.warn('Store receipt footer unavailable; printing without message:', error);
        return { receiptStore: null, footer: '', companyLogo: null };
    }
}

// BackOffice POS PLU API integration
const API_BASE_URL = window.POSApi.baseUrl;
const STORE_CODE = sessionStorage.getItem('legend_systems_pos_store') || '001';
const TILL_NUMBER = sessionStorage.getItem('legend_systems_pos_till') || '001';
const CATEGORY_PAGE_SIZE = 25;
const PLU_ITEM_PAGE_SIZE = 25;
let itemPage = 1, itemTotalPages = 1, itemTotalRecords = 0;
let products = [], categories = [], categoryPage = 0, cat = '', catalogView = 'categories', cart = [], pendingProduct = null, selectedCartCode = null, pluLoading = false;
let customerPriceRegime = '001', customerTaxCode = '', customerTaxRate = 15, vatTypes = [];
let customerPricingBusy = false;
let currentHeldSaleID = null;
let currentHeldSaleName = "";
let negativeStockAllowed = false; // fail-safe: block until parameter is loaded
let returnMode = false; // one-item return mode; automatically resets after an item is added
let quotationMode = false; // quotation mode: bypass stock checks until quotation is saved
let quotationSaveInProgress = false;
let currentQuotationNumber = '';
let recalledInvoiceNumber = '';
let recalledDocumentDiscount = 0;
let recalledDocumentDiscountPercent = 0;
let invoiceRecallInProgress = false;
let negativeStockParameterLoaded = false;
const stockCache = new Map();
function getStoredPosToken() {
    return sessionStorage.getItem('legend_systems_pos_token') || '';
}
function getStoredCompanyDatabase() {
    return sessionStorage.getItem('legend_systems_pos_company') || '';
}
function getAuthHeaders() {
    const token = getStoredPosToken();
    const company = getStoredCompanyDatabase();
    const headers = { 'Content-Type': 'application/json' };
    if (token) headers.Authorization = `Bearer ${token}`;
    if (company) headers['X-Company'] = company;
    return headers;
}

// ============================================================
// POS PERMISSIONS + ONE-ACTION MANAGER AUTHORISATION
// Permissions are loaded at login and stored for this session.
// Manager passwords are verified only by the API and never saved.
// ============================================================
function getPosPermissions() {
    try {
        const value = JSON.parse(sessionStorage.getItem('legend_systems_pos_permissions') || '{}');
        return value && typeof value === 'object' ? value : {};
    } catch {
        return {};
    }
}

// Manager-approved permissions are held in memory for this POS session only.
// They are never written to localStorage/sessionStorage and disappear on logout/reload.
window._temporaryPosPermissionGrants = window._temporaryPosPermissionGrants || new Set();

// Manager approvals are temporary and are valid only while completing the
// current tender transaction. They are cleared whenever tender closes or a
// new tender is opened, so they can never carry over to the next sale.
function clearTemporaryPosPermissionGrants() {
    if (window._temporaryPosPermissionGrants) {
        window._temporaryPosPermissionGrants.clear();
    }
}

function hasPosPermission(permissionName) {
    if (!permissionName) return false;
    const requested = String(permissionName).toLowerCase();
    if (window._temporaryPosPermissionGrants?.has(requested)) return true;
    const permissions = getPosPermissions();
    const key = Object.keys(permissions).find(
        name => name.toLowerCase() === requested
    );
    return key !== undefined && Number(permissions[key]) === 1;
}

async function ensurePosPermission(permissionName, actionLabel) {
    if (hasPosPermission(permissionName)) return true;
    const approved = await showManagerAuthorisation(permissionName, actionLabel);
    if (!approved) return false;
    window._temporaryPosPermissionGrants.add(String(permissionName).toLowerCase());
    return true;
}

// Line-discount manager approval is requested only when the cashier attempts
// to edit either discount field. It is scoped to the currently loaded item.
let pendingItemLineDiscountApproved = false;
let lineDiscountAuthorisationInProgress = false;

// Inclusive-price manager approval is scoped to the currently loaded item.
let pendingItemPriceChangeApproved = false;
let priceChangeAuthorisationInProgress = false;

function updateLineDiscountInputs() {
    const allowed = hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved;
    ['discountPct', 'discountAmt'].forEach(id => {
        const input = document.getElementById(id);
        if (!input) return;
        input.readOnly = !allowed;
        input.setAttribute('aria-readonly', String(!allowed));
        input.classList.toggle('permission-readonly', !allowed);
        input.title = allowed ? '' : 'Enter a discount to request manager approval.';
    });
}

function resetPendingItemLineDiscount() {
    pendingItemLineDiscountApproved = false;
    lineDiscountAuthorisationInProgress = false;
    const pct = document.getElementById('discountPct');
    const amount = document.getElementById('discountAmt');
    if (pct) pct.value = '0.00';
    if (amount) amount.value = 'R0.00';
    updateLineDiscountInputs();

    // Price approval must not carry over to another loaded item.
    resetPendingItemPriceChange();
}

async function requestLineDiscountAuthorisation(input) {
    if (hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved) {
        updateLineDiscountInputs();
        return true;
    }
    if (!pendingProduct) {
        PosDialog.info('Load an Item', 'Please load an item before entering a line discount.');
        return false;
    }
    if (lineDiscountAuthorisationInProgress) return false;

    lineDiscountAuthorisationInProgress = true;
    const approved = await showManagerAuthorisation(
        'POSLineDiscount',
        'Apply a line discount to the loaded item'
    );
    lineDiscountAuthorisationInProgress = false;

    pendingItemLineDiscountApproved = approved === true;
    updateLineDiscountInputs();

    if (approved && input) {
        input.focus();
        if (typeof input.select === 'function') input.select();
    }
    return approved;
}

function initialiseLineDiscountPermission() {
    ['discountPct', 'discountAmt'].forEach(id => {
        const input = document.getElementById(id);
        if (!input || input.dataset.lineDiscountPermissionBound === '1') return;
        input.dataset.lineDiscountPermissionBound = '1';

        // readonly keeps the field focusable so we can request approval on actual
        // user interaction; unlike disabled, it still receives focus/click events.
        input.addEventListener('focus', async () => {
            if (hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved) return;
            // Focus alone should not trigger a manager prompt; wait for an edit attempt.
        });

        input.addEventListener('beforeinput', async event => {
            if (hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved) return;
            event.preventDefault();
            await requestLineDiscountAuthorisation(input);
        });

        input.addEventListener('keydown', async event => {
            if (hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved) return;
            const editingKeys = event.key.length === 1 || ['Backspace', 'Delete'].includes(event.key);
            if (!editingKeys) return;
            event.preventDefault();
            await requestLineDiscountAuthorisation(input);
        });

        input.addEventListener('paste', async event => {
            if (hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved) return;
            event.preventDefault();
            await requestLineDiscountAuthorisation(input);
        });
    });
    updateLineDiscountInputs();
}

// ============================================================
// INCLUSIVE PRICE PERMISSION
// POSAllowPriceChange
// Manager approval is requested only when the cashier attempts
// to type, delete or paste into the Incl. Price field.
// Approval applies only to the currently loaded item.
// ============================================================
function updateInclPricePermission() {
    const input = document.getElementById('inclPrice');
    if (!input) return;

    const allowed =
        hasPosPermission('POSAllowPriceChange') ||
        pendingItemPriceChangeApproved;

    // readonly (rather than disabled) keeps the field focusable so edit
    // attempts can trigger the manager authorisation screen.
    input.readOnly = !allowed;
    input.setAttribute('aria-readonly', String(!allowed));
    input.classList.toggle('permission-readonly', !allowed);
    input.title = allowed
        ? ''
        : 'Enter a price to request manager approval.';
}

function resetPendingItemPriceChange() {
    pendingItemPriceChangeApproved = false;
    priceChangeAuthorisationInProgress = false;
    updateInclPricePermission();
}

async function requestPriceChangeAuthorisation(input) {
    if (
        hasPosPermission('POSAllowPriceChange') ||
        pendingItemPriceChangeApproved
    ) {
        updateInclPricePermission();
        return true;
    }

    if (!pendingProduct) {
        PosDialog.info(
            'Load an Item',
            'Please load an item before changing its price.'
        );
        return false;
    }

    if (priceChangeAuthorisationInProgress) return false;

    priceChangeAuthorisationInProgress = true;
    let approved = false;

    try {
        approved = await showManagerAuthorisation(
            'POSAllowPriceChange',
            'Change the Inclusive Price of the loaded item'
        );
    } finally {
        priceChangeAuthorisationInProgress = false;
    }

    pendingItemPriceChangeApproved = approved === true;
    updateInclPricePermission();

    if (approved && input) {
        input.focus();
        if (typeof input.select === 'function') input.select();
    }

    return approved;
}

function initialiseInclPricePermission() {
    const input = document.getElementById('inclPrice');
    if (!input) return;

    if (input.dataset.pricePermissionBound !== '1') {
        input.dataset.pricePermissionBound = '1';

        // Focusing/clicking the field alone must never open authorisation.
        input.addEventListener('focus', () => {
            // Intentionally no action on focus.
        });

        // Catch typing, deletion and other edit operations before they happen.
        input.addEventListener('beforeinput', async event => {
            if (
                hasPosPermission('POSAllowPriceChange') ||
                pendingItemPriceChangeApproved
            ) return;

            event.preventDefault();
            await requestPriceChangeAuthorisation(input);
        });

        // Keyboard fallback for browsers that do not reliably fire beforeinput.
        input.addEventListener('keydown', async event => {
            if (
                hasPosPermission('POSAllowPriceChange') ||
                pendingItemPriceChangeApproved
            ) return;

            const editingKeys =
                event.key.length === 1 ||
                ['Backspace', 'Delete'].includes(event.key);

            if (!editingKeys) return;

            event.preventDefault();
            await requestPriceChangeAuthorisation(input);
        });

        // Explicitly block paste until manager approval is obtained.
        input.addEventListener('paste', async event => {
            if (
                hasPosPermission('POSAllowPriceChange') ||
                pendingItemPriceChangeApproved
            ) return;

            event.preventDefault();
            await requestPriceChangeAuthorisation(input);
        });
    }

    updateInclPricePermission();
}

function getPaymentPermission(method) {
    const value = String(method || '').trim().toLowerCase().replace(/[\s_-]+/g, '');
    if (value === 'cash') return 'POSCashSales';
    if (value === 'account' || value === 'onaccount' || value === 'credit') return 'POSAccountSales';
    // Card, EFT, Cheque and Voucher all use POSCardSales.
    return 'POSCardSales';
}

async function ensureTenderPaymentPermissions(payment) {
    const isCreditNote = cart.length > 0 && cart.every(item => Number(item.qty || 0) < 0);
    if (isCreditNote) return true; // Credit notes do not collect a payment.

    const splitPayments = Array.isArray(payment?.splitPayments) ? payment.splitPayments : [];
    const isSplit = String(payment?.method || '').toUpperCase() === 'SPLIT' || splitPayments.length > 0;

    if (isSplit && !(await ensurePosPermission('POSSplitTender', 'Use split payment'))) {
        return false;
    }

    const methods = isSplit
        ? [...new Set(splitPayments.map(item => getPaymentPermission(item.method)))]
        : [getPaymentPermission(payment?.method)];

    for (const permission of methods) {
        if (!(await ensurePosPermission(permission, `Complete ${permission.replace('POS', '').replace('Sales', ' sale').replace('Account', 'account')}`))) {
            return false;
        }
    }
    return true;
}

function showManagerAuthorisation(permissionName, actionLabel) {
    return new Promise(resolve => {
        document.getElementById('posManagerAuthOverlay')?.remove();

        const overlay = document.createElement('div');
        overlay.id = 'posManagerAuthOverlay';
        overlay.className = 'pos-manager-auth-overlay';
        overlay.innerHTML = `
            <section class="pos-manager-auth-modal" role="dialog" aria-modal="true"
                     aria-labelledby="posManagerAuthTitle">
                <div class="pos-manager-auth-heading">
                    <div class="pos-manager-auth-icon">◆</div>
                    <div>
                        <h2 id="posManagerAuthTitle">Manager Authorisation</h2>
                        <p>Additional permission required</p>
                    </div>
                    <button type="button" class="pos-manager-auth-close" aria-label="Close">×</button>
                </div>
                <div class="pos-manager-auth-action">
                    <span>ACTION REQUESTED</span>
                    <strong></strong>
                    <small>A manager must authorise this action.</small>
                </div>
                <form class="pos-manager-auth-form">
                    <label for="posManagerPassword">Manager password</label>
                    <input id="posManagerPassword" type="password"
                           autocomplete="new-password" placeholder="Enter manager password"
                           required />
                    <div class="pos-manager-auth-error" role="alert"></div>
                    <div class="pos-manager-auth-buttons">
                        <button type="button" class="pos-manager-auth-cancel">Cancel</button>
                        <button type="submit" class="pos-manager-auth-submit">Authorise</button>
                    </div>
                </form>
                <p class="pos-manager-auth-note">Approval applies to this POS session only.</p>
            </section>`;
        const style = document.createElement('style');
        style.id = 'posManagerAuthStyles';
        style.textContent = `
            .pos-manager-auth-overlay{position:fixed;inset:0;z-index:2000000;display:flex;align-items:center;justify-content:center;padding:18px;background:rgba(3,10,18,.78);backdrop-filter:blur(3px)}
            .pos-manager-auth-modal{width:min(420px,100%);padding:23px;background:#142333;color:#edf5fc;border:1px solid #344b60;border-radius:15px;box-shadow:0 24px 75px rgba(0,0,0,.55);font-family:inherit}
            .pos-manager-auth-heading{display:flex;align-items:center;gap:12px;padding-bottom:17px;border-bottom:1px solid #304457}
            .pos-manager-auth-icon{width:42px;height:42px;display:grid;place-items:center;border-radius:11px;background:#173e5c;color:#5bb8f4;font-size:20px}
            .pos-manager-auth-heading h2{margin:0;font-size:17px;font-weight:700}
            .pos-manager-auth-heading p{margin:4px 0 0;color:#9fb2c4;font-size:12px}
            .pos-manager-auth-close{margin-left:auto;border:0;background:transparent;color:#a9bdcf;font-size:25px;cursor:pointer}
            .pos-manager-auth-action{display:flex;flex-direction:column;gap:6px;padding:17px 0}
            .pos-manager-auth-action span{font-size:10px;letter-spacing:1px;color:#8fa8bd;font-weight:700}
            .pos-manager-auth-action strong{font-size:14px;color:#fff}
            .pos-manager-auth-action small{font-size:12px;color:#9fb2c4}
            .pos-manager-auth-form label{display:block;margin-bottom:7px;font-size:12px;font-weight:600;color:#d7e3ed}
            .pos-manager-auth-form input{box-sizing:border-box;width:100%;height:43px;padding:0 12px;border:1px solid #405a70;border-radius:7px;background:#1d3042;color:#fff;font:inherit;outline:none}
            .pos-manager-auth-form input:focus{border-color:#168bd6;box-shadow:0 0 0 2px rgba(22,139,214,.16)}
            .pos-manager-auth-form input::placeholder{color:#8197aa}
            .pos-manager-auth-error{min-height:17px;margin-top:7px;color:#ff8585;font-size:12px}
            .pos-manager-auth-buttons{display:flex;gap:9px;margin-top:8px}
            .pos-manager-auth-buttons button{height:39px;flex:1;border:0;border-radius:7px;font-weight:700;cursor:pointer}
            .pos-manager-auth-cancel{background:#2b3d4d;color:#e2ebf2}
            .pos-manager-auth-submit{background:#087ac8;color:#fff}
            .pos-manager-auth-submit:disabled{opacity:.6;cursor:wait}
            .pos-manager-auth-note{text-align:center;margin:14px 0 0;color:#8298aa;font-size:10px}
        `;
        document.head.appendChild(style);
        document.body.appendChild(overlay);

        const form = overlay.querySelector('form');
        const password = overlay.querySelector('#posManagerPassword');
        const error = overlay.querySelector('.pos-manager-auth-error');
        const submit = overlay.querySelector('.pos-manager-auth-submit');
        overlay.querySelector('.pos-manager-auth-action strong').textContent = actionLabel || permissionName;
        let settled = false;
        const finish = value => {
            if (settled) return;
            settled = true;
            overlay.remove();
            style.remove();
            resolve(value);
        };
        overlay.querySelector('.pos-manager-auth-close').addEventListener('click', () => finish(false));
        overlay.querySelector('.pos-manager-auth-cancel').addEventListener('click', () => finish(false));
        overlay.addEventListener('mousedown', e => { if (e.target === overlay) finish(false); });
        overlay.addEventListener('keydown', e => { if (e.key === 'Escape') { e.preventDefault(); finish(false); } });
        password.focus();
        form.addEventListener('submit', async e => {
            e.preventDefault();
            const managerPassword = password.value;
            if (!managerPassword) {
                error.textContent = 'Please enter the manager password.';
                password.focus();
                return;
            }
            submit.disabled = true;
            submit.textContent = 'Verifying...';
            error.textContent = '';
            try {
                const response = await fetch(`${API_BASE_URL}/api/pos/auth/manager-authorise`, {
                    method: 'POST',
                    headers: getAuthHeaders(),
                    body: JSON.stringify({
                        Password: managerPassword,
                        Permission: permissionName
                    })
                });
                let result = {};
                try { result = await response.json(); } catch { }
                password.value = '';
                if (!response.ok || result.success !== true || result.authorised !== true) {
                    error.textContent = result.message || 'Manager authorisation was denied.';
                    submit.disabled = false;
                    submit.textContent = 'Authorise';
                    password.focus();
                    return;
                }
                finish(true);
            } catch (ex) {
                console.error('Manager authorisation request failed:', ex);
                error.textContent = 'Unable to contact the API. Please try again.';
                submit.disabled = false;
                submit.textContent = 'Authorise';
                password.focus();
            }
        });
    });
}

/*
 * Use this wrapper around restricted POS actions:
 * await runPosActionWithPermission('permission_column', 'Action description', () => { ... });
 * The callback runs once, only after normal permission or successful manager approval.
 */
async function runPosActionWithPermission(permissionName, actionLabel, actionCallback) {
    const approved = await ensurePosPermission(permissionName, actionLabel);
    if (!approved) return false;
    return typeof actionCallback === 'function' ? await actionCallback() : true;
}

async function parseApiResponse(response) {
    const text = await response.text();
    let result = {};
    try { result = text ? JSON.parse(text) : {}; } catch { result = { message: text }; }
    if (response.status === 401) {
        sessionStorage.removeItem('legend_systems_pos_token');
        window.location.replace('login.html');
        throw new Error(`Authentication failed (${response.status}). Please sign in again.`);
    }
    if (!response.ok) throw new Error(result.message || result.title || `HTTP ${response.status}`);
    return result;
}
function normalizeCategory(c) { return { id: c.id ?? c.ID ?? 0, code: String(c.code ?? c.Code ?? ''), description: String(c.description ?? c.Description ?? c.code ?? c.Code ?? '') }; }
function normalizePLUItem(i) { return [String(i.description ?? i.Description ?? ''), String(i.itemCode ?? i.ItemCode ?? ''), Number(i.sellingPrice ?? i.SellingPrice ?? i.sellingIncl1 ?? i.SellingIncl1 ?? 0), String(i.categoryCode ?? i.CategoryCode ?? cat)]; }
async function loadPLUCategories() {
    const grid = document.getElementById('grid');
    if (!getStoredPosToken()) {
        console.warn('POS authentication token missing.');
        if (grid) grid.innerHTML = '<div class="pluMessage">Please sign in to load POS products.</div>';
        return;
    }
    if (grid) grid.innerHTML = '<div class="pluMessage">Loading product categories...</div>';
    try {
        const r = await fetch(`${API_BASE_URL}/api/pos/plu/categories?storeCode=${encodeURIComponent(STORE_CODE)}`, { headers: getAuthHeaders() });
        const result = await parseApiResponse(r);
        categories = (Array.isArray(result) ? result : (result.data || result.Data || result.categories || result.Categories || []))
            .map(normalizeCategory)
            .filter(x => x.code);
        categoryPage = 0;
        catalogView = 'categories';
        products = [];
        cat = '';
        renderCategoryCards();
        // Load the real product count for each category without blocking the catalogue.
        loadCategoryItemCounts();
    } catch (e) {
        console.error('Category loading error:', e);
        if (grid) grid.innerHTML = '<div class="pluMessage">Unable to load categories. Check API connection and authentication.</div>';
    }
}

async function loadCategoryItemCounts() {
    const pending = categories.slice();
    let nextIndex = 0;
    const worker = async () => {
        while (nextIndex < pending.length) {
            const category = pending[nextIndex++];
            try {
                const q = new URLSearchParams({
                    category: category.code,
                    storeCode: STORE_CODE,
                    page: '1',
                    pageSize: '1'
                });
                const response = await fetch(`${API_BASE_URL}/api/pos/plu/items?${q}`, { headers: getAuthHeaders() });
                const result = await parseApiResponse(response);
                const pagination = result.pagination || result.Pagination || {};
                const total = pagination.totalRecords ?? pagination.TotalRecords ??
                    pagination.totalCount ?? pagination.TotalCount ??
                    result.totalRecords ?? result.TotalRecords ?? result.totalCount ?? result.TotalCount;
                category.itemCount = Number.isFinite(Number(total)) ? Number(total) : null;
            } catch (error) {
                console.warn(`Unable to load product count for category ${category.code}:`, error);
                category.itemCount = null;
            }
            if (catalogView === 'categories') {
                const card = Array.from(document.querySelectorAll('.catalog-category-card'))
                    .find(element => element.dataset.categoryCode === category.code);
                const count = card?.querySelector('.category-count');
                if (count) count.textContent = category.itemCount == null
                    ? 'Count unavailable'
                    : `${category.itemCount} ${category.itemCount === 1 ? 'product' : 'products'}`;
            }
        }
    };
    await Promise.all(Array.from({ length: Math.min(4, pending.length) }, () => worker()));
}

function renderCategoryCards() {
    const grid = document.getElementById('grid');
    const foot = document.getElementById('catalogPagination');
    const heading = document.getElementById('catalogHeading');
    const subtitle = document.getElementById('catalogSubheading');
    const back = document.getElementById('backToCategories');
    if (!grid) return;

    catalogView = 'categories';
    grid.classList.add('categories-view');
    if (heading) heading.textContent = 'Product Categories';
    if (subtitle) subtitle.textContent = 'Choose a category to browse its products';
    if (back) back.hidden = true;

    if (!categories.length) {
        grid.innerHTML = '<div class="pluMessage">No product categories found.</div>';
        if (foot) foot.innerHTML = '';
        return;
    }

    const start = categoryPage * CATEGORY_PAGE_SIZE;
    const visible = categories.slice(start, start + CATEGORY_PAGE_SIZE);
    grid.innerHTML = '';

    visible.forEach(category => {
        const card = document.createElement('button');
        card.type = 'button';
        card.className = 'catalog-category-card';
        card.title = category.code;

        const kind = document.createElement('span');
        kind.className = 'category-kind';
        kind.textContent = 'PRODUCT CATEGORY';

        const name = document.createElement('strong');
        name.textContent = category.description || category.code;

        const bottom = document.createElement('span');
        bottom.className = 'category-bottom';
        const code = document.createElement('span');
        code.className = 'category-count';
        code.textContent = category.itemCount == null
            ? 'Loading count...'
            : `${category.itemCount} ${category.itemCount === 1 ? 'product' : 'products'}`;
        card.dataset.categoryCode = category.code;
        const arrow = document.createElement('span');
        arrow.className = 'category-arrow';
        arrow.textContent = '›';
        bottom.append(code, arrow);
        card.append(kind, name, bottom);
        card.addEventListener('click', () => setCat(category.code, card));
        grid.appendChild(card);
    });

    if (foot) {
        const totalPages = Math.max(1, Math.ceil(categories.length / CATEGORY_PAGE_SIZE));
        foot.innerHTML = `<button type="button" onclick="previousCategoryPage()" ${categoryPage <= 0 ? 'disabled' : ''}>‹ Prev</button><b>Showing ${start + 1}–${Math.min(start + visible.length, categories.length)} of ${categories.length} categories · Page ${categoryPage + 1} of ${totalPages}</b><button type="button" onclick="nextCategoryPage()" ${start + CATEGORY_PAGE_SIZE >= categories.length ? 'disabled' : ''}>Next ›</button>`;
    }
}

function renderCategoryButtons() {
    // Kept as a compatibility wrapper for existing callers.
    renderCategoryCards();
}
function previousCategoryPage() {
    if (categoryPage <= 0) return;
    categoryPage--;
    renderCategoryCards();
}
function nextCategoryPage() {
    if ((categoryPage + 1) * CATEGORY_PAGE_SIZE >= categories.length) return;
    categoryPage++;
    renderCategoryCards();
}

async function loadPLUItems(categoryCode, page = 1) {
    if (pluLoading) return;
    pluLoading = true;
    itemPage = page;
    catalogView = 'products';
    cat = categoryCode;
    const grid = document.getElementById('grid');
    if (grid) grid.classList.remove('categories-view');
    const heading = document.getElementById('catalogHeading');
    const subtitle = document.getElementById('catalogSubheading');
    const back = document.getElementById('backToCategories');
    if (heading) heading.textContent = categories.find(x => x.code === categoryCode)?.description || categoryCode;
    if (subtitle) subtitle.textContent = 'Select a product to add it to the current sale';
    if (back) back.hidden = false;
    if (grid) grid.innerHTML = '<div class="pluMessage">Loading products...</div>';
    try {
        const q = new URLSearchParams({ category: categoryCode, storeCode: STORE_CODE, page: String(page), pageSize: String(PLU_ITEM_PAGE_SIZE) });
        const r = await fetch(`${API_BASE_URL}/api/pos/plu/items?${q}`, { headers: getAuthHeaders() });
        const result = await parseApiResponse(r);
        products = (Array.isArray(result) ? result : (result.data || result.Data || result.items || result.Items || [])).map(normalizePLUItem);
        const pg = result.pagination || result.Pagination || {};
        itemPage = Number(pg.page || pg.Page || page);
        itemTotalPages = Math.max(1, Number(pg.totalPages || pg.TotalPages || 1));
        itemTotalRecords = Number(pg.totalRecords || pg.TotalRecords || products.length);
        renderGrid();
        renderItemPagination();
    } catch (e) {
        console.error('PLU item loading error:', e);
        if (grid) grid.innerHTML = '<div class="pluMessage">Unable to load products for this category.</div>';
        renderItemPagination();
    } finally {
        pluLoading = false;
    }
}

function showPLUCategories() {
    if (pluLoading) return;
    products = [];
    itemPage = 1;
    itemTotalPages = 1;
    itemTotalRecords = 0;
    renderCategoryCards();
}

async function loadNegativeStockParameter() {
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/parameters`, { headers: getAuthHeaders() });
        const result = await parseApiResponse(response);
        const parameters = result.data || result.Data || {};
        const value = parameters.negative_stock ?? parameters.NegativeStock ?? parameters.negativeStock;
        negativeStockAllowed = Number(value ?? 0) !== 0;
        negativeStockParameterLoaded = true;
        console.log('Negative stock parameter loaded:', negativeStockAllowed ? 'Allowed' : 'Blocked');
    } catch (error) {
        console.error('Unable to load negative_stock parameter. Stock validation will block sales until parameters load.', error);
        negativeStockAllowed = false;
        negativeStockParameterLoaded = false;
    }
}

let useSmartInvoice = true;

async function loadUseSmartInvoiceParameter() {
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/parameters`, { headers: getAuthHeaders() });
        const result = await parseApiResponse(response);
        const parameters = result.data || result.Data || result.parameters || result.Parameters || result;
        const value = parameters.use_smart_invoice ?? parameters.UseSmartInvoice ?? parameters.useSmartInvoice;
        useSmartInvoice = Number(value ?? 1) === 1;
        const checkbox = document.getElementById('quickScan');
        if (checkbox) checkbox.checked = useSmartInvoice;
        console.log('Quick Scan setting loaded:', useSmartInvoice ? 1 : 0);
    } catch (error) {
        console.error('Unable to load use_smart_invoice parameter:', error);
    }
}

async function saveUseSmartInvoiceParameter(enabled) {
    useSmartInvoice = !!enabled;
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/parameters/use-smart-invoice`, {
            method: 'PUT',
            headers: { ...getAuthHeaders(), 'Content-Type': 'application/json' },
            body: JSON.stringify({ useSmartInvoice })
        });
        await parseApiResponse(response);
        console.log('Quick Scan parameter saved:', useSmartInvoice ? 1 : 0);
    } catch (error) {
        console.error('Unable to save use_smart_invoice parameter:', error);
        PosDialog.error('Parameter Save Failed', 'Quick Scan setting could not be saved.');
    } finally {
        setTimeout(() => focusItemCode(), 100);
    }
}

async function getItemStock(code) {
    // Always retrieve fresh stock so changes made in the inventory grid are reflected immediately.
    const q = new URLSearchParams({ storeCode: STORE_CODE, search: code, page: '1', pageSize: '10' });
    const response = await fetch(`${API_BASE_URL}/api/pos/items/lookup?${q}`, { headers: getAuthHeaders() });
    const result = await parseApiResponse(response);
    const rows = Array.isArray(result) ? result : (result.data || result.Data || result.items || result.Items || []);
    const item = rows.find(x => String(x.itemCode ?? x.ItemCode ?? x.code ?? x.Code ?? '') === String(code));
    if (!item) throw new Error(`Stock information was not found for item ${code}.`);
    const stock = Number(item.qtyOnHand ?? item.QtyOnHand ?? item.quantityOnHand ?? item.QuantityOnHand ?? item.onHand ?? item.OnHand ?? 0);
    const description = String(item.description ?? item.Description ?? item.description_1 ?? item.Description_1 ?? item.itemDescription ?? item.ItemDescription ?? '');
    return { stock, description };
}
async function validateStock(code, requestedQty, additionalCartQty = 0) {
    if (quotationMode || negativeStockAllowed) return true;
    const stockInfo = await getItemStock(code);
    const stock = stockInfo.stock;
    const description = stockInfo.description;
    const itemLabel = description ? `${code} - ${description}` : code;
    // Count only positive sale quantities. Negative return lines must not
    // reduce the quantity being checked against available stock.
    const alreadyInCart = cart
        .filter(x => String(x[1]) === String(code) && Number(x.qty || 0) > 0)
        .reduce((sum, x) => sum + Number(x.qty || 0), 0);
    const totalRequested = alreadyInCart + Math.abs(Number(additionalCartQty || requestedQty || 0));
    if (stock <= 0) {
        showInsufficientStock(code, description, stock);
        focusItemCode();
        return false;
    }
    if (totalRequested > stock) {
        showInsufficientStock(code, description, stock, totalRequested);
        focusItemCode();
        return false;
    }
    return true;
}

// Blocking insufficient-stock dialog matching the requested POS design.
function showInsufficientStock(itemCode, description, availableQty, requestedQty = null) {
    const existing = document.getElementById('stockAlertOverlay');
    if (existing) existing.remove();

    const overlay = document.createElement('div');
    overlay.id = 'stockAlertOverlay';
    overlay.innerHTML = `
        <div class="stock-alert-modal" role="alertdialog" aria-modal="true" aria-labelledby="stockAlertTitle">
            <div class="stock-alert-header">
                <div class="stock-alert-icon">!</div>
                <div><h2 id="stockAlertTitle">Insufficient Stock</h2><p>Stock validation failed</p></div>
            </div>
            <div class="stock-alert-details">
                <div><strong>Item Code:</strong> <code></code></div>
                <div class="stock-alert-description"><strong>Description:</strong> <span></span></div>
                <div><strong>Available Quantity:</strong> <span class="stock-alert-qty"></span></div>
                ${requestedQty !== null ? `<div><strong>Requested Quantity:</strong> <span class="stock-alert-requested"></span></div>` : ''}
            </div>
            <button type="button" class="stock-alert-ok">OK</button>
        </div>`;

    const style = document.createElement('style');
    style.textContent = `
        #stockAlertOverlay{position:fixed;inset:0;z-index:1000000;background:rgba(0,0,0,.82);display:flex;align-items:center;justify-content:center;padding:20px}
        .stock-alert-modal{width:min(460px,100%);background:#303030;color:#f5f5f5;border:2px solid #dc3545;border-radius:16px;padding:22px 18px 16px;box-shadow:0 25px 80px rgba(0,0,0,.6);font-family:inherit}
        .stock-alert-header{display:flex;align-items:center;gap:12px;margin-bottom:20px}
        .stock-alert-icon{width:44px;height:44px;border-radius:13px;background:#dc3545;color:#fff;display:flex;align-items:center;justify-content:center;font-size:25px;font-weight:bold;flex-shrink:0}
        .stock-alert-header h2{margin:0 0 5px;font-size:18px;font-weight:700}
        .stock-alert-header p{margin:0;color:#d1d1d1;font-size:14px}
        .stock-alert-details{font-size:14px;line-height:1.7;display:flex;flex-direction:column;gap:12px;margin-bottom:20px}
        .stock-alert-details code{background:#202020;padding:2px 5px;border-radius:4px;color:#fff;word-break:break-word}
        .stock-alert-description span{display:block;margin-top:3px;line-height:1.6;word-break:break-word}
        .stock-alert-ok{width:100%;height:50px;border:0;border-radius:9px;background:#0879cf;color:#fff;font-size:15px;font-weight:600;cursor:pointer}
        .stock-alert-ok:hover{background:#0b8be8}
    `;
    document.head.appendChild(style);
    document.body.appendChild(overlay);
    overlay.querySelector('code').textContent = String(itemCode || '');
    overlay.querySelector('.stock-alert-description span').textContent = description || 'Description unavailable';
    overlay.querySelector('.stock-alert-qty').textContent = Number(availableQty || 0).toLocaleString();
    if (requestedQty !== null) overlay.querySelector('.stock-alert-requested').textContent = Number(requestedQty || 0).toLocaleString();

    const ok = overlay.querySelector('.stock-alert-ok');
    const close = () => { overlay.remove(); style.remove(); focusItemCode(); };
    ok.addEventListener('click', close);
    ok.focus();
    // Deliberately prevent dismissal by backdrop click or Escape. Only OK closes it.
    overlay.addEventListener('click', e => { if (e.target === overlay) e.stopPropagation(); });
    document.addEventListener('keydown', function blockEscape(e) {
        if (overlay.isConnected && e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); }
    }, true);

}

function setReturnMode(enabled) {
    returnMode = Boolean(enabled);
    const button = document.getElementById('returnModeBtn');
    if (button) {
        button.classList.toggle('active', returnMode);
        button.setAttribute('aria-pressed', returnMode ? 'true' : 'false');
        button.title = returnMode
            ? 'Return mode is active. The next item added will be a refund.'
            : 'Add the next item as a normal sale';
    }
}

function updateQuotationModeUI() {
    const quoteButton = document.querySelector('button[onclick="saveQuote()"]');
    const tenderButton = document.querySelector('button[onclick="tender()"]');
    const holdButton = document.querySelector('button[onclick="suspend()"]');

    if (quoteButton) {
        quoteButton.classList.toggle('quotation-active', quotationMode);
        quoteButton.textContent = quotationMode ? '✓ Save Quotation' : '▣ Save Quote';
        quoteButton.style.backgroundColor = quotationMode ? '#16a34a' : '';
        quoteButton.style.borderColor = quotationMode ? '#16a34a' : '';
        quoteButton.style.color = quotationMode ? '#ffffff' : '';
        quoteButton.disabled = quotationSaveInProgress;
        quoteButton.title = quotationMode
            ? 'Quotation mode is active. Click again to save the quotation.'
            : 'Click to start creating a quotation';
    }

    if (holdButton) {
        holdButton.disabled = quotationMode;
        holdButton.style.opacity = quotationMode ? '0.45' : '';
        holdButton.style.cursor = quotationMode ? 'not-allowed' : '';
        holdButton.title = quotationMode
            ? 'Hold Sale is disabled while creating a quotation.'
            : 'Hold the current sale';
    }

    if (tenderButton) {
        tenderButton.disabled = quotationMode;
        tenderButton.style.opacity = quotationMode ? '0.45' : '';
        tenderButton.style.cursor = quotationMode ? 'not-allowed' : '';
        tenderButton.title = quotationMode
            ? 'Tender / Payment is disabled while creating a quotation.'
            : 'Proceed to payment';
    }
}

function setQuotationMode(enabled) {
    quotationMode = Boolean(enabled);
    if (quotationMode) setReturnMode(false);
    updateQuotationModeUI();
}

//function toggleReturnMode() {
//    if (quotationMode) {
//        PosDialog.warning('Quotation In Progress', 'Finish or clear the quotation before entering Return Mode.');
//        return;
//    }
//    setReturnMode(!returnMode);
//    if (returnMode) {
//        PosDialog?.info?.('Return Mode', 'The next item you add will be entered as a negative quantity for refund.');
//    }
//    focusItemCode();
//}


async function toggleReturnMode() {

    if (quotationMode) {
        PosDialog.warning(
            'Quotation In Progress',
            'Finish or clear the quotation before entering Return Mode.'
        );
        return;
    }

    // Allow the cashier to switch Return Mode off without authorisation.
    if (returnMode) {
        setReturnMode(false);
        focusItemCode();
        return;
    }

    // Check POSCreditNote permission before activating Return Mode.
    if (!hasPosPermission('POSCreditNote')) {

        const approved = await showManagerAuthorisation(
            'POSCreditNote',
            'Access Return Mode'
        );

        if (!approved) {
            setReturnMode(false);
            focusItemCode();
            return;
        }
    }

    // Activate Return Mode after successful authorisation.
    setReturnMode(true);

    PosDialog.info(
        'Return Mode',
        'Return Mode is active. The next item you add will be entered as a negative quantity for refund.'
    );

    focusItemCode();
}


function consumeReturnMode() {
    if (returnMode) setReturnMode(false);
}

function fmt(n) { return 'R' + (+n).toFixed(2) }
function renderGrid() {
    const grid = document.getElementById('grid');
    if (!grid) return;
    grid.innerHTML = '';
    const renderedProducts = products.map(p => {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'product';
        button.dataset.itemCode = String(p[1]);

        const name = document.createElement('span');
        name.className = 'name';
        name.textContent = p[0];

        const code = document.createElement('span');
        code.className = 'code';
        code.textContent = p[1];

        const price = document.createElement('span');
        price.className = 'price';
        price.textContent = fmt(p[2]);

        const stock = document.createElement('span');
        stock.className = 'stock-on-hand';
        stock.textContent = 'SOH: ...';
        stock.setAttribute('aria-label', 'Stock on hand loading');

        button.append(name, code, price, stock);
        button.addEventListener('click', () => selectProduct(p[1]));
        grid.appendChild(button);
        return { code: String(p[1]), stockElement: stock };
    });

    // Load stock for the visible page only, in small batches to avoid
    // overwhelming the item lookup endpoint. The existing stock lookup used
    // by sale validation is reused so the displayed figure matches POS stock.
    (async () => {
        for (let i = 0; i < renderedProducts.length; i += 5) {
            const batch = renderedProducts.slice(i, i + 5);
            await Promise.all(batch.map(async entry => {
                try {
                    let stockInfo = stockCache.get(entry.code);
                    if (!stockInfo) {
                        stockInfo = await getItemStock(entry.code);
                        stockCache.set(entry.code, stockInfo);
                    }
                    if (entry.stockElement.isConnected) {
                        entry.stockElement.textContent = `SOH: ${Number(stockInfo.stock).toLocaleString()}`;
                        entry.stockElement.setAttribute('aria-label', `Stock on hand ${stockInfo.stock}`);
                    }
                } catch (error) {
                    if (entry.stockElement.isConnected) {
                        entry.stockElement.textContent = 'SOH: —';
                        entry.stockElement.setAttribute('aria-label', 'Stock on hand unavailable');
                    }
                    console.warn(`Unable to load stock on hand for ${entry.code}:`, error);
                }
            }));
        }
    })();
}
function renderItemPagination() {
    const foot = document.getElementById('catalogPagination');
    if (!foot) return;
    foot.innerHTML = `<button onclick="changeItemPage(-1)" ${itemPage <= 1 ? 'disabled' : ''}>Prev</button><b>Page ${itemPage} of ${itemTotalPages} · ${itemTotalRecords} items</b><button onclick="changeItemPage(1)" ${itemPage >= itemTotalPages ? 'disabled' : ''}>Next</button>`;
}
function changeItemPage(direction) {
    const next = itemPage + direction;
    if (next < 1 || next > itemTotalPages || pluLoading) return;
    loadPLUItems(cat, next);
}
(function ensureServiceCartStyles() {
    if (document.getElementById('serviceCartStyles')) return;
    const style = document.createElement('style');
    style.id = 'serviceCartStyles';
    style.textContent = `
      .service-cart-line{background:rgba(8,121,207,.055)}
      .pos-service-label{display:block;font-size:10px;line-height:1.2;color:#0879cf;font-weight:700;letter-spacing:.35px;margin-top:3px}
      .thead,.row{min-width:0 !important;width:100% !important;box-sizing:border-box}
      .thead > span,.row > span{text-align:left !important;min-width:0}
      #cart{width:100%;min-width:0;overflow-x:hidden}
    `;
    document.head.appendChild(style);
})();
function render() {
    if (!cart.some(p => p[1] === selectedCartCode)) selectedCartCode = null;

    const header = document.querySelector('.thead');
    if (header) {
        header.innerHTML = '<span>Item Code</span><span>Description</span><span>Qty</span><span>Disc %</span><span>VAT %</span><span>Incl. Price</span><span>Total Line</span>';
        header.style.gridTemplateColumns = '.90fr 2.5fr .38fr .38fr .38fr .82fr 1fr';
    }

    const safe = value => String(value ?? '').replace(/[&<>"']/g, ch => ({
        '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
    })[ch]);

    const cartHost = document.getElementById('cart');
    if (!cartHost) return;

    cartHost.innerHTML = cart.map((p, i) => {
        const qty = Number(p.qty || 0);
        const gross = Number(p[2] || 0) * qty;
        const rate = Number(p.taxPer ?? customerTaxRate ?? 0);

        // Keep the existing discount amount and derive the displayed percentage
        // when a percentage was not explicitly stored for the line.
        p.taxPer = rate;
        p.taxAmnt = rate > 0 ? gross * rate / (100 + rate) : 0;
        p.type = String(p.type || 'I').toUpperCase();
        p.taxType = String(p.taxType ?? p.taxCode ?? customerTaxCode ?? '').trim();
        p.disAmnt = Number(p.disAmnt || 0);

        const lineGrossAbs = Math.abs(Number(p[2] || 0) * qty);
        const storedDiscountPercent = Number(p.discountPercent);
        const discountPercent = Number.isFinite(storedDiscountPercent) && storedDiscountPercent !== 0
            ? storedDiscountPercent
            : (lineGrossAbs > 0 ? Math.abs(p.disAmnt) / lineGrossAbs * 100 : 0);

        const isService = p.isExternalService === true;
        const grid = '.90fr 2.5fr .38fr .38fr .38fr .82fr 1fr';

        return `<div class="row ${selectedCartCode === p[1] ? 'selected' : ''} ${isService ? 'service-cart-line' : ''}" onclick="selectCartRow('${safe(p[1])}')" style="grid-template-columns:${grid}">
            <span title="${safe(p[1])}">${safe(p[1])}</span>
            <span title="${safe(p[0])}">${safe(p[0])}${isService ? '<small class="pos-service-label">SERVICE · ' + safe(p.networkName || p.serviceCategory || 'Smartcall') + '</small>' : ''}</span>
            <span onclick="event.stopPropagation()">${qty.toFixed(2)}</span>
            <span>${discountPercent.toFixed(2)}%</span>
            <span>${rate.toFixed(2)}%</span>
            <span>${fmt(p[2])}</span>
            <span>${fmt(gross)}</span>
        </div>`;
    }).join('');

    const t = cart.reduce((sum, p) => sum + Number(p[2] || 0) * Number(p.qty || 0), 0);
    const vat = cart.reduce((sum, p) => {
        const lineGross = Number(p[2] || 0) * Number(p.qty || 0);
        const lineRate = Number(p.taxPer ?? customerTaxRate ?? 0);
        return sum + (lineRate > 0 ? lineGross * lineRate / (100 + lineRate) : 0);
    }, 0);

    document.getElementById('subtotal').textContent = fmt(t - vat);
    document.getElementById('discount').textContent = fmt(cart.reduce((sum, p) => sum + Number(p.disAmnt || 0), 0));
    document.getElementById('total').textContent = fmt(t);
    document.getElementById('vat').textContent = fmt(vat);
    document.getElementById('tenderAmount').textContent = fmt(t);
}
// Update a cart line quantity without losing the entered value when stock is available.
async function updateCartQty(index, value) {
    const item = cart[index];
    if (!item) return;

    const enteredQty = parseInt(value, 10);
    if (!Number.isInteger(enteredQty) || enteredQty === 0) {
        render();
        return;
    }
    const requestedQty = Math.abs(enteredQty) * (Number(item.qty || 0) < 0 ? -1 : 1);

    if (!item.isExternalService && requestedQty > 0 && !quotationMode && !negativeStockAllowed) {
        try {
            const stockInfo = await getItemStock(item[1]);
            const otherQty = cart.reduce((sum, line, i) =>
                i !== index && line[1] === item[1] && Number(line.qty || 0) > 0
                    ? sum + Number(line.qty || 0)
                    : sum, 0);
            const totalRequested = otherQty + requestedQty;

            if (stockInfo.stock <= 0 || totalRequested > stockInfo.stock) {
                showInsufficientStock(item[1], stockInfo.description, stockInfo.stock, totalRequested);
                focusItemCode();
                // Keep the previously valid quantity; do not silently clamp or reset it.
                render();
                return;
            }
        } catch (error) {
            console.error('Stock validation failed while changing quantity:', error);
            PosDialog.error('Stock Validation Failed', error.message || 'Unable to verify stock. Please try again.');
            render();
            return;
        }
    }

    item.qty = requestedQty;
    render();
}

function selectCartRow(code) { selectedCartCode = code; render(); }
async function add(code, quantity = 1) {
    if (!negativeStockParameterLoaded) { PosDialog.warning('Please Wait', 'Stock settings are still loading.'); return false; }
    let p = products.find(x => x[1] === code) || (pendingProduct && pendingProduct[1] === code ? pendingProduct : null);
    if (!p) return false;

    const isReturn = returnMode;
    const signedQuantity = Math.abs(Number(quantity || 1)) * (isReturn ? -1 : 1);
    // Returned goods must not be blocked by the available-stock check.
    if (!p.isExternalService && !isReturn && !quotationMode && !(await validateStock(code, Math.abs(signedQuantity), Math.abs(signedQuantity)))) return false;

    // Keep sale and return quantities on separate lines for the same item.
    let f = cart.find(x => x[1] === code && Math.sign(Number(x.qty || 0)) === Math.sign(signedQuantity));
    if (f) f.qty += signedQuantity;
    else cart.push({ ...p, qty: signedQuantity, taxPer: Number(customerTaxRate || 0), taxAmnt: 0, type: 'I', taxType: String(customerTaxCode || '').trim(), disAmnt: 0 });

    render();
    consumeReturnMode();
    return true;
}
async function selectProduct(code) {
    let p = products.find(x => x[1] === code);
    if (!p) return;
    let price = Number(p[2]);
    if (window.currentPOSCustomer) {
        try { const excl = await fetchRegimePrice(code, customerPriceRegime); price = excl * (1 + customerTaxRate / 100); }
        catch (e) { console.warn('Customer-regime price lookup failed; using PLU price.', e); }
    }
    const selected = [...p]; selected[2] = price;
    if (document.getElementById('quickScan').checked) {
        resetPendingItemLineDiscount();
        await add(code, 1);
        const inCart = cart.find(x => x[1] === code);
        if (inCart) inCart[2] = price;
        render(); return;
    }
    resetPendingItemLineDiscount();
    pendingProduct = selected;
    document.getElementById('code').value = selected[1];
    document.getElementById('desc').value = selected[0];
    document.getElementById('inclPrice').value = fmt(price);
    document.getElementById('qty').value = '1';
    document.getElementById('lineTotal').value = fmt(price);
    let q = document.getElementById('qty'); q.focus(); q.select();
}
async function commitPendingQty() {
    if (!pendingProduct) return;

    const qtyInput = document.getElementById('qty');
    const quantity = parseInt(qtyInput.value, 10);
    if (!Number.isInteger(quantity) || quantity < 1) return;

    // Use an entered Inclusive Price only when the cashier has the normal
    // permission or manager approval for this currently loaded item.
    const priceInput = document.getElementById('inclPrice');
    const priceChangeAllowed =
        hasPosPermission('POSAllowPriceChange') ||
        pendingItemPriceChangeApproved;

    let finalPrice = Number(pendingProduct[2] || 0);

    if (priceChangeAllowed && priceInput) {
        const enteredPrice = Number(
            String(priceInput.value || '').replace(/[^0-9.]/g, '')
        );
        if (Number.isFinite(enteredPrice)) {
            finalPrice = enteredPrice;
        }
    }
    const selected = [...pendingProduct];
    // Use the description currently typed in the Description textbox.
    const enteredDescription = String(document.getElementById('desc')?.value || '').trim();
    if (enteredDescription) selected[0] = enteredDescription;
    selected[2] = finalPrice;
    pendingProduct = selected;

    const isReturn = returnMode;
    if (!selected.isExternalService && !isReturn && !quotationMode && !(await validateStock(selected[1], quantity, quantity))) return;

    const signedQuantity = isReturn ? -Math.abs(quantity) : Math.abs(quantity);
    const code = selected[1];
    const discountAllowed = hasPosPermission('POSLineDiscount') || pendingItemLineDiscountApproved;
    const enteredDiscountPct = discountAllowed ? Math.max(0, Number(document.getElementById('discountPct')?.value || 0)) : 0;
    const enteredDiscountAmount = discountAllowed ? Math.max(0, Number(String(document.getElementById('discountAmt')?.value || '').replace(/[^0-9.]/g, '') || 0)) : 0;
    const lineGrossAbs = Math.abs(finalPrice * signedQuantity);
    const lineDiscount = Math.min(lineGrossAbs, enteredDiscountAmount > 0 ? enteredDiscountAmount : lineGrossAbs * enteredDiscountPct / 100);
    const appliedDiscountPercent = lineGrossAbs > 0 ? (lineDiscount / lineGrossAbs) * 100 : 0;

    const existing = cart.find(x => String(x[1]) === String(code) && Math.sign(Number(x.qty || 0)) === Math.sign(signedQuantity));
    if (existing) {
        const previousGross = Math.abs(Number(existing[2] || 0) * Number(existing.qty || 0));
        const previousDiscount = Math.abs(Number(existing.disAmnt || 0));
        existing.qty += signedQuantity;
        existing[0] = selected[0]; existing[2] = finalPrice;
        const combinedDiscount = previousDiscount + lineDiscount;
        const combinedGross = previousGross + lineGrossAbs;
        existing.disAmnt = isReturn ? -combinedDiscount : combinedDiscount;
        existing.discountPercent = combinedGross > 0 ? combinedDiscount / combinedGross * 100 : 0;
    } else {
        cart.push({ ...selected, qty: signedQuantity, taxPer: Number(customerTaxRate || 0), taxAmnt: 0, type: 'I', taxType: String(customerTaxCode || '').trim(), disAmnt: isReturn ? -lineDiscount : lineDiscount, discountPercent: appliedDiscountPercent });
    }

    render();
    consumeReturnMode();
    // Approval expires immediately after this one loaded item is added.
    pendingProduct = null;
    resetPendingItemLineDiscount();
    document.getElementById('code').value = '';
    document.getElementById('desc').value = '';
    document.getElementById('qty').value = '1';
    document.getElementById('inclPrice').value = 'R0.00';
    document.getElementById('lineTotal').value = 'R0.00';
    focusItemCode();
}

async function addByCode() {
    const codeInput = document.getElementById('code');
    const code = String(codeInput?.value || '').trim();

    if (!code) {
        focusItemCode();
        return;
    }

    if (!negativeStockParameterLoaded) {
        PosDialog.warning('Please Wait', 'Stock settings are still loading. Please try again.');
        focusItemCode();
        return;
    }

    try {
        // Search using either item code or barcode.
        let p = products.find(x =>
            String(x[1]).trim().toLowerCase() === code.toLowerCase() ||
            String(x[4] || '').trim().toLowerCase() === code.toLowerCase()
        );

        if (!p) {
            const query = new URLSearchParams({
                itemCode: code,
                barcode: code,
                storeCode: STORE_CODE
            });

            const response = await fetch(
                `${API_BASE_URL}/api/pos/plu/lookup?${query}`,
                { headers: getAuthHeaders() }
            );

            const result = await parseApiResponse(response);
            const item = result.data || result.Data || result.item || result.Item || result;

            p = normalizePLUItem(item);

            if (!p[1]) {
                throw new Error('Item was not found.');
            }

            products.push(p);
        }

        // Validate stock for sales only. Returns add stock back and may be entered even at zero stock.
        if (!returnMode && !quotationMode && !negativeStockAllowed) {
            const stockInfo = await getItemStock(p[1]);
            const existingQty = cart
                .filter(x => String(x[1]) === String(p[1]) && Number(x.qty || 0) > 0)
                .reduce((sum, x) => sum + Number(x.qty || 0), 0);

            if (stockInfo.stock <= existingQty) {
                codeInput.value = '';
                showInsufficientStock(
                    p[1],
                    stockInfo.description || p[0],
                    stockInfo.stock,
                    existingQty + 1
                );
                focusItemCode();
                return;
            }
        }

        if (document.getElementById('quickScan').checked) {
            resetPendingItemLineDiscount();
            const added = await add(p[1], 1);

            if (!added) {
                codeInput.value = '';
                focusItemCode();
                return;
            }

            codeInput.value = '';
            document.getElementById('desc').value = '';
            document.getElementById('qty').value = '1';
            document.getElementById('inclPrice').value = 'R0.00';
            document.getElementById('lineTotal').value = 'R0.00';

            pendingProduct = null;
            focusItemCode();
            return;
        }

        // Quick Scan OFF: load the item. Discount approval is requested only if a discount field is edited.
        resetPendingItemLineDiscount();
        pendingProduct = [...p];
        codeInput.value = p[1];
        document.getElementById('desc').value = p[0];
        document.getElementById('inclPrice').value = fmt(p[2]);
        document.getElementById('qty').value = '1';
        document.getElementById('lineTotal').value = fmt(p[2]);
        const qtyInput = document.getElementById('qty');
        qtyInput.focus();
        qtyInput.select();

    } catch (error) {
        console.error('Item code/barcode lookup failed:', error);

        // Clear the unsuccessful item code.
        codeInput.value = '';
        document.getElementById('desc').value = '';
        document.getElementById('qty').value = '1';
        document.getElementById('inclPrice').value = 'R0.00';
        document.getElementById('lineTotal').value = 'R0.00';

        pendingProduct = null;
        resetPendingItemLineDiscount();

        showItemNotFoundModal(code);
    }
}

function showItemNotFoundModal(searchValue) {
    const existing = document.getElementById('itemNotFoundModal');
    if (existing) existing.remove();

    const overlay = document.createElement('div');
    overlay.id = 'itemNotFoundModal';
    overlay.style.cssText = 'position:fixed;inset:0;z-index:100000;background:rgba(0,0,0,.65);display:flex;align-items:center;justify-content:center;padding:20px;';
    overlay.innerHTML = `
        <div role="dialog" aria-modal="true" aria-labelledby="itemNotFoundTitle" style="width:min(420px,95vw);background:var(--modal-bg,#25282d);color:var(--text-color,#fff);border:1px solid var(--pos-border,#555);border-radius:12px;padding:24px;box-shadow:0 20px 60px rgba(0,0,0,.5);text-align:center;">
            <div style="font-size:42px;color:#e74c3c;margin-bottom:10px;">&#9888;</div>
            <h3 id="itemNotFoundTitle" style="margin:0 0 12px;">Item Not Found</h3>
            <p style="margin:0 0 20px;">The item <strong>${escapeHtml(String(searchValue || ''))}</strong> cannot be found.</p>
            <button type="button" id="itemNotFoundOk" style="min-width:100px;padding:10px 24px;border:0;border-radius:6px;background:#0d84d6;color:#fff;font-weight:600;cursor:pointer;">OK</button>
        </div>`;
    document.body.appendChild(overlay);
    const ok = overlay.querySelector('#itemNotFoundOk');
    ok.focus();
    ok.addEventListener('click', () => { overlay.remove(); focusItemCode(); });
}

function escapeHtml(value) {
    return String(value).replace(/[&<>\"']/g, ch => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '\"': '&quot;', "'": '&#39;' }[ch]));
}

function focusItemCode() {
    const input = document.getElementById('code');
    if (!input) return;

    // Restore focus after button clicks, cart rendering, or dialogs finish.
    requestAnimationFrame(() => {
        input.focus();
        input.select();
    });
    setTimeout(() => {
        input.focus();
        input.select();
    }, 100);
}
function searchItem() {
    const modal = document.getElementById('itemLookupModal');
    const frame = document.getElementById('itemLookupFrame');
    if (!modal || !frame) return;
    frame.src = 'item-list.html';
    modal.classList.add('show');
    modal.setAttribute('aria-hidden', 'false');
}

function closeItemLookup() {
    const modal = document.getElementById('itemLookupModal');
    if (!modal) return;
    modal.classList.remove('show');
    modal.setAttribute('aria-hidden', 'true');
}

document.getElementById('itemLookupModal')?.addEventListener('click', function (e) {
    if (e.target === this) closeItemLookup();
});

document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') { closeItemLookup(); closeSalesRepLookup(); }
});

function addSmartcallServiceToCart(data) {
    if (!data || !data.productId) {
        PosDialog.error('Unable to Add Service', 'The Smartcall product ID is missing.');
        return;
    }
    if (quotationMode) {
        PosDialog.warning('Quotation Mode', 'Third-party services cannot be added to a quotation.');
        return;
    }

    const productId = String(data.productId).trim();
    const amount = Number(data.amount || 0);
    if (!productId || !Number.isFinite(amount) || amount <= 0) {
        PosDialog.error('Invalid Service', 'A valid Smartcall product ID and amount are required.');
        return;
    }

    const utility = !!data.meterReference;
    const customerReference = String(data.customerReference || data.cellphoneNumber || data.meterReference || '').trim();
    const serviceLine = [
        String(data.productName || 'Smartcall Service'),
        productId,
        amount,
        'SERVICE'
    ];
    Object.assign(serviceLine, {
        qty: 1,
        taxPer: Number(customerTaxRate || 0),
        taxAmnt: 0,
        taxType: String(customerTaxCode || '').trim(),
        disAmnt: 0,
        type: 'I',
        unit: 'EA',
        isExternalService: true,
        serviceProvider: 'SMARTCALL',
        serviceCategory: String(data.productType || data.typeCode || 'Service'),
        networkId: String(data.networkId || ''),
        networkName: String(data.networkName || ''),
        smartcallProductId: productId,
        productType: String(data.productType || ''),
        productTypeCode: String(data.typeCode || ''),
        cellphoneNumber: utility ? '' : String(data.cellphoneNumber || ''),
        meterReference: String(data.meterReference || ''),
        customerReference,
        accountType: String(data.accountType || ''),
        serviceAmount: amount,
        smartcallProduct: data.rawProduct || null
    });

    cart.push(serviceLine);
    selectedCartCode = productId;
    render();
    PosDialog.success('Service Added', `${serviceLine[0]} has been added to the current sale.`);
}

window.addEventListener('message', async function (event) {
    if (event.data?.type === 'BACKOFFICE_POS_SMARTCALL_ADD_SERVICE') {
        addSmartcallServiceToCart(event.data.service);
        return;
    }
    if (event.data?.type === 'BACKOFFICE_POS_LOAD_QUOTATION') {
        handleQuotationLoadRequest(event.data);
        return;
    }
    if (!event.data || event.data.type !== 'BACKOFFICE_POS_ITEM_SELECTED') return;

    const item = event.data.item;
    let selectedPrice = Number(item.price);
    if (window.currentPOSCustomer) { try { const excl = await fetchRegimePrice(item.code, customerPriceRegime); selectedPrice = excl * (1 + customerTaxRate / 100); } catch (e) { console.warn('Customer regime price lookup failed:', e); } }
    const selectedProduct = [item.description, item.code, selectedPrice, 'MAIN'];

    if (document.getElementById('quickScan').checked) {
        // Quick Scan ON: validate stock before adding directly to the sale grid.
        if (!quotationMode && !(await validateStock(item.code, 1, 1))) { closeItemLookup(); return; }
        let existing = cart.find(x => x[1] === item.code);
        if (existing) existing.qty += 1;
        else cart.push({ ...selectedProduct, qty: 1, taxPer: Number(customerTaxRate || 0), taxAmnt: 0, type: 'I', taxType: String(customerTaxCode || '').trim(), disAmnt: 0 });
        render();

        // Clear the entry fields because the item went directly into the sale.
        document.getElementById('code').value = '';
        document.getElementById('desc').value = '';
        document.getElementById('qty').value = '1';
        document.getElementById('inclPrice').value = 'R0.00';
        document.getElementById('lineTotal').value = 'R0.00';
        pendingProduct = null;
    } else {
        // Quick Scan OFF: populate the entry fields only.
        pendingProduct = selectedProduct;
        document.getElementById('code').value = item.code;
        document.getElementById('desc').value = item.description;
        document.getElementById('inclPrice').value = fmt(Number(item.price));
        document.getElementById('qty').value = '1';
        document.getElementById('lineTotal').value = fmt(Number(item.price));

        const qtyInput = document.getElementById('qty');
        qtyInput.focus();
        qtyInput.select();
    }

    closeItemLookup();
});

function ensurePOSLookupOverlay(id, frameId, title, showHeader = true) {
    let overlay = document.getElementById(id);
    let frame = document.getElementById(frameId);
    if (overlay && frame) return { overlay, frame };

    if (!overlay) {
        overlay = document.createElement('div');
        overlay.id = id;
        overlay.setAttribute('aria-hidden', 'true');
        overlay.style.cssText = 'position:fixed;inset:0;z-index:10000;display:none;align-items:center;justify-content:center;background:rgba(0,0,0,.65);padding:18px;box-sizing:border-box;';
        const panel = document.createElement('div');
        panel.style.cssText = 'width:min(1200px,96vw);height:min(850px,92vh);background:#fff;border-radius:12px;overflow:hidden;display:flex;flex-direction:column;box-shadow:0 20px 60px rgba(0,0,0,.35);';
        frame = document.createElement('iframe');
        frame.id = frameId;
        frame.title = title;
        frame.style.cssText = 'width:100%;height:100%;border:0;flex:1;';
        if (showHeader) {
            const header = document.createElement('div');
            header.style.cssText = 'height:44px;flex:0 0 44px;display:flex;align-items:center;justify-content:space-between;padding:0 14px;background:#f3f5f8;color:#1e293b;font-weight:600;';
            header.innerHTML = `<span>${title}</span><button type="button" aria-label="Close" style="border:0;background:transparent;font-size:28px;line-height:1;cursor:pointer;color:#64748b;">×</button>`;
            header.querySelector('button').addEventListener('click', () => {
                overlay.style.display = 'none';
                overlay.setAttribute('aria-hidden', 'true');
                frame.src = 'about:blank';
            });
            panel.append(header);
        }
        panel.append(frame);
        overlay.appendChild(panel);
        overlay.addEventListener('click', e => {
            if (e.target === overlay) {
                overlay.style.display = 'none';
                overlay.setAttribute('aria-hidden', 'true');
                frame.src = 'about:blank';
            }
        });
        document.body.appendChild(overlay);
    } else if (!frame) {
        frame = document.createElement('iframe');
        frame.id = frameId;
        frame.title = title;
        frame.style.cssText = 'width:100%;height:100%;border:0;';
        overlay.appendChild(frame);
    }
    return { overlay, frame };
}

function searchCustomer() {
    const { overlay, frame } = ensurePOSLookupOverlay('customerLookupModal', 'customerLookupFrame', 'Customer Lookup', false);
    overlay.style.display = 'flex';
    overlay.classList.add('show');
    overlay.setAttribute('aria-hidden', 'false');
    frame.src = 'customer-list.html';
}
function closeCustomerLookup() {
    const modal = document.getElementById('customerLookupModal');
    const frame = document.getElementById('customerLookupFrame');
    if (!modal) return;
    modal.style.display = 'none';
    modal.classList.remove('show');
    modal.setAttribute('aria-hidden', 'true');
    if (frame) frame.src = 'about:blank';
}
async function loadSalesRepForCustomer(repCode) {
    const code = String(repCode || '').trim();
    const repInput = document.getElementById('salesRep');
    const repDesc = document.getElementById('salesRepDesc');
    if (repInput) repInput.value = code;
    if (repDesc) repDesc.value = '';
    if (!code) return;
    try {
        const params = new URLSearchParams({ search: code, page: '1', pageSize: '50' });
        const response = await fetch(`${API_BASE_URL}/api/pos/sales-reps?${params}`, { headers: getAuthHeaders() });
        const text = await response.text();
        const result = text ? JSON.parse(text) : {};
        if (!response.ok) throw new Error(result.message || result.title || `HTTP ${response.status}`);
        const reps = Array.isArray(result) ? result : (result.data ?? result.Data ?? result.items ?? result.Items ?? []);
        const matched = reps.find(r => String(r.code ?? r.Code ?? '').trim().toUpperCase() === code.toUpperCase());
        if (matched && repDesc) repDesc.value = matched.description ?? matched.Description ?? '';
    } catch (error) {
        console.warn('Unable to load linked sales representative description:', error);
    }
}


async function recallWholeInvoice(documentNumber, storeCode = STORE_CODE) {
    // Prevent repeated reversal requests.
    if (invoiceRecallInProgress) return;

    // Require POSCreditNote permission before reversing an invoice.
    if (!hasPosPermission('POSCreditNote')) {

        const approved = await showManagerAuthorisation(
            'POSCreditNote',
            'Reverse transaction / Create Credit Note'
        );

        if (!approved) {
            return;
        }
    }

    if (invoiceRecallInProgress) return;
    if (cart.length) {
        PosDialog.warning('Sale In Progress', 'Clear or finish the current sale before recalling an invoice.');
        return;
    }
    if (quotationMode) {
        PosDialog.warning('Quotation In Progress', 'Finish or clear the quotation before recalling an invoice.');
        return;
    }

    const docNo = String(documentNumber || '').trim();
    if (!docNo) {
        PosDialog.warning('Invoice Required', 'Select a Tax Invoice to reverse.');
        return;
    }

    invoiceRecallInProgress = true;
    try {
        const query = new URLSearchParams({ storeCode: String(storeCode || STORE_CODE).trim() });
        const response = await fetch(
            `${API_BASE_URL}/api/pos/RecallTransaction/${encodeURIComponent(docNo)}?${query}`,
            { headers: getAuthHeaders() }
        );
        const result = await parseApiResponse(response);
        const invoice = result.invoice || result.Invoice;
        const sourceLines = result.lines || result.Lines || [];
        if (!invoice || !Array.isArray(sourceLines) || !sourceLines.length) {
            throw new Error('The selected invoice does not contain any refundable lines.');
        }

        const customerCode = String(invoice.customerCode ?? invoice.CustomerCode ?? '').trim();
        if (!customerCode) throw new Error('The original invoice does not have a customer assigned.');

        // Load the original customer first so the POS uses the correct customer
        // tax/pricing context. Original invoice prices are applied afterwards.
        const customerQuery = new URLSearchParams({ storeCode: STORE_CODE, customerCode });
        const customerResponse = await fetch(
            `${API_BASE_URL}/api/pos/customers/details?${customerQuery}`,
            { headers: getAuthHeaders() }
        );
        const customerResult = await parseApiResponse(customerResponse);
        let customer = customerResult.data || customerResult.Data || customerResult.customer || customerResult.Customer || customerResult;
        if (!customer || typeof customer !== 'object') throw new Error(`Customer ${customerCode} could not be loaded.`);

        customer.code = customer.code ?? customer.Code ?? customer.customerCode ?? customer.CustomerCode ?? customerCode;
        customer.description = customer.description ?? customer.Description ?? customer.customerName ?? customer.CustomerName ?? '';
        customer.balance = customer.balance ?? customer.Balance ?? customer.currentBalance ?? customer.CurrentBalance ?? 0;
        customer.creditLimit = customer.creditLimit ?? customer.CreditLimit ?? customer.credit_limit ?? 0;
        customer.priceRegime = customer.priceRegime ?? customer.PriceRegime ?? customer.price_regime ?? '001';
        customer.taxCode = customer.taxCode ?? customer.TaxCode ?? customer.tax_code ?? '';
        customer.taxValue = customer.taxValue ?? customer.TaxValue ?? customer.tax_value ?? customer.taxRate ?? customer.TaxRate;

        document.getElementById('customerCode').value = customer.code;
        document.getElementById('customerName').value = customer.description;
        document.getElementById('customerBalance').value = fmt(Number(customer.balance || 0));
        document.getElementById('creditNote').value = fmt(Number(customer.creditLimit || 0));
        window.currentPOSCustomer = customer;
        await applyCustomerSettings(customer);

        // The invoice's assigned representative takes precedence over the
        // customer's current default representative.
        const salesCode = String(invoice.salesCode ?? invoice.SalesCode ?? '').trim();
        await loadSalesRepForCustomer(salesCode);

        cart = sourceLines.map(line => {
            const quantity = Math.abs(Number(line.quantity ?? line.Quantity ?? 0));
            const inclusivePrice = Math.abs(Number(line.inclusivePrice ?? line.InclusivePrice ?? line.inclPrice ?? line.InclPrice ?? 0));
            return {
                0: String(line.description ?? line.Description ?? ''),
                1: String(line.itemCode ?? line.ItemCode ?? ''),
                2: inclusivePrice,
                3: 'MAIN',
                qty: -quantity,
                taxPer: Number(line.taxPercent ?? line.TaxPercent ?? line.tax_per ?? 0),
                taxAmnt: 0,
                type: String(line.lineType ?? line.LineType ?? 'I').toUpperCase(),
                taxType: String(line.taxCode ?? line.TaxCode ?? ''),
                disAmnt: -Math.abs(Number(line.lineDiscount ?? line.LineDiscount ?? 0)),
                discountPercent: Number(line.discountPercent ?? line.DiscountPercent ?? 0),
                costPrice: Math.abs(Number(line.costPrice ?? line.CostPrice ?? 0)),
                unit: String(line.unit ?? line.Unit ?? 'EA')
            };
        }).filter(line => line[1] && line.qty < 0);

        if (!cart.length) throw new Error('The selected invoice has no valid item lines to reverse.');

        recalledInvoiceNumber = String(invoice.documentNumber ?? invoice.DocumentNumber ?? docNo);
        recalledDocumentDiscount = Math.abs(Number(invoice.documentDiscount ?? invoice.DocumentDiscount ?? 0));
        recalledDocumentDiscountPercent = Math.abs(Number(invoice.documentDiscountPercent ?? invoice.DocumentDiscountPercent ?? 0));
        currentHeldSaleID = null;
        currentHeldSaleName = '';
        pendingProduct = null;
        selectedCartCode = cart[0][1];
        setReturnMode(false);
        setQuotationMode(false);
        document.getElementById('code').value = '';
        document.getElementById('desc').value = '';
        document.getElementById('qty').value = '1';
        document.getElementById('inclPrice').value = 'R0.00';
        document.getElementById('lineTotal').value = 'R0.00';
        render();
        focusItemCode();
        PosDialog.success('Invoice Recalled', `Invoice ${recalledInvoiceNumber} loaded as a full refund. Review the lines and click Tender / Payment to create the Credit Note.`);
    } catch (error) {
        console.error('Invoice recall failed:', error);
        PosDialog.error('Unable to Reverse Invoice', error.message || 'The selected invoice could not be recalled.');
    } finally {
        invoiceRecallInProgress = false;
    }
}
function searchSalesRep() {
    const { overlay, frame } = ensurePOSLookupOverlay('salesRepLookupModal', 'salesRepLookupFrame', 'Sales Representative Lookup', false);
    overlay.style.display = 'flex';
    overlay.classList.add('show');
    overlay.setAttribute('aria-hidden', 'false');
    frame.src = 'salesrep-list.html';
}
function closeSalesRepLookup() {
    const modal = document.getElementById('salesRepLookupModal');
    const frame = document.getElementById('salesRepLookupFrame');
    if (!modal) return;
    modal.style.display = 'none';
    modal.classList.remove('show');
    modal.setAttribute('aria-hidden', 'true');
    if (frame) frame.src = 'about:blank';
}
function customerDetails() { PosDialog.info('Customer Details', 'Customer details will be connected to the customer detail screen.'); }
function setQty(n) { document.getElementById('qty').value = n; let code = document.getElementById('code').value; let p = products.find(x => x[1] === code); document.getElementById('lineTotal').value = p ? fmt(p[2] * n) : 'R0.00'; document.querySelectorAll('.quickQty button:not(.scanKey)').forEach(b => b.classList.toggle('selected', b.textContent.trim() == String(n))) }
function toggleQuickScan(b) {
    const checkbox = document.getElementById('quickScan');
    checkbox.checked = !checkbox.checked;
    b.classList.toggle('selected', checkbox.checked);
    checkbox.dispatchEvent(new Event('change', { bubbles: true }));
}
const qtyInput = document.getElementById('qty');
if (qtyInput) qtyInput.addEventListener('keydown', e => {
    if (e.key === 'Enter' && pendingProduct) { e.preventDefault(); commitPendingQty(); return; }
    if (['e', 'E', '+', '-', '.'].includes(e.key)) { e.preventDefault(); }
});

// Pressing Enter while focused on the item description commits the pending item.
const descInput = document.getElementById('desc');
if (descInput) descInput.addEventListener('keydown', e => {
    if (e.key === 'Enter' && pendingProduct) {
        e.preventDefault();
        e.stopPropagation();
        commitPendingQty();
    }
});

// Enter anywhere in the item-entry row commits the pending item.
// This supports keyboard-only use and barcode scanners without requiring
// the cashier to move focus specifically to Qty.
['discountPct', 'discountAmt', 'inclPrice', 'lineTotal'].forEach(id => {
    const input = document.getElementById(id);
    if (!input) return;
    input.addEventListener('keydown', e => {
        if (e.key === 'Enter' && pendingProduct) {
            e.preventDefault();
            e.stopPropagation();
            commitPendingQty();
        }
    });
}); if (qtyInput) qtyInput.addEventListener('input', () => { qtyInput.value = qtyInput.value.replace(/[^0-9]/g, ''); if (pendingProduct) { let n = parseInt(qtyInput.value, 10) || 0; let price = Number(document.getElementById('inclPrice').value.replace(/[^0-9.]/g, '') || 0); document.getElementById('lineTotal').value = n ? fmt(price * n) : 'R0.00'; } });
const priceInput = document.getElementById('inclPrice'); if (priceInput) priceInput.addEventListener('keydown', e => { if (['e', 'E', '+', '-'].includes(e.key)) { e.preventDefault(); } }); if (priceInput) priceInput.addEventListener('input', () => { let v = priceInput.value.replace(/[^0-9.]/g, ''); let parts = v.split('.'); if (parts.length > 2) v = parts[0] + '.' + parts.slice(1).join(''); priceInput.value = v; if (pendingProduct) { const price = Number(v || 0); pendingProduct[2] = price; const quantity = parseInt(document.getElementById('qty').value, 10) || 0; document.getElementById('lineTotal').value = quantity ? fmt(price * quantity) : 'R0.00'; } });
function setCat(c, b) { cat = c; itemPage = 1; loadPLUItems(c, 1); }
const backToCategoriesButton = document.getElementById('backToCategories');
if (backToCategoriesButton) backToCategoriesButton.addEventListener('click', showPLUCategories);

function deleteSelectedLine() {

    if (!cart.length) {
        PosDialog.info('Empty Sale', 'There are no items in the current sale.');
        return;
    }

    if (!selectedCartCode) {
        PosDialog.info('Select Item', 'Please select an item in the sale before deleting it.');
        return;
    }

    const selectedCode = selectedCartCode;

    const item = cart.find(p => String(p[1]) === String(selectedCode));

    if (!item) {
        selectedCartCode = null;
        render();

        PosDialog.info('Select Item', 'The selected item is no longer in the sale.');
        return;
    }

    PosDialog.confirm({
        title: 'Void Selected Item?',
        message: `Are you sure you want to remove "${item[0]}" (${item[1]}) from the current sale?`,
        type: 'warning',
        confirmText: 'Void Line',
        confirmStyle: 'danger',
        cancelText: 'Cancel',

        onConfirm: async () => {

            // Check the cashier's normal permission first.
            if (!hasPosPermission('POSVoidLine')) {

                // Request manager authorisation for this deletion only.
                const approved = await showManagerAuthorisation(
                    'POSVoidLine',
                    'Void selected sale line'
                );

                if (!approved) {
                    return;
                }
            }

            // Make sure the selected line still exists.
            const currentItem = cart.find(
                p => String(p[1]) === String(selectedCode)
            );

            if (!currentItem) {
                PosDialog.warning(
                    'Line Not Found',
                    'The selected item is no longer available in the sale.'
                );
                return;
            }

            // Remove the selected line.
            cart = cart.filter(
                p => String(p[1]) !== String(selectedCode)
            );

            selectedCartCode = null;

            render();

            PosDialog.success(
                'Line Voided',
                'The selected item has been removed from the sale.'
            );
        }
    });
}


function clearItemEntryFields() {
    const fields = {
        code: '',
        desc: '',
        qty: '1',
        discountPct: '0.00',
        discountAmt: 'R0.00',
        inclPrice: 'R0.00',
        lineTotal: 'R0.00'
    };
    Object.entries(fields).forEach(([id, value]) => {
        const input = document.getElementById(id);
        if (input) input.value = value;
    });
    pendingProduct = null;
    resetPendingItemLineDiscount();
}


// Load a saved quotation into the existing POS cart. This is deliberately
// added alongside the current POS workflows; return, credit-note, hold,
// tender, printing and other existing functions remain unchanged.
async function loadQuotationIntoPOS(documentNumber, storeCode = STORE_CODE) {
    const docNo = String(documentNumber || '').trim();
    const selectedStore = String(storeCode || STORE_CODE).trim();
    if (!docNo) throw new Error('Quotation number is missing.');

    const query = new URLSearchParams({ store: selectedStore });
    const response = await fetch(
        `${API_BASE_URL}/api/pos/TransactionList/quotation/${encodeURIComponent(docNo)}?${query}`,
        { headers: getAuthHeaders() }
    );
    const result = await parseApiResponse(response);
    const header = result.header || result.Header || {};
    const sourceLines = result.lines || result.Lines || [];

    if (Number(header.docType ?? header.DocType ?? 3) !== 3 ||
        Number(header.invoiceUsed ?? header.InvoiceUsed ?? 0) !== 0) {
        throw new Error('This quotation has already been used or is no longer available.');
    }
    if (!sourceLines.length) throw new Error('The selected quotation does not contain any item lines.');

    const customerCode = String(header.customerCode ?? header.CustomerCode ?? '').trim();
    if (!customerCode) throw new Error('The quotation does not have a customer assigned.');

    // Load customer settings first. The saved quotation prices are applied
    // after this step so customer repricing cannot overwrite the quoted prices.
    const customerQuery = new URLSearchParams({
        storeCode: selectedStore,
        customerCode
    });
    const customerResponse = await fetch(
        `${API_BASE_URL}/api/pos/customers/details?${customerQuery}`,
        { headers: getAuthHeaders() }
    );
    const customerResult = await parseApiResponse(customerResponse);
    const customer = customerResult.data || customerResult.Data ||
        customerResult.customer || customerResult.Customer || customerResult;

    if (!customer || typeof customer !== 'object') {
        throw new Error(`Customer ${customerCode} could not be loaded.`);
    }

    customer.code = customer.code ?? customer.Code ?? customer.customerCode ?? customer.CustomerCode ?? customerCode;
    customer.description = customer.description ?? customer.Description ?? customer.customerName ?? customer.CustomerName ?? customerCode;
    customer.balance = customer.balance ?? customer.Balance ?? customer.currentBalance ?? customer.CurrentBalance ?? 0;
    customer.creditLimit = customer.creditLimit ?? customer.CreditLimit ?? customer.credit_limit ?? 0;
    customer.priceRegime = customer.priceRegime ?? customer.PriceRegime ?? customer.price_regime ?? '001';
    customer.taxCode = customer.taxCode ?? customer.TaxCode ?? customer.tax_code ?? '';
    customer.taxValue = customer.taxValue ?? customer.TaxValue ?? customer.tax_value ?? customer.taxRate ?? customer.TaxRate;

    document.getElementById('customerCode').value = customer.code;
    document.getElementById('customerName').value = customer.description;
    document.getElementById('customerBalance').value = fmt(Number(customer.balance || 0));
    document.getElementById('creditNote').value = fmt(Number(customer.creditLimit || 0));
    window.currentPOSCustomer = customer;
    await applyCustomerSettings(customer);

    // Restore the representative saved on the quotation, rather than the
    // customer's current default representative.
    const salesCode = String(header.salesCode ?? header.SalesCode ?? '').trim();
    await loadSalesRepForCustomer(salesCode);

    const loadedLines = sourceLines.map(line => {
        const itemCode = String(line.itemCode ?? line.ItemCode ?? '').trim();
        const description = String(line.description ?? line.Description ?? '');
        const inclusivePrice = Number(
            line.inclusivePrice ?? line.InclusivePrice ?? line.inclPrice ?? line.InclPrice ?? 0
        );
        return {
            0: description,
            1: itemCode,
            2: inclusivePrice,
            3: String(line.category ?? line.Category ?? 'MAIN'),
            qty: Number(line.quantity ?? line.Quantity ?? 0),
            taxPer: Number(line.taxPercent ?? line.TaxPercent ?? line.tax_per ?? 0),
            taxAmnt: Number(line.taxAmount ?? line.TaxAmount ?? line.tax_amount ?? 0),
            taxType: String(line.taxCode ?? line.TaxCode ?? line.tax_type ?? ''),
            type: String(line.lineType ?? line.LineType ?? 'I').toUpperCase(),
            disAmnt: Number(line.lineDiscount ?? line.LineDiscount ?? line.discount ?? 0),
            discountPercent: Number(line.discountPercent ?? line.DiscountPercent ?? line.discount_perc ?? 0),
            costPrice: Number(line.costPrice ?? line.CostPrice ?? line.cost_price ?? 0),
            unit: String(line.unit ?? line.Unit ?? 'EA')
        };
    }).filter(line => line[1] && Number.isFinite(line.qty) && line.qty !== 0);

    if (!loadedLines.length) throw new Error('The selected quotation has no valid item lines.');

    // Replace the current cart only after the quotation and customer have loaded.
    cart = loadedLines;
    currentQuotationNumber = String(header.docNumber ?? header.DocNumber ?? docNo).trim();
    cart.forEach(line => {
        const exists = products.some(product =>
            String(product[1]).toUpperCase() === String(line[1]).toUpperCase()
        );
        if (!exists) products.push([line[0], line[1], line[2], line[3]]);
    });

    pendingProduct = null;
    selectedCartCode = cart[0][1];
    currentHeldSaleID = null;
    currentHeldSaleName = '';
    recalledInvoiceNumber = '';
    recalledDocumentDiscount = Number(header.documentDiscount ?? header.DocumentDiscount ?? 0);
    recalledDocumentDiscountPercent = Number(header.documentDiscountPercent ?? header.DocumentDiscountPercent ?? 0);
    setReturnMode(false);
    setQuotationMode(false);
    clearItemEntryFields();
    render();
    focusItemCode();

    PosDialog.success(
        'Quotation Loaded',
        `Quotation: ${header.docNumber ?? header.DocNumber ?? docNo}\nCustomer: ${customerCode}\n${cart.length} line(s) loaded into the sale grid.`
    );
}

function handleQuotationLoadRequest(data) {
    const performLoad = async () => {
        try {
            await loadQuotationIntoPOS(data.documentNumber, data.storeCode || STORE_CODE);
        } catch (error) {
            console.error('Quotation loading failed:', error);
            PosDialog.error('Unable to Load Quotation', error.message || 'The quotation could not be loaded.');
        }
    };

    if (cart.length) {
        PosDialog.confirm({
            title: 'Replace Current Sale?',
            message: 'Loading this quotation will replace the items currently in the sale grid. Continue?',
            type: 'warning',
            confirmText: 'Load Quotation',
            confirmStyle: 'primary',
            cancelText: 'Cancel',
            onConfirm: performLoad
        });
    } else {
        performLoad();
    }
}


function clearSale() {

    if (quotationSaveInProgress) {
        PosDialog.warning(
            'Quotation Saving',
            'Please wait until the quotation save has completed.'
        );
        return;
    }

    // Handle an empty sale without requiring void-sale permission.
    if (!cart.length) {

        const wasQuotationMode = quotationMode;

        pendingProduct = null;
        selectedCartCode = null;
        currentQuotationNumber = '';

        setReturnMode(false);
        setQuotationMode(false);

        clearItemEntryFields();
        render();
        focusItemCode();

        if (wasQuotationMode) {
            PosDialog.success(
                'Quotation Mode Cancelled',
                'Quotation mode has been turned off.'
            );
        } else {
            PosDialog.info(
                'Empty Sale',
                'There are no items in the current sale.'
            );
        }

        return;
    }

    PosDialog.confirm({
        title: 'Void Current Sale?',
        message: 'Are you sure you want to remove all items and exit any active quotation or return mode? This action cannot be undone.',
        type: 'warning',
        confirmText: 'Void Sale',
        confirmStyle: 'danger',
        cancelText: 'Keep Sale',

        onConfirm: async () => {

            // Check the cashier's permission.
            if (!hasPosPermission('POSVoidSale')) {

                // Request manager approval for this sale only.
                const approved = await showManagerAuthorisation(
                    'POSVoidSale',
                    'Void current sale'
                );

                if (!approved) {
                    return;
                }
            }

            // Clear the current sale after authorisation.
            cart = [];
            pendingProduct = null;
            selectedCartCode = null;
            currentQuotationNumber = '';

            setReturnMode(false);
            setQuotationMode(false);

            clearItemEntryFields();
            render();
            focusItemCode();

            PosDialog.success(
                'Sale Voided',
                'The current sale and any active quotation mode have been cleared.'
            );
        }
    });
}

async function suspend() {

    if (quotationMode) {
        PosDialog.warning(
            'Quotation In Progress',
            'You cannot hold a sale while creating a quotation. Save or clear the quotation first.'
        );
        return;
    }

    if (!cart.length) {
        PosDialog.info('Empty Sale', 'There are no items to hold.');
        return;
    }

    // Check POSAllowSaveSale permission
    if (!hasPosPermission('POSAllowSaveSale')) {

        const approved = await showManagerAuthorisation(
            'POSAllowSaveSale',
            'Hold Sale'
        );

        if (!approved) {
            return;
        }
    }

    // Continue with the existing Hold Sale process
    openHoldSaleDialog();
}

async function resume() {

    // Check POSExitPOS permission
    if (!hasPosPermission('POSExitPOS')) {

        const approved = await showManagerAuthorisation(
            'POSExitPOS',
            'Resume Held Sale'
        );

        if (!approved) {
            return;
        }
    }

    // Continue with the existing Resume functionality
    openHeldSalesDialog();
}

function getPOSUserName() {
    for (const storage of [sessionStorage, localStorage]) {
        for (const key of ['legend_systems_pos_auth', 'auth', 'user', 'loginData']) {
            try {
                const v = JSON.parse(storage.getItem(key) || '{}');
                const user = v.user || v.data?.user || v;
                const name = user.username || user.userName || user.UserName || user.name || user.Name || user.userId || user.UserID || user.id;
                if (name) return String(name);
            } catch { }
        }
    }
    const token = getStoredPosToken();
    try { const payload = JSON.parse(atob(token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))); return String(payload.username || payload.name || payload.sub || payload.userId || payload.UserID || ''); } catch { }
    return 'POS';
}

function getHeldSalePayload(saveName, id = currentHeldSaleID) {
    const customer = window.currentPOSCustomer || {};
    const customerCode = document.getElementById('customerCode')?.value || 'CASH';
    const customerName = document.getElementById('customerName')?.value || 'CASH CUSTOMER';
    const salesRepCode = document.getElementById('salesRep')?.value || '';
    const salesRepName = document.getElementById('salesRepDesc')?.value || '';
    const gross = cart.reduce((sum, item) => sum + Number(item[2] || 0) * Number(item.qty || 0), 0);
    const vat = cart.reduce((sum, item) => {
        const lineGross = Number(item[2] || 0) * Number(item.qty || 0);
        const rate = Number(item.taxPer ?? customerTaxRate ?? 0);
        return sum + (rate > 0 ? lineGross * rate / (100 + rate) : 0);
    }, 0);
    return {
        id: id || null,
        saveName,
        store: STORE_CODE,
        userID: getPOSUserName(),
        customerCode,
        customerName,
        salesRepCode,
        salesRepName,
        priceRegime: customerPriceRegime,
        taxCode: customerTaxCode,
        vatPercent: customerTaxRate,
        subTotal: gross - vat,
        discountAmount: cart.reduce((sum, item) => sum + Number(item.disAmnt || 0), 0),
        vatAmount: vat,
        totalAmount: gross,
        lines: cart.map(item => {
            const lineGross = Number(item[2] || 0) * Number(item.qty || 0);
            const rate = Number(item.taxPer ?? customerTaxRate ?? 0);
            const lineVat = rate > 0 ? lineGross * rate / (100 + rate) : 0;
            return {
                itemCode: String(item[1] || ''),
                description: String(item[0] || ''),
                quantity: Number(item.qty || 0),
                unitPrice: Number(item[2] || 0),
                discountPercent: Number(item.discountPercent || 0),
                discountAmount: Number(item.disAmnt || 0),
                taxCode: String(item.taxType || customerTaxCode || ''),
                vatPercent: rate,
                vatAmount: lineVat,
                lineSubTotal: lineGross - lineVat,
                lineTotal: lineGross,
                isExternalService: item.isExternalService === true,
                serviceProvider: item.serviceProvider || '',
                serviceCategory: item.serviceCategory || '',
                networkId: item.networkId || '',
                networkName: item.networkName || '',
                smartcallProductId: item.smartcallProductId || '',
                productType: item.productType || '',
                productTypeCode: item.productTypeCode || '',
                cellphoneNumber: item.cellphoneNumber || '',
                meterReference: item.meterReference || '',
                customerReference: item.customerReference || '',
                accountType: item.accountType || '',
                serviceAmount: Number(item.serviceAmount || 0),
                smartcallProduct: item.smartcallProduct || null
            };
        })
    };
}

function ensureHeldSaleModalStyles() {
    if (document.getElementById('heldSaleModalStyles')) return;
    const style = document.createElement('style');
    style.id = 'heldSaleModalStyles';
    style.textContent = `
      .heldSaleOverlay{position:fixed;inset:0;z-index:100000;background:rgba(0,0,0,.72);display:flex;align-items:center;justify-content:center;padding:18px;font-family:inherit}
      .heldSaleDialog{width:min(760px,96vw);height:min(560px,85vh);max-height:85vh;overflow:hidden;background:#242629;color:#f3f5f7;border:1px solid #454a50;border-radius:14px;box-shadow:0 25px 80px #0008;padding:20px;display:flex;flex-direction:column;box-sizing:border-box}.heldSaleDialog .heldSaleHeader{flex:0 0 auto}.heldSaleDialog #heldSaleList{flex:1 1 auto;min-height:0;overflow-y:auto;overscroll-behavior:contain;padding-right:4px}.heldSaleDialog #heldSaleList::-webkit-scrollbar{width:10px}.heldSaleDialog #heldSaleList::-webkit-scrollbar-thumb{background:#59616a;border-radius:8px}.heldSaleDialog #heldSaleList::-webkit-scrollbar-track{background:#202224;border-radius:8px}
      .heldSaleHeader{display:flex;align-items:center;justify-content:space-between;margin-bottom:16px}.heldSaleHeader h2{margin:0;font-size:18px}.heldSaleClose{border:0;background:transparent;color:#fff;font-size:24px;cursor:pointer}
      .heldSaleInput{width:100%;height:40px;background:#17191b;color:#fff;border:1px solid #555;border-radius:7px;padding:0 10px;font-size:14px;margin:8px 0 14px}
      .heldSaleActions{display:flex;justify-content:flex-end;gap:8px;margin-top:16px}.heldSaleBtn{border:1px solid #4c5662;background:#30363d;color:#fff;padding:10px 16px;border-radius:7px;cursor:pointer;font-weight:600}.heldSaleBtn.primary{background:#087ac8;border-color:#087ac8}.heldSaleBtn.danger{background:#a83232;border-color:#a83232}
      .heldSaleList{display:flex;flex-direction:column;gap:7px;max-height:55vh;overflow:auto}.heldSaleItem{display:grid;grid-template-columns:1fr auto;gap:10px;align-items:center;background:#303438;border:1px solid #454a50;border-radius:8px;padding:10px}.heldSaleItem strong{display:block;font-size:13px}.heldSaleItem small{display:block;color:#b8c0c8;margin-top:4px}.heldSaleAmount{font-weight:700;color:#5cc3ff;white-space:nowrap}.heldSaleItemActions{display:flex;gap:5px;margin-top:8px}.heldSaleEmpty{padding:28px;text-align:center;color:#c0c5cb}
    `;
    document.head.appendChild(style);
}

function createHeldSaleModal(title, bodyHTML) {
    ensureHeldSaleModalStyles();
    document.getElementById('heldSaleOverlay')?.remove();
    const overlay = document.createElement('div');
    overlay.id = 'heldSaleOverlay';
    overlay.className = 'heldSaleOverlay';
    overlay.innerHTML = `<div class="heldSaleDialog"><div class="heldSaleHeader"><h2>${title}</h2><button class="heldSaleClose" type="button">×</button></div>${bodyHTML}</div>`;
    document.body.appendChild(overlay);
    overlay.querySelector('.heldSaleClose').onclick = () => overlay.remove();
    overlay.addEventListener('click', e => { if (e.target === overlay) overlay.remove(); });
    return overlay;
}

function openHoldSaleDialog() {
    const overlay = createHeldSaleModal('Hold Sale', `<label for="heldSaleName">Save name / reference</label><input id="heldSaleName" class="heldSaleInput" placeholder="e.g. Customer name, order number or description" maxlength="150" value="${escapeHeldSaleText(currentHeldSaleName)}"><div class="heldSaleActions"><button class="heldSaleBtn" id="heldSaleCancel">Cancel</button><button class="heldSaleBtn primary" id="heldSaleSave">Save Held Sale</button></div>`);
    const input = overlay.querySelector('#heldSaleName');
    overlay.querySelector('#heldSaleCancel').onclick = () => overlay.remove();
    overlay.querySelector('#heldSaleSave').onclick = async () => {
        const saveName = input.value.trim();
        if (!saveName) { input.focus(); input.style.borderColor = '#dc3545'; return; }
        const button = overlay.querySelector('#heldSaleSave'); button.disabled = true; button.textContent = 'Saving...';
        try {
            const previousHeldSaleID = currentHeldSaleID;
            const payload = getHeldSalePayload(saveName, null); // Always create a new held-sale record.
            payload.id = null;
            const response = await fetch(`${API_BASE_URL}/api/pos/savesale/save`, { method: 'POST', headers: getAuthHeaders(), body: JSON.stringify(payload) });
            const result = await parseApiResponse(response);
            const newHeldSaleID = Number(result.ID ?? result.id) || null;

            // When re-holding a resumed sale, replace the previous saved record.
            if (previousHeldSaleID && previousHeldSaleID !== newHeldSaleID) {
                try {
                    const deleteResponse = await fetch(`${API_BASE_URL}/api/pos/savesale/${previousHeldSaleID}?store=${encodeURIComponent(STORE_CODE)}`, { method: 'DELETE', headers: getAuthHeaders() });
                    await parseApiResponse(deleteResponse);
                } catch (deleteError) {
                    console.warn('New held sale saved, but previous held sale could not be deleted:', deleteError);
                }
            }

            currentHeldSaleID = null;
            currentHeldSaleName = "";
            cart = []; pendingProduct = null; selectedCartCode = null; render(); overlay.remove();
            PosDialog.success('Sale Held', result.message || 'Sale saved successfully.');
        } catch (error) { button.disabled = false; button.textContent = 'Save Held Sale'; PosDialog.error('Unable to Hold Sale', error.message || 'The sale could not be saved.'); }
    };
    input.focus();
}

async function openHeldSalesDialog() {
    const overlay = createHeldSaleModal('Resume Held Sale', `<div id="heldSaleList" class="heldSaleList"><div class="heldSaleEmpty">Loading held sales...</div></div>`);
    const host = overlay.querySelector('#heldSaleList');
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/savesale/list?store=${encodeURIComponent(STORE_CODE)}`, { headers: getAuthHeaders() });
        const result = await parseApiResponse(response);
        const sales = result.data || result.Data || [];
        if (!sales.length) { host.innerHTML = '<div class="heldSaleEmpty">There are no held sales for this store.</div>'; return; }
        host.innerHTML = sales.map(s => `<div class="heldSaleItem"><div><strong>${escapeHeldSaleText(s.saveName || s.SaveName || s.saveReference || s.SaveReference)}</strong><small>${escapeHeldSaleText(s.customerName || s.CustomerName || 'CASH CUSTOMER')} · ${escapeHeldSaleText(s.salesRepName || s.SalesRepName || '')}<br>${new Date(s.createdAt || s.CreatedAt).toLocaleString()}</small><div class="heldSaleItemActions"><button class="heldSaleBtn primary" data-load="${Number(s.id ?? s.ID)}">Resume</button><button class="heldSaleBtn danger" data-delete="${Number(s.id ?? s.ID)}">Delete</button></div></div><div class="heldSaleAmount">${fmt(Number(s.totalAmount ?? s.TotalAmount ?? 0))}</div></div>`).join('');
        host.querySelectorAll('[data-load]').forEach(button => button.onclick = () => loadHeldSale(Number(button.dataset.load), overlay));
        host.querySelectorAll('[data-delete]').forEach(button => button.onclick = () => deleteHeldSale(Number(button.dataset.delete), overlay));
    } catch (error) { host.innerHTML = `<div class="heldSaleEmpty">Unable to load held sales: ${escapeHeldSaleText(error.message)}</div>`; }
}

function escapeHeldSaleText(value) { return String(value ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }

async function loadHeldSale(id, overlay) {
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/savesale/${id}?store=${encodeURIComponent(STORE_CODE)}`, { headers: getAuthHeaders() });
        const result = await parseApiResponse(response);
        const sale = result.data || result.Data || result;
        const lines = sale.lines || sale.Lines || [];
        cart = lines.map(line => {
            const code = String(line.itemCode ?? line.ItemCode ?? '');
            const description = String(line.description ?? line.Description ?? '');
            const price = Number(line.unitPrice ?? line.UnitPrice ?? 0);
            return [description, code, price, ''];
        }).map((row, index) => {
            const line = lines[index];
            row.qty = Number(line.quantity ?? line.Quantity ?? 1);
            row.taxPer = Number(line.vatPercent ?? line.VATPercent ?? 0);
            row.taxType = String(line.taxCode ?? line.TaxCode ?? '');
            row.disAmnt = Number(line.discountAmount ?? line.DiscountAmount ?? 0);
            row.discountPercent = Number(line.discountPercent ?? line.DiscountPercent ?? 0);
            row.type = 'I';
            row.isExternalService = line.isExternalService === true || line.IsExternalService === true;
            row.serviceProvider = String(line.serviceProvider ?? line.ServiceProvider ?? '');
            row.serviceCategory = String(line.serviceCategory ?? line.ServiceCategory ?? '');
            row.networkId = String(line.networkId ?? line.NetworkId ?? '');
            row.networkName = String(line.networkName ?? line.NetworkName ?? '');
            row.smartcallProductId = String(line.smartcallProductId ?? line.SmartcallProductId ?? '');
            row.productType = String(line.productType ?? line.ProductType ?? '');
            row.productTypeCode = String(line.productTypeCode ?? line.ProductTypeCode ?? '');
            row.cellphoneNumber = String(line.cellphoneNumber ?? line.CellphoneNumber ?? '');
            row.meterReference = String(line.meterReference ?? line.MeterReference ?? '');
            row.customerReference = String(line.customerReference ?? line.CustomerReference ?? '');
            row.accountType = String(line.accountType ?? line.AccountType ?? '');
            row.serviceAmount = Number(line.serviceAmount ?? line.ServiceAmount ?? 0);
            row.smartcallProduct = line.smartcallProduct ?? line.SmartcallProduct ?? null;
            return row;
        });
        currentHeldSaleID = Number(sale.id ?? sale.ID);
        currentHeldSaleName = String(sale.saveName ?? sale.SaveName ?? sale.saveReference ?? sale.SaveReference ?? "");
        document.getElementById('customerCode').value = sale.customerCode ?? sale.CustomerCode ?? 'CASH';
        document.getElementById('customerName').value = sale.customerName ?? sale.CustomerName ?? 'CASH CUSTOMER';
        document.getElementById('salesRep').value = sale.salesRepCode ?? sale.SalesRepCode ?? '';
        document.getElementById('salesRepDesc').value = sale.salesRepName ?? sale.SalesRepName ?? '';
        customerPriceRegime = String(sale.priceRegime ?? sale.PriceRegime ?? '001');
        customerTaxCode = String(sale.taxCode ?? sale.TaxCode ?? '');
        customerTaxRate = Number(sale.vatPercent ?? sale.VATPercent ?? 0);
        window.currentPOSCustomer = { code: document.getElementById('customerCode').value, description: document.getElementById('customerName').value, priceRegime: customerPriceRegime, taxCode: customerTaxCode, taxValue: customerTaxRate };
        pendingProduct = null; selectedCartCode = null; render(); overlay.remove();
        PosDialog.success('Sale Resumed', 'Held sale loaded successfully.');
    } catch (error) { PosDialog.error('Unable to Resume Sale', error.message || 'Could not load the held sale.'); }
}

async function deleteHeldSale(id, overlay) {
    if (!confirm('Delete this held sale? This cannot be undone.')) return;
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/savesale/${id}?store=${encodeURIComponent(STORE_CODE)}`, { method: 'DELETE', headers: getAuthHeaders() });
        await parseApiResponse(response);
        openHeldSalesDialog(); overlay.remove();
    } catch (error) { PosDialog.error('Unable to Delete Held Sale', error.message || 'Could not delete the held sale.'); }
}

function saveQuote() {
    if (quotationSaveInProgress) return;

    // First click enters quotation mode. The second click saves the quotation.
    if (!quotationMode) {
        if (!cart.length) {
            setQuotationMode(true);
            PosDialog.info('Quotation Mode', 'Quotation mode is active. Add your items, then click Save Quote again to save the quotation.');
            focusItemCode();
            return;
        }
        setQuotationMode(true);
        PosDialog.info('Quotation Mode', 'Quotation mode is now active. Stock validation is disabled. Click Save Quote again when you are finished.');
        focusItemCode();
        return;
    }

    if (!cart.length) {
        PosDialog.warning('Empty Quotation', 'Add at least one item before saving the quotation.');
        return;
    }

    void saveQuotationDocument();
}

async function saveQuotationDocument() {
    if (quotationSaveInProgress) return;
    quotationSaveInProgress = true;
    updateQuotationModeUI();

    try {
        const customerCode = String(document.getElementById('customerCode')?.value || 'CASH').trim();
        const salesCode = String(document.getElementById('salesRep')?.value || '').trim();

        const lines = cart.map(item => {
            const quantity = Math.abs(Number(item.qty || 0));
            const inclPrice = Math.abs(Number(item[2] || 0));
            const taxPercent = Number(item.taxPer ?? customerTaxRate ?? 0);
            const exclPrice = taxPercent > 0 ? inclPrice / (1 + taxPercent / 100) : inclPrice;

            return {
                itemCode: String(item[1] || ''),
                lineType: item.type || 'I',
                description: String(item[0] || ''),
                quantity,
                exclPrice: Number(Math.abs(exclPrice).toFixed(6)),
                discountPercent: Number(item.discountPercent || 0),
                taxPercent,
                taxCode: String(item.taxType || customerTaxCode || ''),
                costPrice: Math.abs(Number(item.costPrice || item.cost || 0)),
                storeCode: STORE_CODE,
                unit: String(item.unit || 'EA'),
                isExternalService: item.isExternalService === true,
                serviceProvider: item.serviceProvider || '',
                serviceCategory: item.serviceCategory || '',
                networkId: item.networkId || '',
                networkName: item.networkName || '',
                smartcallProductId: item.smartcallProductId || '',
                productType: item.productType || '',
                productTypeCode: item.productTypeCode || '',
                cellphoneNumber: item.cellphoneNumber || '',
                meterReference: item.meterReference || '',
                customerReference: item.customerReference || '',
                accountType: item.accountType || '',
                serviceAmount: Number(item.serviceAmount || 0),
                smartcallProduct: item.smartcallProduct || null
            };
        });

        const payload = {
            docType: 3,
            paymentType: 'Quotation',
            splitPayments: [],
            changeAmount: 0,
            finaliseDocument: true,
            existingDocumentNumber: '',
            storeCode: STORE_CODE,
            customerCode,
            userId: getPOSUserName(),
            tillNumber: TILL_NUMBER,
            salesCode,
            saleDate: new Date().toISOString(),
            reference: '',
            period: '01',
            documentDiscount: 0,
            documentDiscountPercent: 0,
            totalWeight: 0,
            lines
        };

        const response = await fetch(`${API_BASE_URL}/api/pos/sales-documents/save`, {
            method: 'POST',
            headers: getAuthHeaders(),
            body: JSON.stringify(payload)
        });
        const result = await parseApiResponse(response);
        if (!result?.success) throw new Error(result?.message || 'The API did not confirm the quotation was saved.');

        const documentNumber = result.documentNumber || result.DocumentNumber || '';
        cart = [];
        pendingProduct = null;
        selectedCartCode = null;
        clearItemEntryFields();
        setQuotationMode(false);
        render();
        PosDialog.success('Quotation Saved', `Quotation Number: ${documentNumber || 'Saved successfully'}`);
        focusItemCode();
    } catch (error) {
        console.error('Quotation save failed:', error);
        PosDialog.error('Quotation Not Saved', error.message || 'The quotation could not be saved. Your items remain on screen.');
    } finally {
        quotationSaveInProgress = false;
        updateQuotationModeUI();
    }
}
function saveProforma() { if (!cart.length) { PosDialog.warning('Empty Sale', 'Add items to the sale before creating a proforma.'); return; } PosDialog.info('Proforma Invoice', 'Proforma invoice creation will be connected to the BackOffice API.'); }
function tender() { if (quotationMode) { PosDialog.warning('Quotation In Progress', 'Tender / Payment is disabled while you are creating a quotation. Save or cancel the quotation first.'); return; } if (!cart.length) { PosDialog.warning('Empty Sale', 'Add items before proceeding to payment.'); return; } openTender(); }
function setTheme(dark) {
    const isDark = Boolean(dark);
    window.PosTheme.setDark(isDark);
}

function normalizeRegime(value) {
    const n = parseInt(String(value || '').trim(), 10);
    return Number.isFinite(n) && n >= 1 && n <= 10 ? String(n).padStart(3, '0') : '001';
}
function selectPriceRegimeButton(regime) {
    const n = Number(normalizeRegime(regime));
    const buttons = document.querySelectorAll('.quickQty button:not(.scanKey)');
    buttons.forEach(b => b.classList.toggle('selected', Number(b.textContent.trim()) === n));
}
async function loadVatTypes() {
    const response = await fetch(`${API_BASE_URL}/api/pos/vat`, { headers: getAuthHeaders() });
    const result = await parseApiResponse(response);
    vatTypes = (Array.isArray(result) ? result : (result.data || result.Data || [])).map(v => ({
        code: String(v.taxCode ?? v.TaxCode ?? v.tax_code ?? v.vatCode ?? v.VATCode ?? v.code ?? v.Code ?? '').trim(),
        description: String(v.taxDescription ?? v.TaxDescription ?? v.tax_description ?? v.vatDescription ?? v.VATDescription ?? v.description ?? v.Description ?? ''),
        rate: Number(v.taxValue ?? v.TaxValue ?? v.tax_value ?? v.vatValue ?? v.VATValue ?? v.rate ?? v.Rate ?? v.percentage ?? v.Percentage ?? 0)
    }));
    return vatTypes;
}
function resolveCustomerTaxRate(customer) {
    const code = String(customer.taxCode ?? customer.TaxCode ?? customer.tax_code ?? customer.taxcode ?? customer.Tax_Code ?? customer.vatCode ?? customer.VATCode ?? customer.vat_code ?? customer.VAT_Code ?? customerTaxCode ?? '').trim().toUpperCase();
    const match = vatTypes.find(v => String(v.code || '').trim().toUpperCase() === code);
    if (match) return Number(match.rate || 0);
    const customerRate = Number(customer.taxValue ?? customer.TaxValue ?? customer.tax_value ?? customer.taxRate ?? customer.TaxRate ?? customer.vatValue ?? customer.VATValue ?? customer.vatRate ?? customer.VATRate);
    return Number.isFinite(customerRate) ? customerRate : 0;
}
async function fetchRegimePrice(itemCode, regime) {
    const q = new URLSearchParams({ itemCode, storeCode: STORE_CODE, priceRegime: normalizeRegime(regime) });
    const response = await fetch(`${API_BASE_URL}/api/pos/items/pricing?${q}`, { headers: getAuthHeaders() });
    const result = await parseApiResponse(response);
    const data = result.data || result.Data || result;
    return Number(data.sellingPrice ?? data.SellingPrice ?? 0);
}
async function repriceCartForCustomer() {
    if (!cart.length || !window.currentPOSCustomer) { render(); return; }
    customerPricingBusy = true;
    try {
        await Promise.all(cart.map(async item => {
            try {
                const excl = await fetchRegimePrice(item[1], customerPriceRegime);
                item[2] = excl * (1 + customerTaxRate / 100);
                item.priceRegime = customerPriceRegime;
                item.taxCode = customerTaxCode;
                item.taxType = String(customerTaxCode || '').trim();
                item.taxPer = Number(customerTaxRate || 0);
                item.taxAmnt = 0;
                item.type = 'I';
                item.disAmnt = Number(item.disAmnt || 0);
            } catch (e) { console.warn(`Unable to reprice ${item[1]} for regime ${customerPriceRegime}`, e); }
        }));
    } finally { customerPricingBusy = false; render(); }
}
async function applyCustomerSettings(customer) {
    customerPriceRegime = normalizeRegime(customer.priceRegime ?? customer.PriceRegime ?? customer.price_regime ?? customer.priceregime ?? customer.Price_Regime ?? '001');
    customerTaxCode = String(customer.taxCode ?? customer.TaxCode ?? customer.tax_code ?? customer.taxcode ?? customer.Tax_Code ?? '').trim();
    selectPriceRegimeButton(customerPriceRegime);
    try {
        if (!vatTypes.length) await loadVatTypes();
        customerTaxRate = resolveCustomerTaxRate(customer);
    } catch (e) {
        console.error('VAT setup loading failed:', e);
        const fallback = Number(customer.taxValue ?? customer.TaxValue ?? 0);
        customerTaxRate = Number.isFinite(fallback) ? fallback : 0;
    }
    await repriceCartForCustomer();
}

async function loadCashCustomerFromParameters() {
    const token = getStoredPosToken();
    if (!token) {
        console.warn('POS authentication token missing. Cannot load cash customer.');
        return;
    }

    try {
        // Load system parameters first. CashCustomer identifies the default POS customer.
        const parametersResponse = await fetch(`${API_BASE_URL}/api/pos/parameters`, { headers: getAuthHeaders() });
        const parametersResult = await parseApiResponse(parametersResponse);
        const parameters = parametersResult.data || parametersResult.Data || parametersResult.parameters || parametersResult.Parameters || parametersResult;
        const cashCustomerCode = parameters.CashCustomer ?? parameters.cashCustomer ?? parameters.cash_customer ?? parameters.cashcustomer;
        if (!cashCustomerCode || !String(cashCustomerCode).trim()) {
            throw new Error('CashCustomer was not found in system parameters.');
        }

        // Fetch the customer record for the selected store. This record contains
        // PriceRegime and TaxCode, which drive POS prices and VAT calculations.
        const query = new URLSearchParams({
            storeCode: STORE_CODE,
            customerCode: String(cashCustomerCode).trim()
        });
        const customerResponse = await fetch(`${API_BASE_URL}/api/pos/customers/details?${query}`, { headers: getAuthHeaders() });
        const customerResult = await parseApiResponse(customerResponse);
        const customer = customerResult.data || customerResult.Data || customerResult.customer || customerResult.Customer || customerResult;
        if (!customer || typeof customer !== 'object') {
            throw new Error(`Customer ${cashCustomerCode} was not returned by the API.`);
        }

        // Normalize fields returned by different DTO/property naming conventions.
        customer.code = customer.code ?? customer.Code ?? customer.customerCode ?? customer.CustomerCode ?? String(cashCustomerCode).trim();
        customer.description = customer.description ?? customer.Description ?? customer.customerName ?? customer.CustomerName ?? '';
        customer.balance = customer.balance ?? customer.Balance ?? customer.currentBalance ?? customer.CurrentBalance ?? 0;
        customer.creditLimit = customer.creditLimit ?? customer.CreditLimit ?? customer.credit_limit ?? 0;
        customer.priceRegime = customer.priceRegime ?? customer.PriceRegime ?? customer.price_regime ?? customer.priceregime ?? customer.Price_Regime ?? '001';
        customer.taxCode = customer.taxCode ?? customer.TaxCode ?? customer.tax_code ?? customer.taxcode ?? customer.Tax_Code ?? customer.tax_code_id ?? customer.TaxCodeID ?? customer.taxCodeId ?? customer.vatCode ?? customer.VATCode ?? customer.vat_code ?? customer.VAT_Code ?? '';
        customer.taxValue = customer.taxValue ?? customer.TaxValue ?? customer.tax_value ?? customer.taxRate ?? customer.TaxRate ?? customer.vatValue ?? customer.VATValue ?? customer.vatRate ?? customer.VATRate;
        customer.salesRep = customer.salesRep ?? customer.SalesRep ?? customer.salesRepCode ?? customer.SalesRepCode ?? customer.sales_rep ?? customer.sales_rep_code ?? customer.repCode ?? customer.RepCode ?? customer.employeeCode ?? customer.EmployeeCode ?? '';
        customer.salesRepDescription = customer.salesRepDescription ?? customer.SalesRepDescription ?? customer.repDescription ?? customer.RepDescription ?? customer.employeeName ?? customer.EmployeeName ?? '';

        const codeInput = document.getElementById('customerCode');
        const nameInput = document.getElementById('customerName');
        const balanceInput = document.getElementById('customerBalance');
        const creditNoteInput = document.getElementById('creditNote');

        if (codeInput) codeInput.value = customer.code;
        if (nameInput) nameInput.value = customer.description;
        if (balanceInput) balanceInput.value = fmt(customer.balance);
        if (creditNoteInput) creditNoteInput.value = fmt(customer.creditLimit);

        window.currentPOSCustomer = customer;
        await applyCustomerSettings(customer);

        // Automatically load the sales representative linked to the parameter cash customer.
        if (customer.salesRep) {
            await loadSalesRepForCustomer(customer.salesRep);
            const repDesc = document.getElementById('salesRepDesc');
            if (repDesc && !repDesc.value && customer.salesRepDescription) repDesc.value = customer.salesRepDescription;
        } else {
            const repInput = document.getElementById('salesRep');
            const repDesc = document.getElementById('salesRepDesc');
            if (repInput) repInput.value = '';
            if (repDesc) repDesc.value = '';
        }

        console.info('Cash customer loaded:', customer.code, 'PriceRegime:', customer.priceRegime, 'TaxCode:', customer.taxCode, 'SalesRep:', customer.salesRep, 'Tax rate:', customerTaxRate);
    } catch (error) {
        console.error('Cash customer loading error:', error);
        PosDialog?.error?.('Customer Loading Error', error.message || 'Unable to load the cash customer.');
    }
}

document.getElementById('salesRepLookupModal')?.addEventListener('click', function (e) { if (e.target === this) closeSalesRepLookup(); });
document.getElementById('customerLookupModal')?.addEventListener('click', function (e) { if (e.target === this) closeCustomerLookup(); });
window.addEventListener('message', async function (event) {
    if (!event.data) return;
    if (event.data.type === 'BACKOFFICE_POS_CUSTOMER_SELECTED') {
        let customer = event.data.customer || event.data;
        // The customer list may not include TaxCode. Fetch the authoritative customer
        // detail record before applying VAT and pricing settings.
        customer.code = customer.code ?? customer.Code ?? customer.customerCode ?? customer.CustomerCode ?? customer.customer_code ?? '';
        try {
            if (customer.code) {
                const detailQuery = new URLSearchParams({ storeCode: STORE_CODE, customerCode: String(customer.code).trim() });
                const detailResponse = await fetch(`${API_BASE_URL}/api/pos/customers/details?${detailQuery}`, { headers: getAuthHeaders() });
                const detailResult = await parseApiResponse(detailResponse);
                const detail = detailResult.data || detailResult.Data || detailResult.customer || detailResult.Customer || detailResult;
                if (detail && typeof detail === 'object') {
                    // Detail record takes precedence, especially for TaxCode/TaxValue.
                    customer = { ...customer, ...detail };
                    customer.code = customer.code ?? customer.Code ?? customer.customerCode ?? customer.CustomerCode ?? String(event.data.customer?.code || '').trim();
                }
            }
        } catch (detailError) {
            console.warn('Could not load full customer details; using lookup data:', detailError);
        }
        // Normalize customer API/lookup field names before VAT and price-regime logic.
        customer.code = customer.code ?? customer.Code ?? customer.customerCode ?? customer.CustomerCode ?? customer.customer_code ?? '';
        customer.description = customer.description ?? customer.Description ?? customer.customerName ?? customer.CustomerName ?? customer.name ?? customer.Name ?? '';
        customer.priceRegime = customer.priceRegime ?? customer.PriceRegime ?? customer.price_regime ?? customer.priceregime ?? customer.Price_Regime ?? '001';
        customer.taxCode = customer.taxCode ?? customer.TaxCode ?? customer.tax_code ?? customer.taxcode ?? customer.Tax_Code ?? customer.vatCode ?? customer.VATCode ?? customer.vat_code ?? customer.VAT_Code ?? '';
        customer.taxValue = customer.taxValue ?? customer.TaxValue ?? customer.tax_value ?? customer.taxRate ?? customer.TaxRate ?? customer.vatValue ?? customer.VATValue ?? customer.vatRate ?? customer.VATRate;
        const code = document.getElementById('customerCode');
        const name = document.getElementById('customerName');
        const balance = document.getElementById('customerBalance');
        const creditNote = document.getElementById('creditNote');
        if (code) code.value = customer.code ?? customer.Code ?? '';
        if (name) name.value = customer.description ?? customer.Description ?? '';
        if (balance) balance.value = fmt(Number(customer.balance ?? customer.Balance ?? 0));
        if (creditNote) creditNote.value = fmt(Number(customer.creditLimit ?? customer.CreditLimit ?? 0));
        window.currentPOSCustomer = customer;
        closeCustomerLookup();
        await applyCustomerSettings(customer);
        // Automatically assign the sales representative linked to this customer.
        loadSalesRepForCustomer(customer.salesRep ?? customer.SalesRep ?? customer.salesRepCode ?? customer.SalesRepCode ?? customer.sales_rep ?? customer.sales_rep_code ?? customer.repCode ?? customer.RepCode ?? customer.employeeCode ?? customer.EmployeeCode ?? '');
    } else if (event.data.type === 'BACKOFFICE_POS_CUSTOMER_CLOSE') {
        closeCustomerLookup();
    } else if (event.data.type === 'BACKOFFICE_POS_SALESREP_SELECTED') {
        const rep = event.data.salesRep || event.data.rep || event.data;
        const code = document.getElementById('salesRep');
        const desc = document.getElementById('salesRepDesc');
        if (code) code.value = rep.code ?? rep.Code ?? '';
        if (desc) desc.value = rep.description ?? rep.Description ?? '';
        closeSalesRepLookup();
    } else if (event.data.type === 'BACKOFFICE_POS_SALESREP_CLOSE') {
        closeSalesRepLookup();
    }
});

const quickScanCheckbox = document.getElementById('quickScan');
if (quickScanCheckbox) {
    quickScanCheckbox.addEventListener('change', () => {
        saveUseSmartInvoiceParameter(quickScanCheckbox.checked);
    });
}

async function initializePOS() {
    try {
        const config = window.POSApi.terminal(await window.POSSettingsStorage.load());
        if (!window.POSApi.sessionMatches(config)) {
            window.POSApi.clearSession();
            window.location.replace('login.html');
            return;
        }
    } catch (error) {
        window.POSApi.openSettings(error.message || 'Unable to load till settings.');
        return;
    }
    updateQuotationModeUI();
    render();
    await Promise.allSettled([
        loadPLUCategories(),
        loadNegativeStockParameter(),
        loadCashCustomerFromParameters(),
        loadUseSmartInvoiceParameter()
    ]);
}

initialiseLineDiscountPermission();
initialiseInclPricePermission();
initializePOS().then(() => focusItemCode());


let selectedPaymentMethod = 'cash';
let tenderTotal = 0;



function normalizePaymentType(method) {
    const value = String(method || '').trim().toLowerCase().replace(/[\s_-]+/g, '');
    if (value === 'cash') return 'Cash';
    if (value === 'eft' || value === 'electronicfundstransfer') return 'EFT';
    if (value === 'card' || value === 'creditcard' || value === 'credit') return 'Card';
    if (value === 'debitcard' || value === 'debit') return 'DebitCard';
    if (value === 'cheque' || value === 'check') return 'Cheque';
    if (value === 'voucher') return 'Voucher';
    if (value === 'split') return 'Split';
    if (value === 'onaccount' || value === 'account' || value === 'credit') return 'OnAccount';
    throw new Error('Unsupported payment method: ' + (method || '(empty)'));
}

async function savePOSTransaction(payment) {
    const customerCode = String(document.getElementById('customerCode')?.value || 'CASH').trim();
    const salesCode = String(document.getElementById('salesRep')?.value || '').trim();
    const saleTotal = cart.reduce((sum, item) => sum + Number(item[2] || 0) * Number(item.qty || 0), 0);

    // A cart containing only negative quantities is a standalone Credit Note.
    // The API's Credit Note contract requires positive quantities and prices;
    // it applies the negative document sign when persisting the transaction.
    // Mixed positive/negative carts remain Tax Invoices and keep their signed lines.
    const isCreditNote = cart.length > 0 && cart.every(item => Number(item.qty || 0) < 0);

    const lines = cart.map(item => {
        const rawQuantity = Number(item.qty || 0);
        const quantity = isCreditNote ? Math.abs(rawQuantity) : rawQuantity;
        const inclPrice = Math.abs(Number(item[2] || 0));
        const taxPercent = Number(item.taxPer ?? customerTaxRate ?? 0);
        const exclPrice = taxPercent > 0 ? inclPrice / (1 + taxPercent / 100) : inclPrice;

        return {
            itemCode: String(item[1] || ''),
            lineType: item.type || 'I',
            description: String(item[0] || ''),
            quantity,
            // Credit Notes send positive line values; the API stores them negative.
            // Mixed Tax Invoices retain matching negative quantity/price signs.
            exclPrice: Number((isCreditNote ? Math.abs(exclPrice) : (rawQuantity < 0 ? -Math.abs(exclPrice) : Math.abs(exclPrice))).toFixed(6)),
            discountPercent: Number(item.discountPercent || 0),
            taxPercent,
            taxCode: String(item.taxType || customerTaxCode || ''),
            costPrice: Number(isCreditNote ? Math.abs(Number(item.costPrice || item.cost || 0)) : Number(item.costPrice || item.cost || 0)),
            storeCode: STORE_CODE,
            unit: String(item.unit || 'EA'),
            isExternalService: item.isExternalService === true,
            serviceProvider: item.serviceProvider || '',
            serviceCategory: item.serviceCategory || '',
            networkId: item.networkId || '',
            networkName: item.networkName || '',
            smartcallProductId: item.smartcallProductId || '',
            productType: item.productType || '',
            productTypeCode: item.productTypeCode || '',
            cellphoneNumber: item.cellphoneNumber || '',
            meterReference: item.meterReference || '',
            customerReference: item.customerReference || '',
            accountType: item.accountType || '',
            serviceAmount: Number(item.serviceAmount || 0),
            smartcallProduct: item.smartcallProduct || null
        };
    });

    const payload = {
        docType: isCreditNote ? 2 : 1,
        paymentType: normalizePaymentType(payment.method),
        splitPayments: Array.isArray(payment.splitPayments) ? payment.splitPayments.map(p => ({ method: normalizePaymentType(p.method), amount: Number(p.amount || 0) })) : [],
        changeAmount: Number(payment.change || 0),
        finaliseDocument: true,
        existingDocumentNumber: '',
        storeCode: STORE_CODE,
        customerCode,
        userId: '',
        tillNumber: TILL_NUMBER,
        salesCode,
        saleDate: new Date().toISOString(),
        reference: isCreditNote ? recalledInvoiceNumber : '',
        period: '01',
        documentDiscount: isCreditNote ? recalledDocumentDiscount : 0,
        documentDiscountPercent: isCreditNote ? recalledDocumentDiscountPercent : 0,
        totalWeight: 0,
        lines
    };

    const response = await fetch(`${API_BASE_URL}/api/pos/sales-documents/save`, {
        method: 'POST',
        headers: getAuthHeaders(),
        body: JSON.stringify(payload)
    });

    const result = await parseApiResponse(response);
    if (!result?.success) throw new Error(result?.message || 'The API did not confirm the sale was saved.');

    return {
        documentNumber: result.documentNumber || result.DocumentNumber || '',
        docType: isCreditNote ? 2 : 1,
        docDesc: String(result.docDesc ?? result.DocDesc ?? '').trim(),
        total: result.totals?.total ?? saleTotal,
        exclusive: result.totals?.exclusive,
        vat: result.totals?.vat,
        payment: payment
    };
}


// ======================================================
// NATIVE 80MM RECEIPT PRINTING
// Printing is deliberately isolated from transaction saving.
// A printer error must never undo or interrupt a successfully saved sale.
// ======================================================

function getCashSalePrinterConfig(settings, saved, payment) {
    const printerRows = Array.isArray(settings?.printers)
        ? settings.printers
        : Array.isArray(settings?.printerSettings)
            ? settings.printerSettings
            : [];

    return printerRows.find(row => {
        const documentName = String(
            row.document ?? row.documentType ?? row.transactionType ?? row.name ?? ''
        ).trim().toLowerCase();

        const names = Number(saved?.docType) === 2 ? ['cashreturns','cashreturn'] : normalizePaymentType(payment?.method) === 'OnAccount' ? ['accountsales','accountsale'] : ['cashsales','cashsale'];
        return names.includes(documentName.replace(/[\s_-]+/g, ''));
    }) || null;
}

function getReceiptPrinterName(config) {
    if (!config) return '';

    const name = String(
        config.printerName ?? config.printer ?? config.deviceName ?? ''
    ).trim();

    if (!name || /^(default|default receipt printer|windows default printer|default windows printer)$/i.test(name)) {
        return '';
    }

    return name;
}

async function printA4Invoice(documentNumber, docType, options, reprint = false) {
    const query = new URLSearchParams({ documentNumber, docType: String(docType), storeCode: STORE_CODE, reprint: String(reprint) });
    const response = await fetch(`${API_BASE_URL}/api/pos/sales-documents/a4-pdf?${query}`, { headers: getAuthHeaders() });
    if (!response.ok) throw new Error(`A4 invoice request failed (HTTP ${response.status}).`);
    if (!response.headers.get('content-type')?.includes('application/pdf')) throw new Error('Invalid invoice PDF response.');
    return window.posNativePrinter.printA4(new Uint8Array(await response.arrayBuffer()), options);
}

async function printSavedSaleReceipt(saved, payment, saleItems) {
    try {
        if (!window.posNativeSettings || !window.posNativePrinter) {
            console.warn('Native receipt printing is unavailable in this application session.');
            return;
        }

        const settings = await window.posNativeSettings.load();
        const config = getCashSalePrinterConfig(settings, saved, payment);

        if (!config) {
            console.info('No cash-sale receipt printer configuration was found. Sale was saved without printing.');
            return;
        }

        const autoPrint = config.autoPrint ?? config.auto_print ?? config.auto;
        if (autoPrint !== true && Number(autoPrint) !== 1 && String(autoPrint).toLowerCase() !== 'true') {
            console.info('Automatic cash-sale receipt printing is disabled.');
            return;
        }

        if (config.a4 === true) {
            await printA4Invoice(saved.documentNumber, saved.docType, { printerName: getReceiptPrinterName(config), copies: config.copies ?? 1 });
            return;
        }
        const items = (Array.isArray(saleItems) ? saleItems : []).map(item => {
            const quantity = Number(item.qty || 0);
            const unitPrice = Number(item[2] || 0);

            return {
                itemCode: String(item[1] || ''),
                description: String(item[0] || ''),
                quantity,
                price: unitPrice,
                lineTotal: unitPrice * quantity,
                isExternalService: item.isExternalService === true,
                cellphoneNumber: item.cellphoneNumber || '',
                meterReference: item.meterReference || '',
                accountType: item.accountType || '',
                serviceProvider: item.serviceProvider || ''
            };
        });

        const total = Number(saved?.total ?? payment?.total ?? 0);
        const paymentMethod = String(payment?.method || 'Cash');
        const splitPayments = Array.isArray(payment?.splitPayments)
            ? payment.splitPayments.map(part => ({
                method: String(part.method || ''),
                amount: Number(part.amount || 0)
            }))
            : [];

        const customer = window.currentPOSCustomer || {};
        const customerName = String(
            customer.name ??
            customer.customerName ??
            customer.CustomerName ??
            document.getElementById('customerName')?.value ??
            (document.getElementById('customerCode')?.value === 'CASH' ? 'Cash Customer' : '') ??
            'Cash Customer'
        );

        const receipt = {
            documentNumber: String(saved?.documentNumber || ''),
            documentType: (saved?.docDesc || 'DOCUMENT').toUpperCase(),
            date: new Date().toLocaleString(),
            customer: customerName,
            cashier: getPOSUserName(),
            tillNumber: String(settings?.tillNumber || settings?.till || '001'),
            storeName: String(settings?.storeName || settings?.storeNumber || STORE_CODE),
            companyName: String(settings?.companyName || settings?.businessName || 'Legend Systems POS'),
            companyAddress: String(settings?.companyAddress || settings?.address || ''),
            companyPhone: String(settings?.companyPhone || settings?.phone || ''),
            items,
            subtotal: total,
            exclusive: saved?.exclusive,
            vat: saved?.vat,
            storeCode: STORE_CODE,
            total,
            paymentMethod,
            splitPayments,
            received: Number(payment?.received ?? total),
            change: Number(payment?.change || 0),
            ...await loadStoreReceiptDetails()
        };

        if (!receipt.documentNumber) {
            console.warn('Receipt printing skipped because the saved transaction did not return a document number.');
            return;
        }

        const result = await window.posNativePrinter.printReceipt(receipt, {
            printerName: getReceiptPrinterName(config),
            copies: config.copies ?? config.numberOfCopies ?? 1
        });

        if (result?.success) {
            console.log('Receipt printed successfully:', receipt.documentNumber, result.printerName || '');
        } else {
            console.warn('Receipt printing was not confirmed:', result);
        }
    } catch (error) {
        // Do not throw: printing failure must not affect the completed sale.
        console.error('Receipt printing failed. The sale remains saved:', error);
        PosDialog.warning('Printing Failed', 'The sale is saved. ' + error.message);
    }
}

function openTender() {
    if (!cart.length) { PosDialog.warning('Empty Sale', 'Add items before proceeding to payment.'); return; }

    // A new checkout must always start with the cashier's original permissions.
    clearTemporaryPosPermissionGrants();

    let overlay = document.getElementById('tenderOverlay');
    let frame = document.getElementById('tenderSaleFrame');
    if (!overlay || !frame) {
        const created = ensurePOSLookupOverlay('tenderOverlay', 'tenderSaleFrame', 'Tender / Payment');
        overlay = created.overlay;
        frame = created.frame;
    }

    overlay.style.display = 'flex';
    overlay.classList.add('open');
    overlay.setAttribute('aria-hidden', 'false');

    frame.onload = function () {
        frame.contentWindow.postMessage({
            type: 'BACKOFFICE_POS_TENDER_INIT',
            cart: cart,
            total: cart.reduce((sum, p) => sum + p[2] * p.qty, 0)
        }, '*');
    };

    frame.src = 'tender_sale.html';
}

function closeTender() {
    // Revert all manager overrides immediately when this checkout ends,
    // whether the cashier completes the sale or cancels the tender screen.
    clearTemporaryPosPermissionGrants();

    const overlay = document.getElementById('tenderOverlay');
    const frame = document.getElementById('tenderSaleFrame');
    overlay.classList.remove('open');
    overlay.style.display = 'none';
    overlay.setAttribute('aria-hidden', 'true');
    if (frame) {
        frame.onload = null;
        frame.src = 'about:blank';
    }
}

let saleCompletionInProgress = false;

window.addEventListener('message', function (event) {
    if (!event.data || event.data.type !== 'BACKOFFICE_POS_RECALL_INVOICE') return;
    recallWholeInvoice(event.data.documentNumber, event.data.storeCode || STORE_CODE);
});



// Transaction Lookup printer bridge. The lookup iframe never accesses Electron
// APIs directly; requests are handled by this trusted POS window.
window.addEventListener('message', async function (event) {
    const data = event.data || {};
    if (!data.requestId) return;

    if (data.type === 'BACKOFFICE_POS_GET_REPRINT_SETTINGS') {
        try {
            if (!window.posNativeSettings) throw new Error('Native POS settings integration is unavailable.');
            const settings = await window.posNativeSettings.load();
            event.source?.postMessage({
                type: 'BACKOFFICE_POS_GET_REPRINT_SETTINGS_RESULT',
                requestId: data.requestId,
                success: true,
                settings: settings || {}
            }, '*');
        } catch (error) {
            event.source?.postMessage({
                type: 'BACKOFFICE_POS_GET_REPRINT_SETTINGS_RESULT',
                requestId: data.requestId,
                success: false,
                message: error.message || 'Unable to load Till Settings.'
            }, '*');
        }
        return;
    }

    if (data.type === 'BACKOFFICE_POS_GET_PRINTERS') {
        try {
            if (!window.posNativePrinter) throw new Error('Native printer integration is unavailable.');
            const printers = await window.posNativePrinter.getPrinters();
            event.source?.postMessage({
                type: 'BACKOFFICE_POS_GET_PRINTERS_RESULT',
                requestId: data.requestId,
                success: true,
                printers
            }, '*');
        } catch (error) {
            event.source?.postMessage({
                type: 'BACKOFFICE_POS_GET_PRINTERS_RESULT',
                requestId: data.requestId,
                success: false,
                message: error.message || 'Unable to load printers.'
            }, '*');
        }
        return;
    }

    if (data.type === 'BACKOFFICE_POS_PRINT_REPRINT') {
        if (event.origin !== window.location.origin || event.source !== document.getElementById('transactionListFrame')?.contentWindow) return;
        try {
            if (!window.posNativePrinter) throw new Error('Native printer integration is unavailable.');
            if (!data.receipt?.documentNumber) throw new Error('Document number is missing.');
            const settings = window.posNativeSettings ? await window.posNativeSettings.load() : {};
            const receipt = {
                companyName: String(settings?.companyName || settings?.businessName || 'Legend Systems POS'),
                storeName: String(settings?.storeName || settings?.storeNumber || STORE_CODE),
                companyAddress: String(settings?.companyAddress || settings?.address || ''),
                companyPhone: String(settings?.companyPhone || settings?.phone || ''),
                storeCode: STORE_CODE,
                ...data.receipt,
                isReprint: true,
                ...await loadStoreReceiptDetails()
            };
            const options = { printerName: String(data.printerName || ''), copies: data.copies ?? 1 };
            const result = data.a4 === true
                ? await printA4Invoice(receipt.documentNumber, receipt.documentTypeCode, options, true)
                : await window.posNativePrinter.printReceipt(receipt, options);
            event.source?.postMessage({
                type: 'BACKOFFICE_POS_PRINT_REPRINT_RESULT',
                requestId: data.requestId,
                success: !!result?.success,
                printerName: result?.printerName || data.printerName || ''
            }, '*');
        } catch (error) {
            event.source?.postMessage({
                type: 'BACKOFFICE_POS_PRINT_REPRINT_RESULT',
                requestId: data.requestId,
                success: false,
                message: error.message || 'Printing failed.'
            }, '*');
        }
    }
});

// The tender iframe requests authorisation from this parent POS window.
// Only accept requests from the currently open tender iframe.
window.addEventListener('message', async function (event) {
    const data = event.data || {};
    if (data.type !== 'BACKOFFICE_POS_PERMISSION_REQUEST') return;

    const frame = document.getElementById('tenderSaleFrame');
    if (!frame || event.source !== frame.contentWindow || event.origin !== window.location.origin) return;

    const permission = String(data.permission || '').trim();
    const allowedPermissions = new Set([
        'POSCashSales', 'POSCardSales', 'POSAccountSales', 'POSSplitTender'
    ]);
    let authorised = false;
    let message = '';

    try {
        if (!allowedPermissions.has(permission)) {
            message = 'The requested payment permission is not recognised.';
        } else {
            authorised = await ensurePosPermission(permission, data.actionLabel || 'Complete payment');
            if (!authorised) message = 'Manager authorisation was cancelled or denied.';
        }
    } catch (error) {
        console.error('Tender permission check failed:', error);
        message = error.message || 'Unable to verify payment permission.';
    }

    event.source?.postMessage({
        type: 'BACKOFFICE_POS_PERMISSION_RESULT',
        requestId: data.requestId,
        authorised,
        message
    }, event.origin);
});

// Payout iframe manager authorisation.
// Approval applies to one payout only and is not stored as a temporary POS permission.
window.addEventListener('message', async function (event) {
    const data = event.data || {};

    if (data.type !== 'BACKOFFICE_POS_PAYOUT_PERMISSION_REQUEST') {
        return;
    }

    const frame = document.getElementById('payoutFrame');

    // Only accept requests from the currently open payout iframe.
    if (
        !frame ||
        event.source !== frame.contentWindow ||
        event.origin !== window.location.origin
    ) {
        return;
    }

    let authorised = false;
    let message = '';

    try {
        if (hasPosPermission('POSPayout')) {
            authorised = true;
        } else {
            // Do not add POSPayout to the temporary permission set.
            // This approval is only for the payout currently being saved.
            authorised = await showManagerAuthorisation(
                'POSPayout',
                'Authorise cash payout'
            );
        }

        if (!authorised) {
            message = 'Manager authorisation was cancelled or denied.';
        }
    } catch (error) {
        console.error('Payout authorisation error:', error);
        message = error.message || 'Unable to authorise payout.';
    }

    event.source.postMessage({
        type: 'BACKOFFICE_POS_PAYOUT_PERMISSION_RESULT',
        requestId: data.requestId,
        authorised: authorised,
        message: message
    }, event.origin);
});

// Transaction Listing: one-action reprint permission.
window.addEventListener('message', async function (event) {
    const data = event.data || {};

    if (data.type !== 'BACKOFFICE_POS_REPRINT_PERMISSION_REQUEST') {
        return;
    }

    // Verify the request comes from the transaction listing iframe.
    const frame = document.getElementById('transactionListFrame');

    if (
        !frame ||
        event.source !== frame.contentWindow ||
        event.origin !== window.location.origin
    ) {
        return;
    }

    let authorised = false;

    try {
        if (hasPosPermission('POSReprintInvoice')) {
            authorised = true;
        } else {
            // Do not save this approval as a temporary permission grant.
            authorised = await showManagerAuthorisation(
                'POSReprintInvoice',
                data.actionLabel || 'Reprint Invoice'
            );
        }
    } catch (error) {
        console.error('Reprint authorisation failed:', error);
    }

    event.source.postMessage({
        type: 'BACKOFFICE_POS_REPRINT_PERMISSION_RESULT',
        requestId: data.requestId,
        authorised
    }, event.origin);
});

window.addEventListener('message', async function (event) {
    if (!event.data) return;

    if (event.data.type === 'BACKOFFICE_POS_TENDER_CLOSE') {
        closeTender();
        return;
    }

    if (event.data.type !== 'BACKOFFICE_POS_TENDER_COMPLETE') {
        return;
    }

    // Prevent double-clicks or duplicate iframe messages from saving twice.
    if (saleCompletionInProgress) {
        console.warn('A sale completion request is already being processed.');
        return;
    }

    saleCompletionInProgress = true;

    const payment = event.data;
    const saleItemsForReceipt = cart.map(item => ({ ...item }));

    try {
        if (!cart.length) {
            throw new Error('There are no items to save.');
        }

        // Final parent-side enforcement: never trust the iframe alone to enforce payment permissions.
        const paymentAuthorised = await ensureTenderPaymentPermissions(payment);
        if (!paymentAuthorised) {
            throw new Error('Payment was not authorised. Ask a manager to approve this payment method.');
        }

        const saved = await savePOSTransaction(payment);

        // A quotation is marked as converted only after the invoice save succeeds.
        // The API update is conditional on doc_type=3 and invoice_used=0.
        if (currentQuotationNumber && Number(saved.docType) === 1) {
            const convertedQuotationNumber = currentQuotationNumber;
            try {
                const markResponse = await fetch(
                    `${API_BASE_URL}/api/pos/TransactionList/quotation/${encodeURIComponent(convertedQuotationNumber)}/mark-used?store=${encodeURIComponent(STORE_CODE)}`,
                    { method: 'POST', headers: getAuthHeaders() }
                );
                await parseApiResponse(markResponse);
                currentQuotationNumber = '';
                console.log(`Quotation ${convertedQuotationNumber} marked as converted.`);
            } catch (quotationMarkError) {
                console.error('Invoice saved, but quotation could not be marked as used:', quotationMarkError);
                PosDialog.warning(
                    'Invoice Saved',
                    `Invoice ${saved.documentNumber} was saved, but quotation ${convertedQuotationNumber} could not be marked as converted. Please refresh and check the quotation list.`
                );
            }
        }

        // Start receipt printing after the API confirms the sale.
        // Do not await printing: printer issues must not block checkout.
        void printSavedSaleReceipt(saved, payment, saleItemsForReceipt);

        // If this transaction was resumed from a held sale, mark that held sale
        // completed only after the invoice has been successfully saved.
        if (currentHeldSaleID) {
            try {
                const heldSaleID = currentHeldSaleID;
                const completeResponse = await fetch(
                    `${API_BASE_URL}/api/pos/savesale/${heldSaleID}/complete?store=${encodeURIComponent(STORE_CODE)}`,
                    { method: 'POST', headers: getAuthHeaders() }
                );

                await parseApiResponse(completeResponse);
                currentHeldSaleID = null;
                currentHeldSaleName = "";
            } catch (heldSaleError) {
                console.warn(
                    'Invoice saved, but the held sale could not be marked completed:',
                    heldSaleError
                );

                PosDialog.warning(
                    'Invoice Saved',
                    'The invoice was saved successfully, but the resumed held sale could not be removed from the held-sales list.'
                );
            }
        }

        closeTender();

        cart = [];
        selectedCartCode = null;
        recalledInvoiceNumber = '';
        currentQuotationNumber = '';
        recalledDocumentDiscount = 0;
        recalledDocumentDiscountPercent = 0;
        setReturnMode(false);
        render();

        // Refresh the visible product cards after a successfully saved sale so
        // their Stock on Hand values reflect the latest server-side inventory.
        // Clear cached values first; renderGrid() will request fresh stock for
        // the currently displayed products without changing the selected page.
        stockCache.clear();
        if (catalogView === 'products' && products.length) {
            renderGrid();
        }

        // Reset customer after finalising so the next sale starts with the configured CashCustomer.
        await loadCashCustomerFromParameters();

        PosDialog.success(
            'Sale Saved',
            'Document Number: ' + saved.documentNumber +
            '\nPayment method: ' + payment.method +
            '\nTotal: ' + fmt(payment.total) +
            '\nReceived: ' + fmt(payment.received) +
            '\nChange: ' + fmt(payment.change)
        );

    } catch (error) {
        console.error('POS transaction save failed:', error);

        PosDialog.error(
            'Sale Not Saved',
            error.message || 'The transaction could not be saved. Your sale remains on screen.'
        );

    } finally {
        saleCompletionInProgress = false;
    }
});

document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && document.getElementById('tenderOverlay')?.classList.contains('open')) closeTender();
});

// Transaction-in-progress modal. It requires the cashier to click OK.
function showTransactionInProgress() {
    const existing = document.getElementById('transactionInProgressOverlay');
    if (existing) return;

    const overlay = document.createElement('div');
    overlay.id = 'transactionInProgressOverlay';
    overlay.innerHTML = `
        <div class="transaction-progress-modal" role="alertdialog" aria-modal="true" aria-labelledby="transactionProgressTitle" aria-describedby="transactionProgressMessage">
            <div class="transaction-progress-icon">!</div>
            <h2 id="transactionProgressTitle">Transaction in Progress</h2>
            <p id="transactionProgressMessage">You cannot perform this function while you are busy with a transaction.</p>
            <button type="button" class="transaction-progress-ok">OK</button>
        </div>`;

    const style = document.createElement('style');
    style.textContent = `
        #transactionInProgressOverlay{position:fixed;inset:0;z-index:1000001;background:rgba(0,0,0,.78);display:flex;align-items:center;justify-content:center;padding:20px}
        .transaction-progress-modal{width:min(440px,100%);background:#242629;color:#f4f5f6;border:1px solid #3d4145;border-radius:16px;padding:26px 28px 24px;text-align:center;box-shadow:0 25px 80px rgba(0,0,0,.65);font-family:inherit}
        .transaction-progress-icon{width:44px;height:44px;margin:0 auto 16px;border-radius:13px;background:#4b4020;color:#ffc107;display:flex;align-items:center;justify-content:center;font-size:25px;font-weight:800}
        .transaction-progress-modal h2{margin:0 0 12px;font-size:18px;font-weight:700}
        .transaction-progress-modal p{margin:0 0 22px;color:#c3c7cb;font-size:14px;line-height:1.65}
        .transaction-progress-ok{min-width:90px;height:36px;border:0;border-radius:8px;background:#0879cf;color:#fff;font-weight:600;cursor:pointer}
        .transaction-progress-ok:hover{background:#0b8be8}
    `;
    document.head.appendChild(style);
    document.body.appendChild(overlay);

    const close = () => { overlay.remove(); style.remove(); focusItemCode(); };
    const ok = overlay.querySelector('.transaction-progress-ok');
    ok.addEventListener('click', close);
    ok.focus();
    overlay.addEventListener('keydown', e => {
        if (e.key === 'Enter') { e.preventDefault(); close(); }
    });
}

// Block navigation/utility functions while a sale contains lines.
// Sale controls (Tender, Clear Sale, Delete Line, Hold, Resume) remain untouched.
(function installTransactionGuard() {
    const restrictedActions = [
        'orders', 'pay out', 'payout', 'cashup', 'cash up',
        'transactions', 'layby', 'lay-by', 'logout'
    ];

    document.addEventListener('click', function (event) {
        if (!cart || cart.length === 0) return;
        const target = event.target instanceof Element ? event.target : null;
        const button = target?.closest('button, a, [role="button"]');
        if (!button) return;
        const label = (button.innerText || button.textContent || '')
            .replace(/\s+/g, ' ').trim().toLowerCase();
        if (!label) return;
        if (!restrictedActions.some(action => label === action || label.includes(action))) return;
        event.preventDefault();
        event.stopPropagation();
        if (typeof event.stopImmediatePropagation === 'function') event.stopImmediatePropagation();
        showTransactionInProgress();
    }, true);
})();


function loadLoggedInCashierName() {

    const cashierElement = document.getElementById('loggedInCashierName');

    if (!cashierElement) return;

    try {

        const storedUser = sessionStorage.getItem('legend_systems_pos_user');

        if (!storedUser) {
            cashierElement.textContent = 'Unknown User';
            return;
        }

        const user = JSON.parse(storedUser);

        const firstName = user.firstName || user.FirstName || '';
        const lastName = user.lastName || user.LastName || '';

        const cashierName =
            user.fullName ||
            user.FullName ||
            user.name ||
            user.Name ||
            user.employeeName ||
            user.EmployeeName ||
            user.displayName ||
            user.DisplayName ||
            `${firstName} ${lastName}`.trim() ||
            user.username ||
            user.Username ||
            user.userName ||
            user.UserName;

        cashierElement.textContent = cashierName || 'Unknown User';

    } catch (error) {

        console.error('Unable to load cashier name:', error);
        cashierElement.textContent = 'Unknown User';

    }
}

loadLoggedInCashierName();

(function () { const s = document.createElement('style'); s.textContent = '.pluMessage{padding:20px;color:#9fb3c8;text-align:center;grid-column:1/-1}.cats button.nav:disabled{opacity:.35;cursor:not-allowed}'; document.head.appendChild(s); })();

(function () { const s = document.createElement('style'); s.textContent = '.products .foot button:disabled{opacity:.4;cursor:not-allowed}.pluPageInfo{font-size:12px;opacity:.7}.products .foot{display:flex;align-items:center;justify-content:space-between;gap:8px}'; document.head.appendChild(s); })();

