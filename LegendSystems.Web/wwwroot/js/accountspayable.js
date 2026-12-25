

// Central API URL is managed by index.html.
// Pages opened inside the BackOffice iframe use the parent's apiUrl() helper.

function getCentralApiHost() {
    let frame = window;
    const visited = [];

    while (frame && !visited.includes(frame)) {
        visited.push(frame);
        try {
            if (typeof frame.apiUrl === 'function' &&
                typeof frame.getApiHeaders === 'function') {
                return frame;
            }
            if (frame === frame.parent) break;
            frame = frame.parent;
        } catch (error) {
            break;
        }
    }

    try {
        const opener = window.opener;
        if (opener && typeof opener.apiUrl === 'function' &&
            typeof opener.getApiHeaders === 'function') {
            return opener;
        }
    } catch (error) { }

    throw new Error(
        'Central API configuration is unavailable. Ensure api-config.js is loaded in index.html before opening Accounts Payable.'
    );
}

const API_HOST = getCentralApiHost();
const API_BASE = API_HOST.apiUrl('api').replace(/\/+$/, '');

// Expose the central header helper to the embedded supplier-lookup iframe.
if (typeof window.getApiHeaders !== 'function') {
    window.getApiHeaders = extraHeaders => API_HOST.getApiHeaders(extraHeaders || {});
}

const $ = id => document.getElementById(id);
// Currency display follows the selected company's BackOfficeParameters.
let currencySymbol = '';
let currencyCulture = 'en-ZA';

function loadCurrencyCulture() {
    try {
        const host = window.parent !== window ? window.parent : window;
        const parameters = host.BackOfficeParameters || window.BackOfficeParameters || {};
        currencySymbol = String(
            parameters.CurrencySymbol ??
            parameters.currencySymbol ??
            ''
        ).trim();
        currencyCulture = String(
            parameters.culture_info ??
            parameters.CultureInfo ??
            parameters.cultureInfo ??
            'en-ZA'
        ).trim() || 'en-ZA';
    } catch (error) {
        console.warn('Unable to read company currency settings:', error);
        currencySymbol = '';
        currencyCulture = 'en-ZA';
    }
}

function formatAmount(n) {
    const value = Number(n ?? 0);
    return new Intl.NumberFormat(currencyCulture, {
        minimumFractionDigits: 2,
        maximumFractionDigits: 2
    }).format(Number.isFinite(value) ? value : 0);
}

function currency(n) {
    const amount = formatAmount(n);
    return currencySymbol ? `${currencySymbol} ${amount}` : amount;
}

function applyCurrencyCulture() {
    document.querySelectorAll('.currency-symbol').forEach(element => {
        element.textContent = currencySymbol;
    });
}
const today = new Date();
let invoices = [], payments = [], ageAnalysis = [], ageSummary = null, view = 'all', selectedId = null, currentSummary = null, loadingInvoices = false, loadingAgeAnalysis = false;
let availableSuppliers = [];
let paymentSummary = null, loadingPayments = false;
let storeRefreshSequence = 0;
const PAGE_SIZE = 50;
let invoicePage = 1;
let invoiceTotalCount = 0;
let invoiceTotalPages = 1;
let invoiceSearchTimer = null;
let invoiceRequestSequence = 0;
let paymentPage = 1;
let paymentTotalCount = 0;
let paymentTotalPages = 1;
let supplierLookupContext = 'invoice';
let paymentInvoices = [];


function hasApiAccess() {
    try {
        API_HOST.getApiHeaders();
        return true;
    } catch (error) {
        console.warn('Central API authentication/company context is unavailable:', error);
        return false;
    }
}

function apiHeaders(extraHeaders = {}) {
    return API_HOST.getApiHeaders({
        Accept: 'application/json',
        ...extraHeaders
    });
}
function setApiStatus(message, error = false) {
    const e = $('apiStatus'); if (!e) return; e.textContent = message; e.style.color = error ? 'var(--erp-error-text)' : '';
}
let pageLoadingCount = 0;
let pageLoadingShowTimer = null;

function showPageLoading(message = 'Loading Accounts Payable...') {
    const overlay = $('productLoadingOverlay');
    if (!overlay) return;
    pageLoadingCount++;
    const label = $('productLoadingMessage');
    if (label) label.textContent = message;
    clearTimeout(pageLoadingShowTimer);
    pageLoadingShowTimer = setTimeout(() => {
        overlay.classList.add('active');
        overlay.setAttribute('aria-hidden', 'false');
    }, 100);
}

function hidePageLoading() {
    pageLoadingCount = Math.max(0, pageLoadingCount - 1);
    if (pageLoadingCount > 0) return;
    clearTimeout(pageLoadingShowTimer);
    const overlay = $('productLoadingOverlay');
    if (!overlay) return;
    overlay.classList.remove('active');
    overlay.setAttribute('aria-hidden', 'true');
}

async function fetchWithTimeout(url, options = {}, timeoutMs = 12000) {
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), timeoutMs);
    showPageLoading('Loading Accounts Payable data...');
    try {
        return await window.backOfficeFetch(url, { ...options, signal: controller.signal });
    } catch (error) {
        if (error.name === 'AbortError') {
            throw new Error(`Request timed out after ${timeoutMs / 1000}s: ${url}. Check that LegendSystems.API is running and that its HTTPS port is correct.`);
        }
        if (error instanceof TypeError) {
            throw new Error(`Cannot reach ${url}. Check the API URL, HTTPS certificate and CORS configuration. Details: ${error.message}`);
        }
        throw error;
    } finally {
        clearTimeout(timeout);
        hidePageLoading();
    }
}

async function parseResponse(response, label) {
    const raw = await response.text(); let data = {};
    try { data = raw ? JSON.parse(raw) : {}; } catch { throw new Error(`${label} returned an invalid response.`); }
    if (response.status === 401 || response.status === 403) throw new Error('Your session is not authorised. Please sign in again.');
    if (!response.ok || data.success === false) {
        const message = data.message || data.title || `${label} failed (${response.status}).`;
        const detail = data.detail || data.errors || '';
        const extra = typeof detail === 'string' ? detail : JSON.stringify(detail);
        throw new Error(extra ? `${message} Details: ${extra}` : `${message} (HTTP ${response.status}).`);
    }
    return data;
}
// Store codes are kept as strings so leading zeroes are preserved.
// Accounts Payable endpoints use the first three characters as the store key.
function normalizeStoreCode(value) {
    if (value === null || value === undefined) return '';

    if (typeof value === 'object') {
        value = value.storeCode ?? value.store_code ?? value.code ?? value.Code ?? value.id ?? '';
    }

    return String(value).trim().slice(0, 3).toUpperCase();
}

function getSelectedStoreCode() {
    const select = $('storeFilter');
    return select ? normalizeStoreCode(select.value) : '';
}

async function loadStores() {
    const select = $('storeFilter'); select.disabled = true; select.innerHTML = '<option value="">Loading stores...</option>';
    try {
        if (!hasApiAccess()) throw new Error('Authentication token not found. Please sign in again.');
        setApiStatus(`Connecting to StoresController at ${API_BASE}/stores...`);
        const response = await fetchWithTimeout(`${API_BASE}/stores`, {
            method: 'GET',
            headers: apiHeaders(),
            cache: 'no-store',
            credentials: 'same-origin'
        }, 12000);
        const result = await parseResponse(response, 'StoresController API');
        // StoresController returns: { success: true, data: [{ Code, Alias, Description, DisplayName }] }
        const stores = Array.isArray(result.data) ? result.data
            : Array.isArray(result) ? result
                : Array.isArray(result.stores) ? result.stores
                    : Array.isArray(result.items) ? result.items : [];
        select.innerHTML = '';
        stores.forEach(s => {
            const fullStoreCode = String(s.code ?? s.Code ?? '').trim();
            const storeCode = normalizeStoreCode(fullStoreCode);
            const alias = String(s.alias ?? s.Alias ?? '').trim();
            const description = String(s.description ?? s.Description ?? '').trim();
            const name = String(s.displayName ?? s.DisplayName ?? (alias || description || fullStoreCode)).trim();
            if (storeCode.length !== 3) return;

            const o = document.createElement('option');
            o.value = storeCode;                 // Always send first 3 characters to AccountsPayableController
            o.textContent = `${storeCode} - ${name}`;
            o.dataset.fullStoreCode = fullStoreCode;
            select.appendChild(o);
        });
        if (!select.options.length) { select.innerHTML = '<option value="">No stores available</option>'; throw new Error('No stores were returned by the Stores API.'); }
        const preferredRaw = localStorage.getItem('accountspayable_store')
            || localStorage.getItem('selected_store')
            || sessionStorage.getItem('selected_store')
            || '';
        const preferred = normalizeStoreCode(preferredRaw);
        if (preferred && [...select.options].some(o => o.value === preferred)) select.value = preferred;
        else select.selectedIndex = 0;

        const selectedStore = getSelectedStoreCode();
        localStorage.setItem('accountspayable_store', selectedStore);

        // Initial page load: fetch supplier invoices and ageing together.
        setApiStatus(`Loading supplier invoices and age analysis for store ${selectedStore}...`);
        const initialRefreshId = ++storeRefreshSequence;
        await Promise.allSettled([
            loadSupplierInvoices(selectedStore, initialRefreshId),
            loadSupplierAgeAnalysis(selectedStore, initialRefreshId),
            loadSupplierPayments(selectedStore, initialRefreshId)
        ]);
    } catch (err) {
        console.error('Accounts Payable store loading failed:', err);
        select.innerHTML = '<option value="">Unable to load stores</option>';
        setApiStatus(err.message || 'Unable to load stores.', true);
        const body = $('tableBody');
        const head = $('tableHead');
        if (head) head.innerHTML = '<tr><th>Accounts Payable</th></tr>';
        if (body) body.innerHTML = `<tr><td style="padding:24px;color:var(--erp-error-text)">Could not load stores: ${escapeHtml(err.message || 'Unknown error')}</td></tr>`;
        $('rowCount').textContent = 'Store loading failed';
    } finally { select.disabled = false; }
}
async function onStoreChanged() {
    const store = getSelectedStoreCode();
    if (!store) return;

    const refreshId = ++storeRefreshSequence;
    invoicePage = 1;
    paymentPage = 1;
    localStorage.setItem('accountspayable_store', store);

    // Cancel the visual state of the previous store before making any requests.
    selectedId = null;
    invoices = [];
    ageAnalysis = [];
    currentSummary = null;
    ageSummary = null;
    payments = [];
    loadingInvoices = true;
    loadingAgeAnalysis = true;

    const body = $('tableBody');
    const head = $('tableHead');
    if (body) body.innerHTML = '';
    if (head) head.innerHTML = '<tr><th>Accounts Payable</th></tr>';
    if ($('rowCount')) $('rowCount').textContent = 'Loading...';
    setApiStatus(`Cleared previous transactions. Loading store ${store}...`);
    render();

    // Start both endpoint requests only after the previous grid has been cleared.
    await Promise.allSettled([
        loadSupplierInvoices(store, refreshId),
        loadSupplierAgeAnalysis(store, refreshId),
        loadSupplierPayments(store, refreshId)
    ]);

    // Ignore completion from a superseded store change.
    if (refreshId !== storeRefreshSequence || store !== getSelectedStoreCode()) return;

    loadingInvoices = false;
    loadingAgeAnalysis = false;
    render();
    setApiStatus(`Accounts Payable data refreshed for store ${store}.`);
    if ($('paymentModal')?.classList.contains('show')) loadPaymentCashbookAccounts();
}

function scheduleInvoiceFilter() {
    clearTimeout(invoiceSearchTimer);
    invoiceSearchTimer = setTimeout(() => applyInvoiceFilters(), 350);
}

async function loadSupplierInvoices(requestedStore = getSelectedStoreCode(), refreshId = storeRefreshSequence) {
    const store = normalizeStoreCode(requestedStore);
    if (!store) { invoices = []; currentSummary = null; render(); setApiStatus('Select a store to load supplier invoices.', true); return; }
    if (!hasApiAccess()) { setApiStatus('Authentication token not found. Please sign in again.', true); return; }
    loadingInvoices = true; setApiStatus(`Loading supplier invoices for store ${store}...`); $('rowCount').textContent = 'Loading...';
    const requestId = ++invoiceRequestSequence;
    try {
        const qs = new URLSearchParams({
            store,
            fromDate: $('fromDate').value,
            toDate: $('toDate').value,
            page: String(invoicePage),
            pageSize: String(PAGE_SIZE),
            search: $('search').value.trim(),
            supplier: $('supplierFilter').value,
            status: $('statusFilter').value
        });
        const response = await fetchWithTimeout(`${API_BASE}/accountspayable/supplier-invoices?${qs}`, { method: 'GET', headers: apiHeaders(), cache: 'no-store', credentials: 'same-origin' }, 20000);
        const result = await parseResponse(response, 'Supplier invoices API');
        if (requestId !== invoiceRequestSequence || refreshId !== storeRefreshSequence || store !== getSelectedStoreCode()) return;
        const data = Array.isArray(result) ? result : Array.isArray(result.data) ? result.data : Array.isArray(result.invoices) ? result.invoices : Array.isArray(result.items) ? result.items : [];
        availableSuppliers = Array.isArray(result.suppliers) ? result.suppliers.map(x => ({
            code: String(x.supplierCode ?? x.code ?? ''),
            name: String(x.supplierName ?? x.name ?? '')
        })).filter(x => x.name) : [];
        invoiceTotalCount = Number(result.totalCount ?? result.count ?? data.length) || 0;
        invoiceTotalPages = Math.max(1, Number(result.totalPages) || Math.ceil(invoiceTotalCount / PAGE_SIZE));
        invoicePage = Math.min(invoicePage, invoiceTotalPages);
        invoices = data.map((x, i) => {
            const amount = Number(x.invoiceAmount ?? x.invoice_amount ?? 0) || 0, paid = Number(x.amountPaid ?? x.admount_paid ?? x.paid ?? 0) || 0;
            return {
                id: x.id ?? x.ID ?? `${x.supplierCode ?? x.supplier_code}-${x.invoiceNumber ?? x.invoice_number}-${i}`,
                supplier: String(x.supplierName ?? x.supplier_name ?? ''), code: String(x.supplierCode ?? x.supplier_code ?? ''),
                invoice: String(x.invoiceNumber ?? x.invoice_number ?? ''), reference: String(x.reference ?? ''),
                date: String(x.invoiceDate ?? x.invoice_date ?? '').slice(0, 10), due: String(x.dueDate ?? x.due_date ?? '').slice(0, 10),
                amount, paid, outstanding: Number(x.outstanding ?? Math.max(0, amount - paid)) || 0, status: String(x.status || '')
            };
        });
        currentSummary = result.summary || null; payments = []; selectedId = null; populateSuppliers(); render();
        setApiStatus(`${invoices.length} supplier invoice(s) loaded for store ${store}.`);
    } catch (err) {
        if (requestId !== invoiceRequestSequence) return;
        console.error('Supplier invoices API failed:', err); invoices = []; currentSummary = null; populateSuppliers(); render();
        setApiStatus(err.message || 'Unable to load supplier invoices.', true);
        $('tableBody').innerHTML = `<tr><td colspan="10" style="text-align:center;padding:28px;color:var(--erp-error-text)">${escapeHtml(err.message || 'Unable to load supplier invoices.')}</td></tr>`;
    } finally {
        if (requestId === invoiceRequestSequence) {
            loadingInvoices = false;
            render();
        }
    }
}

async function loadSupplierAgeAnalysis(requestedStore = getSelectedStoreCode(), refreshId = storeRefreshSequence) {
    const store = normalizeStoreCode(requestedStore);
    if (!store) {
        ageAnalysis = [];
        ageSummary = null;
        render();
        setApiStatus('Select a store to load supplier age analysis.', true);
        return;
    }
    if (!hasApiAccess()) {
        setApiStatus('Authentication token not found. Please sign in again.', true);
        return;
    }

    loadingAgeAnalysis = true;
    setApiStatus(`Loading supplier age analysis for store ${store}...`);
    $('rowCount').textContent = 'Loading age analysis...';

    try {
        const qs = new URLSearchParams({ store });
        showPageLoading('Loading supplier age analysis...');
        let response;
        try {
            response = await window.backOfficeFetch(
                `${API_BASE}/accountspayable/supplier-age-analysis?${qs}`,
                {
                    method: 'GET',
                    headers: apiHeaders(),
                    cache: 'no-store',
                    credentials: 'same-origin'
                }
            );
        } finally {
            hidePageLoading();
        }

        const result = await parseResponse(response, 'Supplier age analysis API');
        if (refreshId !== storeRefreshSequence || store !== getSelectedStoreCode()) return;
        const data = Array.isArray(result)
            ? result
            : Array.isArray(result.data) ? result.data
                : Array.isArray(result.items) ? result.items
                    : [];

        ageAnalysis = data.map(x => ({
            code: String(x.supplierCode ?? x.supplier_code ?? ''),
            supplier: String(x.supplierName ?? x.supplier_name ?? ''),
            current: Number(x.current ?? x.currentAmount ?? x.current_amount ?? 0) || 0,
            days30: Number(x.days30 ?? x.Days30 ?? 0) || 0,
            days60: Number(x.days60 ?? x.Days60 ?? 0) || 0,
            days90: Number(x.days90 ?? x.Days90 ?? 0) || 0,
            days90Plus: Number(x.days90Plus ?? x.Days90Plus ?? 0) || 0,
            total: Number(x.totalOutstanding ?? x.total_outstanding ?? 0) || 0
        }));

        ageSummary = result.summary || null;
        render();
        setApiStatus(`${ageAnalysis.length} supplier age-analysis record(s) loaded for store ${store}.`);
    } catch (err) {
        console.error('Supplier age analysis API failed:', err);
        ageAnalysis = [];
        ageSummary = null;
        render();
        setApiStatus(err.message || 'Unable to load supplier age analysis.', true);
        alert(`Unable to load supplier age analysis:\n${err.message}`);
    } finally {
        loadingAgeAnalysis = false;
        render();
    }
}

async function loadSupplierPayments(requestedStore = getSelectedStoreCode(), refreshId = storeRefreshSequence) {
    const store = normalizeStoreCode(requestedStore);
    if (!store) return;

    loadingPayments = true;
    if (view === 'payments') render();

    try {
        const qs = new URLSearchParams({
            store,
            fromDate: $('fromDate').value,
            toDate: $('toDate').value,
            page: String(paymentPage),
            pageSize: String(PAGE_SIZE)
        });
        const response = await fetchWithTimeout(
            `${API_BASE}/accountspayable/supplier-payments?${qs}`,
            {
                method: 'GET',
                headers: apiHeaders(),
                cache: 'no-store',
                credentials: 'same-origin'
            },
            15000
        );

        const result = await parseResponse(response, 'Supplier payments API');
        if (refreshId !== storeRefreshSequence || store !== getSelectedStoreCode()) return;
        paymentTotalCount = Number(result.totalCount ?? result.count ?? 0) || 0;
        paymentTotalPages = Math.max(1, Number(result.totalPages) || Math.ceil(paymentTotalCount / PAGE_SIZE));
        paymentPage = Math.min(paymentPage, paymentTotalPages);

        const data = Array.isArray(result.data) ? result.data
            : Array.isArray(result) ? result
                : Array.isArray(result.items) ? result.items : [];

        payments = data.map(x => ({
            paymentDay: String(x.paymentDay ?? x.paymentday ?? x.PaymentDay ?? ''),
            supplier: String(x.supplier ?? x.Supplier ?? ''),
            reference: String(x.reference ?? x.Reference ?? ''),
            invoiceNumber: String(x.invoiceNumber ?? x.InvoiceNumber ?? ''),
            amountPaid: Number(x.amountPaid ?? x.AmountPaid ?? 0) || 0
        }));

        paymentSummary = result.summary || {
            totalAmountPaid: payments.reduce((sum, x) => sum + x.amountPaid, 0)
        };
        setApiStatus(`${payments.length} supplier payment record(s) loaded for store ${store}.`);
    } catch (err) {
        if (refreshId !== storeRefreshSequence || store !== getSelectedStoreCode()) return;
        console.error('Supplier payments API failed:', err);
        payments = [];
        paymentSummary = null;
        setApiStatus(err.message || 'Unable to load supplier payments.', true);
    } finally {
        if (refreshId === storeRefreshSequence && store === getSelectedStoreCode()) {
            loadingPayments = false;
            if (view === 'payments') render();
        }
    }
}

function statusOf(x) { if (x.status) return x.status; if (remaining(x) <= 0) return 'Paid'; if (x.due && new Date(x.due + 'T23:59:59') < new Date()) return 'Overdue'; return 'Open'; }
function remaining(x) { return Math.max(0, Number(x.outstanding ?? (x.amount - x.paid)) || 0); }
function escapeHtml(s) { return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
function populateSuppliers() { const s = $('supplierFilter'), v = s.value, names = [...new Set((availableSuppliers.length ? availableSuppliers.map(x => x.name) : invoices.map(x => x.supplier)).filter(Boolean))].sort(); s.innerHTML = '<option value="">All Suppliers</option>' + names.map(n => `<option value="${escapeHtml(n)}">${escapeHtml(n)}</option>`).join(''); if (v && !names.includes(v)) s.insertAdjacentHTML('beforeend', `<option value="${escapeHtml(v)}">${escapeHtml(v)}</option>`); if (v) s.value = v; }
function filtered() { return invoices; }
function updateKpis() {
    const open = invoices.filter(x => remaining(x) > 0);
    const outstanding = currentSummary?.totalOutstanding ?? open.reduce((a, x) => a + remaining(x), 0);
    const overdue = currentSummary?.overdueAmount ?? open.filter(x => statusOf(x) === 'Overdue').reduce((a, x) => a + remaining(x), 0);
    const due = currentSummary?.dueThisMonth ?? open.filter(x => { if (!x.due) return false; const d = new Date(x.due + 'T00:00:00'); return d.getMonth() === today.getMonth() && d.getFullYear() === today.getFullYear(); }).reduce((a, x) => a + remaining(x), 0);
    $('kpiOutstanding').textContent = currency(outstanding); $('kpiOverdue').textContent = currency(overdue); $('kpiDue').textContent = currency(due);
    $('kpiSuppliers').textContent = currentSummary?.suppliersWithBalances ?? new Set(open.map(x => x.code)).size;
}
function render() {
    updateKpis();
    const body = $('tableBody');
    const head = $('tableHead');
    if (!body || !head) return;
    body.innerHTML = '';
    const rows = filtered();
    $('paginationBar').style.display = (view === 'all' || view === 'payments') ? 'flex' : 'none';

    if (view === 'payments') {
        head.innerHTML = '<tr><th>Payment Date</th><th>Supplier Code</th><th>Reference</th><th>Invoice Number</th><th class="right">Amount Paid</th></tr>';

        if (loadingPayments) {
            body.innerHTML = '<tr><td colspan="5" style="text-align:center;padding:28px;color:var(--erp-muted)">Loading supplier payments...</td></tr>';
            $('rowCount').textContent = 'Loading payments...';
            return;
        }

        if (!payments.length) {
            body.innerHTML = '<tr><td colspan="5" style="text-align:center;padding:28px;color:var(--erp-muted)">No supplier payment records found for this period.</td></tr>';
            $('rowCount').textContent = '0 payment records in selected period';
            $('pageInfo').textContent = `Page ${paymentPage} of ${paymentTotalPages} · Showing 0 of ${paymentTotalCount}`;
            $('prevPageBtn').disabled = paymentPage <= 1;
            $('nextPageBtn').disabled = paymentPage >= paymentTotalPages;
            return;
        }

        payments.forEach(x => {
            const tr = document.createElement('tr');
            tr.innerHTML = `<td>${escapeHtml(x.paymentDay)}</td>
                                    <td>${escapeHtml(x.supplier)}</td>
                                    <td>${escapeHtml(x.reference)}</td>
                                    <td>${escapeHtml(x.invoiceNumber)}</td>
                                    <td class="right"><b>${currency(x.amountPaid)}</b></td>`;
            body.appendChild(tr);
        });

        const total = Number(paymentSummary?.totalAmountPaid
            ?? payments.reduce((sum, x) => sum + x.amountPaid, 0)) || 0;
        const totalRow = document.createElement('tr');
        totalRow.style.fontWeight = '800';
        totalRow.style.background = 'var(--erp-surface-raised)';
        totalRow.innerHTML = `<td colspan="4">TOTAL PAYMENTS</td><td class="right">${currency(total)}</td>`;
        body.appendChild(totalRow);

        $('rowCount').textContent = `${paymentTotalCount} payment record(s) in selected period`;
        $('pageInfo').textContent = `Page ${paymentPage} of ${paymentTotalPages} · Showing ${payments.length} of ${paymentTotalCount}`;
        $('prevPageBtn').disabled = paymentPage <= 1;
        $('nextPageBtn').disabled = paymentPage >= paymentTotalPages;
        return;
    }

    if (view === 'ageing') {
        head.innerHTML = '<tr><th>Supplier</th><th>Supplier Code</th><th class="right">Current</th><th class="right">1–30 Days</th><th class="right">31–60 Days</th><th class="right">61–90 Days</th><th class="right">90+ Days</th><th class="right">Total Outstanding</th></tr>';
        if (loadingAgeAnalysis) {
            body.innerHTML = '<tr><td colspan="8" style="text-align:center;padding:28px;color:var(--erp-muted)">Loading supplier age analysis...</td></tr>';
            $('rowCount').textContent = 'Loading...';
            return;
        }
        if (!ageAnalysis.length) {
            body.innerHTML = '<tr><td colspan="8" style="text-align:center;padding:28px;color:var(--erp-muted)">No outstanding supplier balances found for this store.</td></tr>';
            $('rowCount').textContent = '0 suppliers';
            return;
        }
        ageAnalysis.forEach(x => {
            const tr = document.createElement('tr');
            tr.innerHTML = `<td>${escapeHtml(x.supplier)}</td><td>${escapeHtml(x.code)}</td>
                                    <td class="right">${currency(x.current)}</td><td class="right">${currency(x.days30)}</td>
                                    <td class="right">${currency(x.days60)}</td><td class="right">${currency(x.days90)}</td>
                                    <td class="right">${currency(x.days90Plus)}</td><td class="right"><b>${currency(x.total)}</b></td>`;
            body.appendChild(tr);
        });
        const summary = ageSummary || {};
        const total = {
            current: Number(summary.current ?? ageAnalysis.reduce((a, x) => a + x.current, 0)) || 0,
            days30: Number(summary.days30 ?? ageAnalysis.reduce((a, x) => a + x.days30, 0)) || 0,
            days60: Number(summary.days60 ?? ageAnalysis.reduce((a, x) => a + x.days60, 0)) || 0,
            days90: Number(summary.days90 ?? ageAnalysis.reduce((a, x) => a + x.days90, 0)) || 0,
            days90Plus: Number(summary.days90Plus ?? ageAnalysis.reduce((a, x) => a + x.days90Plus, 0)) || 0,
            outstanding: Number(summary.totalOutstanding ?? ageAnalysis.reduce((a, x) => a + x.total, 0)) || 0
        };
        const totalRow = document.createElement('tr');
        totalRow.style.fontWeight = '800';
        totalRow.style.background = 'var(--erp-surface-raised)';
        totalRow.innerHTML = `<td colspan="2">TOTAL</td><td class="right">${currency(total.current)}</td>
                                <td class="right">${currency(total.days30)}</td><td class="right">${currency(total.days60)}</td>
                                <td class="right">${currency(total.days90)}</td><td class="right">${currency(total.days90Plus)}</td>
                                <td class="right">${currency(total.outstanding)}</td>`;
        body.appendChild(totalRow);
        $('rowCount').textContent = `${ageAnalysis.length} suppliers`;
        return;
    }

    head.innerHTML = '<tr><th>Supplier</th><th>Supplier Code</th><th>Invoice Number</th><th>Reference / GRV</th><th>Invoice Date</th><th>Due Date</th><th class="right">Invoice Amount</th><th class="right">Paid</th><th class="right">Outstanding</th><th>Status</th></tr>';
    if (loadingInvoices) {
        body.innerHTML = '<tr><td colspan="10" style="text-align:center;padding:28px;color:var(--erp-muted)">Loading supplier invoices...</td></tr>';
        $('rowCount').textContent = 'Loading...';
        return;
    }
    if (!rows.length) {
        body.innerHTML = '<tr><td colspan="10" style="text-align:center;padding:28px;color:var(--erp-muted)">No supplier invoices found for the selected store and filters.</td></tr>';
    } else {
        rows.forEach(x => {
            const tr = document.createElement('tr');
            if (String(x.id) === String(selectedId)) tr.classList.add('selected');
            const st = statusOf(x);
            tr.innerHTML = `<td>${escapeHtml(x.supplier)}</td><td>${escapeHtml(x.code)}</td><td>${escapeHtml(x.invoice)}</td>
                                    <td>${escapeHtml(x.reference)}</td><td>${escapeHtml(x.date)}</td><td>${escapeHtml(x.due)}</td>
                                    <td class="right">${currency(x.amount)}</td><td class="right">${currency(x.paid)}</td>
                                    <td class="right"><b>${currency(remaining(x))}</b></td><td><span class="status ${st.toLowerCase()}">${escapeHtml(st)}</span></td>`;
            tr.onclick = () => { selectedId = x.id; render(); };
            body.appendChild(tr);
        });
    }
    $('rowCount').textContent = `${invoiceTotalCount} invoice(s) in selected period`;
    $('pageInfo').textContent = `Page ${invoicePage} of ${invoiceTotalPages} · Showing ${rows.length} of ${invoiceTotalCount}`;
    $('prevPageBtn').disabled = invoicePage <= 1;
    $('nextPageBtn').disabled = invoicePage >= invoiceTotalPages;
}

async function setView(v, btn) {
    view = v;
    document.querySelectorAll('.tab').forEach(x => x.classList.toggle('active', x === btn));
    if (view === 'ageing') {
        await loadSupplierAgeAnalysis();
        return;
    }
    if (view === 'payments') {
        paymentPage = 1;
        await loadSupplierPayments();
        return;
    }
    render();
}

function resetFilters() { $('search').value = ''; $('supplierFilter').value = ''; $('statusFilter').value = ''; setDefaultMonthDates(); invoicePage = 1; paymentPage = 1; applyInvoiceFilters(); }
function openInvoice() {
    const todayValue = new Date().toISOString().slice(0, 10);
    $('newSupplierCode').value = '';
    $('newSupplier').value = '';
    $('newInvoice').value = '';
    $('newReference').value = '';
    $('newInvoiceDate').value = todayValue;
    const due = new Date();
    due.setDate(due.getDate() + 30);
    $('newDueDate').value = due.toISOString().slice(0, 10);
    $('newAmount').value = '';
    $('newPaid').value = '0.00';
    $('invoiceFormStatus').textContent = '';
    updateInvoiceOutstanding();
    $('invoiceModal').classList.add('show');
    setTimeout(() => $('supplierLookupBtn').focus(), 0);
}
function closeModal() { $('invoiceModal').classList.remove('show'); }
function updateInvoiceOutstanding() {
    const amount = Number($('newAmount').value) || 0;
    const paid = Number($('newPaid').value) || 0;
    $('newOutstanding').textContent = currency(Math.max(0, amount - paid));
}
function lookupInvoiceSupplier() { openSupplierLookup('invoice'); }
function openSupplierLookup(context) {
    supplierLookupContext = context || 'invoice';
    if (!getSelectedStoreCode()) {
        if (supplierLookupContext === 'payment') $('paymentFormStatus').textContent = 'Please select a store before choosing a supplier.';
        else $('invoiceFormStatus').textContent = 'Please select a store before choosing a supplier.';
        return;
    }
    // Pass the exact store currently selected in Accounts Payable.
    const selectedStore = getSelectedStoreCode();
    const frame = $('supplierLookupFrame');
    frame.dataset.storeCode = selectedStore;
    frame.dataset.apiBase = API_BASE;
    frame.srcdoc = new TextDecoder().decode(Uint8Array.from(atob('PCFET0NUWVBFIGh0bWw+CjxodG1sIGxhbmc9ImVuIj4KPGhlYWQ+CiAgICA8bWV0YSBjaGFyc2V0PSJVVEYtOCI+CiAgICA8bWV0YSBuYW1lPSJ2aWV3cG9ydCIgY29udGVudD0id2lkdGg9ZGV2aWNlLXdpZHRoLCBpbml0aWFsLXNjYWxlPTEuMCI+CiAgICA8dGl0bGU+U3VwcGxpZXIgTGlzdGluZzwvdGl0bGU+CgogICAgPHN0eWxlPgogICAgICAgIDpyb290IHsKICAgICAgICAgICAgLS1uYXZ5OiAjMTcyYjRkOwogICAgICAgICAgICAtLW5hdnktbGlnaHQ6ICMyNDNkNjM7CiAgICAgICAgICAgIC0tZ29sZDogI2M5OTUzNTsKICAgICAgICAgICAgLS1wYWdlOiAjZjJmNWY5OwogICAgICAgICAgICAtLXN1cmZhY2U6ICNmZmZmZmY7CiAgICAgICAgICAgIC0tbGluZTogI2UyZThmMDsKICAgICAgICAgICAgLS1tdXRlZDogIzcxODA5NjsKICAgICAgICAgICAgLS10ZXh0OiAjMzM0MTU1OwogICAgICAgICAgICAtLXNlbGVjdGVkOiAjZThlZWY3OwogICAgICAgICAgICAtLXNlbGVjdGVkLWJvcmRlcjogI2M3ZDRlNjsKICAgICAgICAgICAgLS1kYW5nZXI6ICNjNzQ3NTU7CiAgICAgICAgfQoKICAgICAgICAqIHsKICAgICAgICAgICAgYm94LXNpemluZzogYm9yZGVyLWJveDsKICAgICAgICB9CgogICAgICAgIGh0bWwsCiAgICAgICAgYm9keSB7CiAgICAgICAgICAgIHdpZHRoOiAxMDAlOwogICAgICAgICAgICBoZWlnaHQ6IDEwMCU7CiAgICAgICAgICAgIG1pbi1oZWlnaHQ6IDA7CiAgICAgICAgICAgIG1hcmdpbjogMDsKICAgICAgICB9CgogICAgICAgIGJvZHkgewogICAgICAgICAgICBwYWRkaW5nOiA4cHg7CiAgICAgICAgICAgIG92ZXJmbG93OiBoaWRkZW47CiAgICAgICAgICAgIGJhY2tncm91bmQ6IHZhcigtLXBhZ2UpOwogICAgICAgICAgICBjb2xvcjogIzFlMjkzYjsKICAgICAgICAgICAgZm9udDogMTJweCAiU2Vnb2UgVUkiLCBBcmlhbCwgc2Fucy1zZXJpZjsKICAgICAgICB9CgogICAgICAgIGJ1dHRvbiwKICAgICAgICBpbnB1dCB7CiAgICAgICAgICAgIGZvbnQ6IGluaGVyaXQ7CiAgICAgICAgfQoKICAgICAgICAubG9va3VwLXdpbmRvdyB7CiAgICAgICAgICAgIGRpc3BsYXk6IGZsZXg7CiAgICAgICAgICAgIGZsZXgtZGlyZWN0aW9uOiBjb2x1bW47CiAgICAgICAgICAgIHdpZHRoOiAxMDAlOwogICAgICAgICAgICBoZWlnaHQ6IDEwMCU7CiAgICAgICAgICAgIG1pbi1oZWlnaHQ6IDA7CiAgICAgICAgICAgIG92ZXJmbG93OiBoaWRkZW47CiAgICAgICAgICAgIGJhY2tncm91bmQ6IHZhcigtLXN1cmZhY2UpOwogICAgICAgICAgICBib3JkZXI6IDFweCBzb2xpZCB2YXIoLS1saW5lKTsKICAgICAgICAgICAgYm9yZGVyLXJhZGl1czogOHB4OwogICAgICAgICAgICBib3gtc2hhZG93OiAwIDRweCAxNHB4IHJnYmEoMjMsIDQzLCA3NywgLjA4KTsKICAgICAgICB9CgogICAgICAgIC8qIEhlYWRlciAqLwogICAgICAgIC50aXRsZWJhciB7CiAgICAgICAgICAgIGRpc3BsYXk6IGZsZXg7CiAgICAgICAgICAgIGZsZXg6IDAgMCA0MHB4OwogICAgICAgICAgICBhbGlnbi1pdGVtczogY2VudGVyOwogICAgICAgICAgICBnYXA6IDlweDsKICAgICAgICAgICAgaGVpZ2h0OiA0MHB4OwogICAgICAgICAgICBwYWRkaW5nOiAwIDEycHg7CiAgICAgICAgICAgIGJhY2tncm91bmQ6ICNmZmY7CiAgICAgICAgICAgIGJvcmRlci1ib3R0b206IDFweCBzb2xpZCB2YXIoLS1saW5lKTsKICAgICAgICAgICAgYm94LXNoYWRvdzogaW5zZXQgMCAzcHggMCB2YXIoLS1nb2xkKTsKICAgICAgICB9CgogICAgICAgIC50aXRsZS1pY29uIHsKICAgICAgICAgICAgZGlzcGxheTogZ3JpZDsKICAgICAgICAgICAgZmxleDogMCAwIDI2cHg7CiAgICAgICAgICAgIHBsYWNlLWl0ZW1zOiBjZW50ZXI7CiAgICAgICAgICAgIHdpZHRoOiAyNnB4OwogICAgICAgICAgICBoZWlnaHQ6IDI2cHg7CiAgICAgICAgICAgIGJvcmRlci1yYWRpdXM6IDZweDsKICAgICAgICAgICAgYmFja2dyb3VuZDogI2Y3ZjFlNTsKICAgICAgICAgICAgY29sb3I6ICM5YTZiMWU7CiAgICAgICAgICAgIGZvbnQtc2l6ZTogMTVweDsKICAgICAgICB9CgogICAgICAgIC50aXRsZS1jb3B5IHsKICAgICAgICAgICAgZmxleDogMTsKICAgICAgICAgICAgbWluLXdpZHRoOiAwOwogICAgICAgIH0KCiAgICAgICAgICAgIC50aXRsZS1jb3B5IHN0cm9uZyB7CiAgICAgICAgICAgICAgICBkaXNwbGF5OiBibG9jazsKICAgICAgICAgICAgICAgIGNvbG9yOiB2YXIoLS1uYXZ5KTsKICAgICAgICAgICAgICAgIGZvbnQtc2l6ZTogMTNweDsKICAgICAgICAgICAgICAgIGZvbnQtd2VpZ2h0OiA3MDA7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIC50aXRsZS1jb3B5IHNtYWxsIHsKICAgICAgICAgICAgICAgIGRpc3BsYXk6IGJsb2NrOwogICAgICAgICAgICAgICAgbWFyZ2luLXRvcDogMXB4OwogICAgICAgICAgICAgICAgY29sb3I6IHZhcigtLW11dGVkKTsKICAgICAgICAgICAgICAgIGZvbnQtc2l6ZTogOXB4OwogICAgICAgICAgICAgICAgbGV0dGVyLXNwYWNpbmc6IC41NXB4OwogICAgICAgICAgICB9CgogICAgICAgIC5jbG9zZSB7CiAgICAgICAgICAgIGRpc3BsYXk6IGdyaWQ7CiAgICAgICAgICAgIGZsZXg6IDAgMCAyN3B4OwogICAgICAgICAgICBwbGFjZS1pdGVtczogY2VudGVyOwogICAgICAgICAgICB3aWR0aDogMjdweDsKICAgICAgICAgICAgaGVpZ2h0OiAyN3B4OwogICAgICAgICAgICBwYWRkaW5nOiAwOwogICAgICAgICAgICBib3JkZXI6IDFweCBzb2xpZCB2YXIoLS1saW5lKTsKICAgICAgICAgICAgYm9yZGVyLXJhZGl1czogNnB4OwogICAgICAgICAgICBiYWNrZ3JvdW5kOiAjZmZmOwogICAgICAgICAgICBjb2xvcjogIzUyNjI3YTsKICAgICAgICAgICAgZm9udC1zaXplOiAxN3B4OwogICAgICAgICAgICBjdXJzb3I6IHBvaW50ZXI7CiAgICAgICAgfQoKICAgICAgICAgICAgLmNsb3NlOmhvdmVyIHsKICAgICAgICAgICAgICAgIGJvcmRlci1jb2xvcjogI2YwY2JkMDsKICAgICAgICAgICAgICAgIGJhY2tncm91bmQ6ICNmZmYxZjI7CiAgICAgICAgICAgICAgICBjb2xvcjogdmFyKC0tZGFuZ2VyKTsKICAgICAgICAgICAgfQoKICAgICAgICAvKiBNYWluIGNvbnRlbnQgKi8KICAgICAgICAuY29udGVudCB7CiAgICAgICAgICAgIGRpc3BsYXk6IGZsZXg7CiAgICAgICAgICAgIGZsZXg6IDE7CiAgICAgICAgICAgIGZsZXgtZGlyZWN0aW9uOiBjb2x1bW47CiAgICAgICAgICAgIGdhcDogOHB4OwogICAgICAgICAgICBtaW4taGVpZ2h0OiAwOwogICAgICAgICAgICBwYWRkaW5nOiAxMHB4OwogICAgICAgICAgICBiYWNrZ3JvdW5kOiAjZjhmYWZjOwogICAgICAgIH0KCiAgICAgICAgLnRvb2xiYXIgewogICAgICAgICAgICBkaXNwbGF5OiBmbGV4OwogICAgICAgICAgICBmbGV4OiAwIDAgYXV0bzsKICAgICAgICAgICAgYWxpZ24taXRlbXM6IGNlbnRlcjsKICAgICAgICAgICAgZ2FwOiA4cHg7CiAgICAgICAgICAgIG1pbi13aWR0aDogMDsKICAgICAgICB9CgogICAgICAgIC5zZWFyY2gtd3JhcCB7CiAgICAgICAgICAgIHBvc2l0aW9uOiByZWxhdGl2ZTsKICAgICAgICAgICAgZmxleDogMTsKICAgICAgICAgICAgbWluLXdpZHRoOiAxNjBweDsKICAgICAgICB9CgogICAgICAgICAgICAuc2VhcmNoLXdyYXAgaW5wdXQgewogICAgICAgICAgICAgICAgZGlzcGxheTogYmxvY2s7CiAgICAgICAgICAgICAgICB3aWR0aDogMTAwJTsKICAgICAgICAgICAgICAgIGhlaWdodDogMzJweDsKICAgICAgICAgICAgICAgIHBhZGRpbmc6IDZweCAzNHB4IDZweCAxMHB4OwogICAgICAgICAgICAgICAgb3V0bGluZTogbm9uZTsKICAgICAgICAgICAgICAgIGJvcmRlcjogMXB4IHNvbGlkICNjYmQ1ZTE7CiAgICAgICAgICAgICAgICBib3JkZXItcmFkaXVzOiA2cHg7CiAgICAgICAgICAgICAgICBiYWNrZ3JvdW5kOiAjZmZmOwogICAgICAgICAgICAgICAgY29sb3I6ICMyNDMzNGM7CiAgICAgICAgICAgICAgICBmb250OiAxMnB4ICJTZWdvZSBVSSIsIEFyaWFsLCBzYW5zLXNlcmlmOwogICAgICAgICAgICB9CgogICAgICAgICAgICAgICAgLnNlYXJjaC13cmFwIGlucHV0OmZvY3VzIHsKICAgICAgICAgICAgICAgICAgICBib3JkZXItY29sb3I6IHZhcigtLWdvbGQpOwogICAgICAgICAgICAgICAgICAgIGJveC1zaGFkb3c6IDAgMCAwIDJweCByZ2JhKDIwMSwgMTQ5LCA1MywgLjE0KTsKICAgICAgICAgICAgICAgIH0KCiAgICAgICAgICAgIC5zZWFyY2gtd3JhcCBzdmcgewogICAgICAgICAgICAgICAgcG9zaXRpb246IGFic29sdXRlOwogICAgICAgICAgICAgICAgdG9wOiA4cHg7CiAgICAgICAgICAgICAgICByaWdodDogMTBweDsKICAgICAgICAgICAgICAgIHdpZHRoOiAxNXB4OwogICAgICAgICAgICAgICAgaGVpZ2h0OiAxNXB4OwogICAgICAgICAgICAgICAgY29sb3I6ICM3NTgxOTg7CiAgICAgICAgICAgICAgICBwb2ludGVyLWV2ZW50czogbm9uZTsKICAgICAgICAgICAgfQoKICAgICAgICAuY291bnQgewogICAgICAgICAgICBmbGV4OiAwIDAgYXV0bzsKICAgICAgICAgICAgY29sb3I6IHZhcigtLW11dGVkKTsKICAgICAgICAgICAgZm9udC1zaXplOiAxMXB4OwogICAgICAgICAgICB3aGl0ZS1zcGFjZTogbm93cmFwOwogICAgICAgIH0KCiAgICAgICAgLyogU3VwcGxpZXIgdGFibGUgKi8KICAgICAgICAudGFibGUtd3JhcCB7CiAgICAgICAgICAgIGZsZXg6IDE7CiAgICAgICAgICAgIG1pbi1oZWlnaHQ6IDEwMHB4OwogICAgICAgICAgICBvdmVyZmxvdzogYXV0bzsKICAgICAgICAgICAgYm9yZGVyOiAxcHggc29saWQgdmFyKC0tbGluZSk7CiAgICAgICAgICAgIGJvcmRlci1yYWRpdXM6IDdweDsKICAgICAgICAgICAgYmFja2dyb3VuZDogI2ZmZjsKICAgICAgICAgICAgc2Nyb2xsYmFyLWd1dHRlcjogc3RhYmxlOwogICAgICAgIH0KCiAgICAgICAgdGFibGUgewogICAgICAgICAgICB3aWR0aDogMTAwJTsKICAgICAgICAgICAgbWluLXdpZHRoOiA2NTBweDsKICAgICAgICAgICAgYm9yZGVyLWNvbGxhcHNlOiBjb2xsYXBzZTsKICAgICAgICAgICAgZm9udC1zaXplOiAxMS41cHg7CiAgICAgICAgfQoKICAgICAgICB0aGVhZCB0aCB7CiAgICAgICAgICAgIHBvc2l0aW9uOiBzdGlja3k7CiAgICAgICAgICAgIHotaW5kZXg6IDI7CiAgICAgICAgICAgIHRvcDogMDsKICAgICAgICAgICAgcGFkZGluZzogOHB4IDlweDsKICAgICAgICAgICAgYm9yZGVyLXJpZ2h0OiAxcHggc29saWQgI2UxZTdlZjsKICAgICAgICAgICAgYm9yZGVyLWJvdHRvbTogMXB4IHNvbGlkICNkY2UzZWM7CiAgICAgICAgICAgIGJhY2tncm91bmQ6ICNlZGYxZjY7CiAgICAgICAgICAgIGNvbG9yOiB2YXIoLS1uYXZ5KTsKICAgICAgICAgICAgZm9udC1zaXplOiAxMXB4OwogICAgICAgICAgICBmb250LXdlaWdodDogNzAwOwogICAgICAgICAgICB0ZXh0LWFsaWduOiBsZWZ0OwogICAgICAgICAgICB3aGl0ZS1zcGFjZTogbm93cmFwOwogICAgICAgIH0KCiAgICAgICAgICAgIHRoZWFkIHRoOmxhc3QtY2hpbGQgewogICAgICAgICAgICAgICAgYm9yZGVyLXJpZ2h0OiAwOwogICAgICAgICAgICB9CgogICAgICAgIHRib2R5IHRkIHsKICAgICAgICAgICAgaGVpZ2h0OiAyOXB4OwogICAgICAgICAgICBwYWRkaW5nOiA1cHggOXB4OwogICAgICAgICAgICBib3JkZXItYm90dG9tOiAxcHggc29saWQgI2VkZjBmNDsKICAgICAgICAgICAgY29sb3I6IHZhcigtLXRleHQpOwogICAgICAgICAgICB3aGl0ZS1zcGFjZTogbm93cmFwOwogICAgICAgIH0KCiAgICAgICAgdGJvZHkgdHI6bnRoLWNoaWxkKGV2ZW4pIHsKICAgICAgICAgICAgYmFja2dyb3VuZDogI2Y4ZmFmYzsKICAgICAgICB9CgogICAgICAgIHRib2R5IHRyIHsKICAgICAgICAgICAgY3Vyc29yOiBwb2ludGVyOwogICAgICAgIH0KCiAgICAgICAgICAgIHRib2R5IHRyOmhvdmVyIHsKICAgICAgICAgICAgICAgIGJhY2tncm91bmQ6ICNmM2Y2ZmI7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIHRib2R5IHRyLnNlbGVjdGVkIHsKICAgICAgICAgICAgICAgIG91dGxpbmU6IDFweCBzb2xpZCB2YXIoLS1zZWxlY3RlZC1ib3JkZXIpOwogICAgICAgICAgICAgICAgb3V0bGluZS1vZmZzZXQ6IC0xcHg7CiAgICAgICAgICAgICAgICBiYWNrZ3JvdW5kOiB2YXIoLS1zZWxlY3RlZCk7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgICAgICB0Ym9keSB0ci5zZWxlY3RlZCB0ZCB7CiAgICAgICAgICAgICAgICAgICAgY29sb3I6IHZhcigtLW5hdnkpOwogICAgICAgICAgICAgICAgICAgIGZvbnQtd2VpZ2h0OiA3MDA7CiAgICAgICAgICAgICAgICB9CgogICAgICAgIC5udW1iZXItY2VsbCB7CiAgICAgICAgICAgIHRleHQtYWxpZ246IHJpZ2h0OwogICAgICAgICAgICBmb250LXZhcmlhbnQtbnVtZXJpYzogdGFidWxhci1udW1zOwogICAgICAgIH0KCiAgICAgICAgLmVtcHR5IHsKICAgICAgICAgICAgcGFkZGluZzogMjRweDsKICAgICAgICAgICAgY29sb3I6IHZhcigtLW11dGVkKTsKICAgICAgICAgICAgdGV4dC1hbGlnbjogY2VudGVyOwogICAgICAgICAgICBjdXJzb3I6IGRlZmF1bHQ7CiAgICAgICAgfQoKICAgICAgICAvKiBGb290ZXIgYW5kIHBhZ2luYXRpb24gKi8KICAgICAgICAuZm9vdGVyIHsKICAgICAgICAgICAgZGlzcGxheTogZmxleDsKICAgICAgICAgICAgZmxleDogMCAwIGF1dG87CiAgICAgICAgICAgIGFsaWduLWl0ZW1zOiBjZW50ZXI7CiAgICAgICAgICAgIGdhcDogN3B4OwogICAgICAgICAgICBtaW4taGVpZ2h0OiAzM3B4OwogICAgICAgICAgICBwYWRkaW5nLXRvcDogMDsKICAgICAgICB9CgogICAgICAgIC5oaW50IHsKICAgICAgICAgICAgZmxleDogMTsKICAgICAgICAgICAgbWluLXdpZHRoOiAxMjBweDsKICAgICAgICAgICAgY29sb3I6IHZhcigtLW11dGVkKTsKICAgICAgICAgICAgZm9udC1zaXplOiAxMC41cHg7CiAgICAgICAgfQoKICAgICAgICAucGFnaW5hdGlvbiB7CiAgICAgICAgICAgIGRpc3BsYXk6IGZsZXg7CiAgICAgICAgICAgIGZsZXg6IDAgMCBhdXRvOwogICAgICAgICAgICBhbGlnbi1pdGVtczogY2VudGVyOwogICAgICAgICAgICBnYXA6IDdweDsKICAgICAgICAgICAgY29sb3I6IHZhcigtLW5hdnkpOwogICAgICAgICAgICBmb250LXNpemU6IDExcHg7CiAgICAgICAgICAgIHdoaXRlLXNwYWNlOiBub3dyYXA7CiAgICAgICAgfQoKICAgICAgICAucGFnZS1idG4gewogICAgICAgICAgICBkaXNwbGF5OiBncmlkOwogICAgICAgICAgICBwbGFjZS1pdGVtczogY2VudGVyOwogICAgICAgICAgICB3aWR0aDogMjdweDsKICAgICAgICAgICAgaGVpZ2h0OiAyN3B4OwogICAgICAgICAgICBwYWRkaW5nOiAwOwogICAgICAgICAgICBib3JkZXI6IDFweCBzb2xpZCB2YXIoLS1saW5lKTsKICAgICAgICAgICAgYm9yZGVyLXJhZGl1czogNXB4OwogICAgICAgICAgICBiYWNrZ3JvdW5kOiAjZmZmOwogICAgICAgICAgICBjb2xvcjogdmFyKC0tbmF2eSk7CiAgICAgICAgICAgIGZvbnQtc2l6ZTogMThweDsKICAgICAgICAgICAgbGluZS1oZWlnaHQ6IDE7CiAgICAgICAgICAgIGN1cnNvcjogcG9pbnRlcjsKICAgICAgICB9CgogICAgICAgICAgICAucGFnZS1idG46aG92ZXI6bm90KDpkaXNhYmxlZCkgewogICAgICAgICAgICAgICAgYm9yZGVyLWNvbG9yOiAjY2JkNWUxOwogICAgICAgICAgICAgICAgYmFja2dyb3VuZDogI2VkZjFmNjsKICAgICAgICAgICAgfQoKICAgICAgICAgICAgLnBhZ2UtYnRuOmRpc2FibGVkIHsKICAgICAgICAgICAgICAgIG9wYWNpdHk6IC40OwogICAgICAgICAgICAgICAgY3Vyc29yOiBub3QtYWxsb3dlZDsKICAgICAgICAgICAgfQoKICAgICAgICAuYnRuIHsKICAgICAgICAgICAgZmxleDogMCAwIGF1dG87CiAgICAgICAgICAgIGhlaWdodDogMzFweDsKICAgICAgICAgICAgbWluLXdpZHRoOiA5NnB4OwogICAgICAgICAgICBwYWRkaW5nOiAwIDEzcHg7CiAgICAgICAgICAgIGJvcmRlcjogMXB4IHNvbGlkIHRyYW5zcGFyZW50OwogICAgICAgICAgICBib3JkZXItcmFkaXVzOiA2cHg7CiAgICAgICAgICAgIGZvbnQ6IDYwMCAxMS41cHggIlNlZ29lIFVJIiwgQXJpYWwsIHNhbnMtc2VyaWY7CiAgICAgICAgICAgIGN1cnNvcjogcG9pbnRlcjsKICAgICAgICB9CgogICAgICAgICAgICAuYnRuLnByaW1hcnkgewogICAgICAgICAgICAgICAgYm9yZGVyLWNvbG9yOiB2YXIoLS1uYXZ5LWxpZ2h0KTsKICAgICAgICAgICAgICAgIGJhY2tncm91bmQ6IHZhcigtLW5hdnktbGlnaHQpOwogICAgICAgICAgICAgICAgY29sb3I6ICNmZmY7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgICAgICAuYnRuLnByaW1hcnk6aG92ZXIgewogICAgICAgICAgICAgICAgICAgIGJhY2tncm91bmQ6ICMzMDRkNzc7CiAgICAgICAgICAgICAgICB9CgogICAgICAgICAgICAuYnRuLmNhbmNlbCB7CiAgICAgICAgICAgICAgICBib3JkZXItY29sb3I6ICNjYmQ1ZTE7CiAgICAgICAgICAgICAgICBiYWNrZ3JvdW5kOiAjZmZmOwogICAgICAgICAgICAgICAgY29sb3I6ICM1MjYyN2E7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgICAgICAuYnRuLmNhbmNlbDpob3ZlciB7CiAgICAgICAgICAgICAgICAgICAgYm9yZGVyLWNvbG9yOiAjYWViYWNhOwogICAgICAgICAgICAgICAgICAgIGJhY2tncm91bmQ6ICNmMWY1Zjk7CiAgICAgICAgICAgICAgICB9CgogICAgICAgICAgICAuYnRuOmRpc2FibGVkIHsKICAgICAgICAgICAgICAgIG9wYWNpdHk6IC41NTsKICAgICAgICAgICAgICAgIGN1cnNvcjogbm90LWFsbG93ZWQ7CiAgICAgICAgICAgIH0KCiAgICAgICAgQG1lZGlhIChtYXgtd2lkdGg6IDcwMHB4KSB7CiAgICAgICAgICAgIGJvZHkgewogICAgICAgICAgICAgICAgcGFkZGluZzogMDsKICAgICAgICAgICAgfQoKICAgICAgICAgICAgLmxvb2t1cC13aW5kb3cgewogICAgICAgICAgICAgICAgYm9yZGVyLXJhZGl1czogMDsKICAgICAgICAgICAgfQoKICAgICAgICAgICAgLmNvbnRlbnQgewogICAgICAgICAgICAgICAgcGFkZGluZzogOHB4OwogICAgICAgICAgICB9CgogICAgICAgICAgICAudG9vbGJhciB7CiAgICAgICAgICAgICAgICBmbGV4LXdyYXA6IHdyYXA7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIC5zZWFyY2gtd3JhcCB7CiAgICAgICAgICAgICAgICBmbGV4LWJhc2lzOiAxMDAlOwogICAgICAgICAgICB9CgogICAgICAgICAgICAuZm9vdGVyIHsKICAgICAgICAgICAgICAgIGZsZXgtd3JhcDogd3JhcDsKICAgICAgICAgICAgfQoKICAgICAgICAgICAgLmhpbnQgewogICAgICAgICAgICAgICAgZmxleC1iYXNpczogMTAwJTsKICAgICAgICAgICAgfQoKICAgICAgICAgICAgLnBhZ2luYXRpb24gewogICAgICAgICAgICAgICAgbWFyZ2luLXJpZ2h0OiBhdXRvOwogICAgICAgICAgICB9CgogICAgICAgICAgICAuYnRuIHsKICAgICAgICAgICAgICAgIGZsZXg6IDE7CiAgICAgICAgICAgIH0KICAgICAgICB9CiAgICA8L3N0eWxlPgo8L2hlYWQ+Cgo8Ym9keT4KICAgIDxkaXYgY2xhc3M9Imxvb2t1cC13aW5kb3ciPgoKICAgICAgICA8aGVhZGVyIGNsYXNzPSJ0aXRsZWJhciI+CiAgICAgICAgICAgIDxkaXYgY2xhc3M9InRpdGxlLWljb24iPuKZmTwvZGl2PgoKICAgICAgICAgICAgPGRpdiBjbGFzcz0idGl0bGUtY29weSI+CiAgICAgICAgICAgICAgICA8c3Ryb25nPlN1cHBsaWVyIExpc3Rpbmc8L3N0cm9uZz4KICAgICAgICAgICAgICAgIDxzbWFsbD5TRUxFQ1QgQSBTVVBQTElFUiBBQ0NPVU5UPC9zbWFsbD4KICAgICAgICAgICAgPC9kaXY+CgogICAgICAgICAgICA8YnV0dG9uIGNsYXNzPSJjbG9zZSIKICAgICAgICAgICAgICAgICAgICB0eXBlPSJidXR0b24iCiAgICAgICAgICAgICAgICAgICAgdGl0bGU9IkNsb3NlIgogICAgICAgICAgICAgICAgICAgIGFyaWEtbGFiZWw9IkNsb3NlIgogICAgICAgICAgICAgICAgICAgIG9uY2xpY2s9ImNsb3NlTG9va3VwKCkiPgogICAgICAgICAgICAgICAgw5cKICAgICAgICAgICAgPC9idXR0b24+CiAgICAgICAgPC9oZWFkZXI+CgogICAgICAgIDxtYWluIGNsYXNzPSJjb250ZW50Ij4KCiAgICAgICAgICAgIDxkaXYgY2xhc3M9InRvb2xiYXIiPgogICAgICAgICAgICAgICAgPGRpdiBjbGFzcz0ic2VhcmNoLXdyYXAiPgogICAgICAgICAgICAgICAgICAgIDxpbnB1dCBpZD0ic3VwcGxpZXJTZWFyY2giCiAgICAgICAgICAgICAgICAgICAgICAgICAgIHR5cGU9InNlYXJjaCIKICAgICAgICAgICAgICAgICAgICAgICAgICAgcGxhY2Vob2xkZXI9IlNlYXJjaCBieSBzdXBwbGllciBjb2RlLCBkZXNjcmlwdGlvbiBvciBjYXRlZ29yeS4uLiIKICAgICAgICAgICAgICAgICAgICAgICAgICAgYXV0b2NvbXBsZXRlPSJvZmYiCiAgICAgICAgICAgICAgICAgICAgICAgICAgIGF1dG9mb2N1cz4KCiAgICAgICAgICAgICAgICAgICAgPHN2ZyB2aWV3Qm94PSIwIDAgMjQgMjQiCiAgICAgICAgICAgICAgICAgICAgICAgICBmaWxsPSJub25lIgogICAgICAgICAgICAgICAgICAgICAgICAgc3Ryb2tlPSJjdXJyZW50Q29sb3IiCiAgICAgICAgICAgICAgICAgICAgICAgICBzdHJva2Utd2lkdGg9IjIiCiAgICAgICAgICAgICAgICAgICAgICAgICBzdHJva2UtbGluZWNhcD0icm91bmQiCiAgICAgICAgICAgICAgICAgICAgICAgICBhcmlhLWhpZGRlbj0idHJ1ZSI+CiAgICAgICAgICAgICAgICAgICAgICAgIDxjaXJjbGUgY3g9IjEwLjgiIGN5PSIxMC44IiByPSI2LjgiPjwvY2lyY2xlPgogICAgICAgICAgICAgICAgICAgICAgICA8cGF0aCBkPSJtMTYgMTYgNSA1Ij48L3BhdGg+CiAgICAgICAgICAgICAgICAgICAgPC9zdmc+CiAgICAgICAgICAgICAgICA8L2Rpdj4KCiAgICAgICAgICAgICAgICA8c3BhbiBjbGFzcz0iY291bnQiIGlkPSJzdXBwbGllckNvdW50Ij4wIHN1cHBsaWVyczwvc3Bhbj4KICAgICAgICAgICAgPC9kaXY+CgogICAgICAgICAgICA8ZGl2IGNsYXNzPSJ0YWJsZS13cmFwIj4KICAgICAgICAgICAgICAgIDx0YWJsZT4KICAgICAgICAgICAgICAgICAgICA8dGhlYWQ+CiAgICAgICAgICAgICAgICAgICAgICAgIDx0cj4KICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0aCBzdHlsZT0id2lkdGg6MTEwcHgiPkNvZGU8L3RoPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgPHRoPkRlc2NyaXB0aW9uPC90aD4KICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0aCBzdHlsZT0id2lkdGg6MTMwcHg7IHRleHQtYWxpZ246cmlnaHQiPkJhbGFuY2U8L3RoPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgPHRoIHN0eWxlPSJ3aWR0aDoxMzBweDsgdGV4dC1hbGlnbjpyaWdodCI+Q3JlZGl0IExpbWl0PC90aD4KICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0aCBzdHlsZT0id2lkdGg6MTQwcHgiPkNhdGVnb3J5PC90aD4KICAgICAgICAgICAgICAgICAgICAgICAgPC90cj4KICAgICAgICAgICAgICAgICAgICA8L3RoZWFkPgoKICAgICAgICAgICAgICAgICAgICA8dGJvZHkgaWQ9InN1cHBsaWVyUm93cyI+CiAgICAgICAgICAgICAgICAgICAgICAgIDx0cj4KICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0ZCBjb2xzcGFuPSI1IiBjbGFzcz0iZW1wdHkiPkxvYWRpbmcgc3VwcGxpZXJzLi4uPC90ZD4KICAgICAgICAgICAgICAgICAgICAgICAgPC90cj4KICAgICAgICAgICAgICAgICAgICA8L3Rib2R5PgogICAgICAgICAgICAgICAgPC90YWJsZT4KICAgICAgICAgICAgPC9kaXY+CgogICAgICAgICAgICA8Zm9vdGVyIGNsYXNzPSJmb290ZXIiPgogICAgICAgICAgICAgICAgPHNwYW4gY2xhc3M9ImhpbnQiPgogICAgICAgICAgICAgICAgICAgIENsaWNrIGEgcm93IHRvIHNlbGVjdC4gRG91YmxlLWNsaWNrIG9yIHByZXNzIEVudGVyIHRvIGNvbmZpcm0uCiAgICAgICAgICAgICAgICA8L3NwYW4+CgogICAgICAgICAgICAgICAgPGRpdiBjbGFzcz0icGFnaW5hdGlvbiI+CiAgICAgICAgICAgICAgICAgICAgPGJ1dHRvbiB0eXBlPSJidXR0b24iCiAgICAgICAgICAgICAgICAgICAgICAgICAgICBpZD0icHJldlBhZ2UiCiAgICAgICAgICAgICAgICAgICAgICAgICAgICBjbGFzcz0icGFnZS1idG4iCiAgICAgICAgICAgICAgICAgICAgICAgICAgICBhcmlhLWxhYmVsPSJQcmV2aW91cyBwYWdlIgogICAgICAgICAgICAgICAgICAgICAgICAgICAgb25jbGljaz0iY2hhbmdlUGFnZSgtMSkiCiAgICAgICAgICAgICAgICAgICAgICAgICAgICBkaXNhYmxlZD4KICAgICAgICAgICAgICAgICAgICAgICAg4oC5CiAgICAgICAgICAgICAgICAgICAgPC9idXR0b24+CgogICAgICAgICAgICAgICAgICAgIDxzcGFuIGlkPSJwYWdlSW5mbyI+UGFnZSAwIG9mIDA8L3NwYW4+CgogICAgICAgICAgICAgICAgICAgIDxidXR0b24gdHlwZT0iYnV0dG9uIgogICAgICAgICAgICAgICAgICAgICAgICAgICAgaWQ9Im5leHRQYWdlIgogICAgICAgICAgICAgICAgICAgICAgICAgICAgY2xhc3M9InBhZ2UtYnRuIgogICAgICAgICAgICAgICAgICAgICAgICAgICAgYXJpYS1sYWJlbD0iTmV4dCBwYWdlIgogICAgICAgICAgICAgICAgICAgICAgICAgICAgb25jbGljaz0iY2hhbmdlUGFnZSgxKSIKICAgICAgICAgICAgICAgICAgICAgICAgICAgIGRpc2FibGVkPgogICAgICAgICAgICAgICAgICAgICAgICDigLoKICAgICAgICAgICAgICAgICAgICA8L2J1dHRvbj4KICAgICAgICAgICAgICAgIDwvZGl2PgoKICAgICAgICAgICAgICAgIDxidXR0b24gY2xhc3M9ImJ0biBwcmltYXJ5IgogICAgICAgICAgICAgICAgICAgICAgICBpZD0ic2VsZWN0QnV0dG9uIgogICAgICAgICAgICAgICAgICAgICAgICB0eXBlPSJidXR0b24iCiAgICAgICAgICAgICAgICAgICAgICAgIG9uY2xpY2s9InNlbGVjdFN1cHBsaWVyKCkiCiAgICAgICAgICAgICAgICAgICAgICAgIGRpc2FibGVkPgogICAgICAgICAgICAgICAgICAgIFNlbGVjdCBTdXBwbGllcgogICAgICAgICAgICAgICAgPC9idXR0b24+CgogICAgICAgICAgICAgICAgPGJ1dHRvbiBjbGFzcz0iYnRuIGNhbmNlbCIKICAgICAgICAgICAgICAgICAgICAgICAgdHlwZT0iYnV0dG9uIgogICAgICAgICAgICAgICAgICAgICAgICBvbmNsaWNrPSJjbG9zZUxvb2t1cCgpIj4KICAgICAgICAgICAgICAgICAgICBDYW5jZWwKICAgICAgICAgICAgICAgIDwvYnV0dG9uPgogICAgICAgICAgICA8L2Zvb3Rlcj4KCiAgICAgICAgPC9tYWluPgogICAgPC9kaXY+CgogICAgPHNjcmlwdD4KICAgICAgICAidXNlIHN0cmljdCI7CgogICAgICAgIC8vIFRoZSBwYXJlbnQgQWNjb3VudHMgUGF5YWJsZSBwYWdlIHBhc3NlcyB0aGUgY2VudHJhbGx5IGNvbmZpZ3VyZWQgQVBJIHJvb3QuCiAgICAgICAgY29uc3QgQVBJX0JBU0VfVVJMID0gYCR7U3RyaW5nKHdpbmRvdy5mcmFtZUVsZW1lbnQ/LmRhdGFzZXQuYXBpQmFzZSB8fCAiIikucmVwbGFjZSgvXC8rJC8sICIiKX0vc3VwcGxpZXJzYDsKCiAgICAgICAgZnVuY3Rpb24gZ2V0Q2VudHJhbEFwaUhlYWRlcnMoKSB7CiAgICAgICAgICAgIHRyeSB7CiAgICAgICAgICAgICAgICBjb25zdCBwYXJlbnRXaW5kb3cgPSB3aW5kb3cucGFyZW50OwogICAgICAgICAgICAgICAgaWYgKHR5cGVvZiBwYXJlbnRXaW5kb3cuZ2V0QXBpSGVhZGVycyA9PT0gImZ1bmN0aW9uIikgewogICAgICAgICAgICAgICAgICAgIHJldHVybiBwYXJlbnRXaW5kb3cuZ2V0QXBpSGVhZGVycyh7IEFjY2VwdDogImFwcGxpY2F0aW9uL2pzb24iIH0pOwogICAgICAgICAgICAgICAgfQogICAgICAgICAgICB9IGNhdGNoIChlcnJvcikgewogICAgICAgICAgICAgICAgY29uc29sZS5lcnJvcigiVW5hYmxlIHRvIGFjY2VzcyBjZW50cmFsIEFQSSBoZWFkZXJzOiIsIGVycm9yKTsKICAgICAgICAgICAgfQogICAgICAgICAgICB0aHJvdyBuZXcgRXJyb3IoIkNlbnRyYWwgQVBJIGF1dGhlbnRpY2F0aW9uL2NvbXBhbnkgY29udGV4dCBpcyB1bmF2YWlsYWJsZS4gQ2xvc2UgdGhpcyBsb29rdXAgYW5kIHNpZ24gaW4gYWdhaW4uIik7CiAgICAgICAgfQogICAgICAgIGNvbnN0IFBBR0VfU0laRSA9IDUwOwoKICAgICAgICBsZXQgc3VwcGxpZXJzID0gW107CiAgICAgICAgbGV0IHNlbGVjdGVkU3VwcGxpZXIgPSBudWxsOwoKICAgICAgICBsZXQgY3VycmVudFBhZ2UgPSAxOwogICAgICAgIGxldCB0b3RhbFBhZ2VzID0gMDsKICAgICAgICBsZXQgdG90YWxSZWNvcmRzID0gMDsKCiAgICAgICAgbGV0IHNlYXJjaFRpbWVvdXQgPSBudWxsOwogICAgICAgIGxldCBjdXJyZW50UmVxdWVzdENvbnRyb2xsZXIgPSBudWxsOwoKICAgICAgICBmdW5jdGlvbiBzYWZlKHZhbHVlKSB7CiAgICAgICAgICAgIHJldHVybiBTdHJpbmcodmFsdWUgPz8gIiIpLnJlcGxhY2UoL1smPD4iJ10vZywgY2hhcmFjdGVyID0+ICh7CiAgICAgICAgICAgICAgICAiJiI6ICImYW1wOyIsCiAgICAgICAgICAgICAgICAiPCI6ICImbHQ7IiwKICAgICAgICAgICAgICAgICI+IjogIiZndDsiLAogICAgICAgICAgICAgICAgJyInOiAiJnF1b3Q7IiwKICAgICAgICAgICAgICAgICInIjogIiYjMzk7IgogICAgICAgICAgICB9KVtjaGFyYWN0ZXJdKTsKICAgICAgICB9CgogICAgICAgIGZ1bmN0aW9uIGdldFNlbGVjdGVkU3RvcmVDb2RlKCkgewogICAgICAgICAgICBjb25zdCBwYXNzZWRTdG9yZSA9IFN0cmluZyh3aW5kb3cuZnJhbWVFbGVtZW50Py5kYXRhc2V0LnN0b3JlQ29kZSB8fCAiIikudHJpbSgpOwogICAgICAgICAgICBpZiAocGFzc2VkU3RvcmUubGVuZ3RoID49IDMpIHJldHVybiBwYXNzZWRTdG9yZS5zdWJzdHJpbmcoMCwgMyk7CiAgICAgICAgICAgIHRocm93IG5ldyBFcnJvcigiQWNjb3VudHMgUGF5YWJsZSBkaWQgbm90IHBhc3MgYSB2YWxpZCBzdG9yZSBjb2RlLiBDbG9zZSB0aGlzIGxvb2t1cCwgc2VsZWN0IGEgc3RvcmUgYW5kIHRyeSBhZ2Fpbi4iKTsKICAgICAgICB9CgogICAgICAgIGZ1bmN0aW9uIHNldExvYWRpbmcobWVzc2FnZSA9ICJMb2FkaW5nIHN1cHBsaWVycy4uLiIpIHsKICAgICAgICAgICAgZG9jdW1lbnQuZ2V0RWxlbWVudEJ5SWQoInN1cHBsaWVyUm93cyIpLmlubmVySFRNTCA9IGAKICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0cj4KICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA8dGQgY29sc3Bhbj0iNSIgY2xhc3M9ImVtcHR5Ij4ke3NhZmUobWVzc2FnZSl9PC90ZD4KICAgICAgICAgICAgICAgICAgICAgICAgICAgIDwvdHI+CiAgICAgICAgICAgICAgICAgICAgICAgIGA7CgogICAgICAgICAgICBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic2VsZWN0QnV0dG9uIikuZGlzYWJsZWQgPSB0cnVlOwogICAgICAgICAgICBzZWxlY3RlZFN1cHBsaWVyID0gbnVsbDsKICAgICAgICB9CgogICAgICAgIGZ1bmN0aW9uIHNob3dFcnJvcihtZXNzYWdlKSB7CiAgICAgICAgICAgIHN1cHBsaWVycyA9IFtdOwogICAgICAgICAgICBzZWxlY3RlZFN1cHBsaWVyID0gbnVsbDsKICAgICAgICAgICAgdG90YWxQYWdlcyA9IDA7CiAgICAgICAgICAgIHRvdGFsUmVjb3JkcyA9IDA7CgogICAgICAgICAgICBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic3VwcGxpZXJSb3dzIikuaW5uZXJIVE1MID0gYAogICAgICAgICAgICAgICAgICAgICAgICAgICAgPHRyPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0ZCBjb2xzcGFuPSI1IiBjbGFzcz0iZW1wdHkiPiR7c2FmZShtZXNzYWdlKX08L3RkPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgPC90cj4KICAgICAgICAgICAgICAgICAgICAgICAgYDsKCiAgICAgICAgICAgIGRvY3VtZW50LmdldEVsZW1lbnRCeUlkKCJzdXBwbGllckNvdW50IikudGV4dENvbnRlbnQgPSAiMCBzdXBwbGllcnMiOwoKICAgICAgICAgICAgdXBkYXRlUGFnaW5hdGlvbigpOwogICAgICAgICAgICBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic2VsZWN0QnV0dG9uIikuZGlzYWJsZWQgPSB0cnVlOwogICAgICAgIH0KCiAgICAgICAgYXN5bmMgZnVuY3Rpb24gbG9hZFN1cHBsaWVyc0Zyb21BcGkoKSB7CiAgICAgICAgICAgIGlmIChjdXJyZW50UmVxdWVzdENvbnRyb2xsZXIpIHsKICAgICAgICAgICAgICAgIGN1cnJlbnRSZXF1ZXN0Q29udHJvbGxlci5hYm9ydCgpOwogICAgICAgICAgICB9CgogICAgICAgICAgICBjb25zdCBjb250cm9sbGVyID0gbmV3IEFib3J0Q29udHJvbGxlcigpOwogICAgICAgICAgICBjdXJyZW50UmVxdWVzdENvbnRyb2xsZXIgPSBjb250cm9sbGVyOwoKICAgICAgICAgICAgc2V0TG9hZGluZygpOwoKICAgICAgICAgICAgdHJ5IHsKICAgICAgICAgICAgICAgIGNvbnN0IHN0b3JlQ29kZSA9IGdldFNlbGVjdGVkU3RvcmVDb2RlKCk7CiAgICAgICAgICAgICAgICBjb25zdCBoZWFkZXJzID0gZ2V0Q2VudHJhbEFwaUhlYWRlcnMoKTsKCiAgICAgICAgICAgICAgICBjb25zdCBzZWFyY2ggPSBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic3VwcGxpZXJTZWFyY2giKS52YWx1ZS50cmltKCk7CgogICAgICAgICAgICAgICAgY29uc3QgcGFyYW1zID0gbmV3IFVSTFNlYXJjaFBhcmFtcyh7CiAgICAgICAgICAgICAgICAgICAgc3RvcmVDb2RlOiBzdG9yZUNvZGUsCiAgICAgICAgICAgICAgICAgICAgcGFnZTogU3RyaW5nKGN1cnJlbnRQYWdlKSwKICAgICAgICAgICAgICAgICAgICBwYWdlU2l6ZTogU3RyaW5nKFBBR0VfU0laRSksCiAgICAgICAgICAgICAgICAgICAgc2VhcmNoOiBzZWFyY2gKICAgICAgICAgICAgICAgIH0pOwoKICAgICAgICAgICAgICAgIGNvbnN0IHJlc3BvbnNlID0gYXdhaXQgZmV0Y2goCiAgICAgICAgICAgICAgICAgICAgYCR7QVBJX0JBU0VfVVJMfT8ke3BhcmFtcy50b1N0cmluZygpfWAsCiAgICAgICAgICAgICAgICAgICAgewogICAgICAgICAgICAgICAgICAgICAgICBtZXRob2Q6ICJHRVQiLAogICAgICAgICAgICAgICAgICAgICAgICBoZWFkZXJzLAogICAgICAgICAgICAgICAgICAgICAgICBzaWduYWw6IGNvbnRyb2xsZXIuc2lnbmFsCiAgICAgICAgICAgICAgICAgICAgfQogICAgICAgICAgICAgICAgKTsKCiAgICAgICAgICAgICAgICBsZXQgcmVzdWx0OwoKICAgICAgICAgICAgICAgIHRyeSB7CiAgICAgICAgICAgICAgICAgICAgcmVzdWx0ID0gYXdhaXQgcmVzcG9uc2UuanNvbigpOwogICAgICAgICAgICAgICAgfSBjYXRjaCB7CiAgICAgICAgICAgICAgICAgICAgdGhyb3cgbmV3IEVycm9yKCJUaGUgc2VydmVyIHJldHVybmVkIGFuIGludmFsaWQgcmVzcG9uc2UuIik7CiAgICAgICAgICAgICAgICB9CgogICAgICAgICAgICAgICAgaWYgKCFyZXNwb25zZS5vayB8fCAhcmVzdWx0LnN1Y2Nlc3MpIHsKICAgICAgICAgICAgICAgICAgICB0aHJvdyBuZXcgRXJyb3IoCiAgICAgICAgICAgICAgICAgICAgICAgIHJlc3VsdC5tZXNzYWdlIHx8IGBVbmFibGUgdG8gbG9hZCBzdXBwbGllcnMuIEhUVFAgJHtyZXNwb25zZS5zdGF0dXN9LmAKICAgICAgICAgICAgICAgICAgICApOwogICAgICAgICAgICAgICAgfQoKICAgICAgICAgICAgICAgIC8vIERvIG5vdCBhbGxvdyBhbiBvbGRlciByZXF1ZXN0IHRvIG92ZXJ3cml0ZSBuZXdlciBzZWFyY2ggcmVzdWx0cy4KICAgICAgICAgICAgICAgIGlmIChjb250cm9sbGVyICE9PSBjdXJyZW50UmVxdWVzdENvbnRyb2xsZXIpIHsKICAgICAgICAgICAgICAgICAgICByZXR1cm47CiAgICAgICAgICAgICAgICB9CgogICAgICAgICAgICAgICAgY29uc3QgcGFnaW5hdGlvbiA9IHJlc3VsdC5wYWdpbmF0aW9uIHx8IHt9OwoKICAgICAgICAgICAgICAgIHN1cHBsaWVycyA9IChyZXN1bHQuZGF0YSB8fCBbXSkubWFwKHN1cHBsaWVyID0+ICh7CiAgICAgICAgICAgICAgICAgICAgY29kZTogc3VwcGxpZXIuY29kZSA/PyBzdXBwbGllci5Db2RlID8/ICIiLAogICAgICAgICAgICAgICAgICAgIGRlc2NyaXB0aW9uOiBzdXBwbGllci5kZXNjcmlwdGlvbiA/PyBzdXBwbGllci5EZXNjcmlwdGlvbiA/PyAiIiwKICAgICAgICAgICAgICAgICAgICBiYWxhbmNlOiBOdW1iZXIoc3VwcGxpZXIuYmFsYW5jZSA/PyBzdXBwbGllci5CYWxhbmNlID8/IDApLAogICAgICAgICAgICAgICAgICAgIGNyZWRpdExpbWl0OiBOdW1iZXIoc3VwcGxpZXIuY3JlZGl0TGltaXQgPz8gc3VwcGxpZXIuQ3JlZGl0TGltaXQgPz8gMCksCiAgICAgICAgICAgICAgICAgICAgY2F0ZWdvcnk6IHN1cHBsaWVyLmNhdGVnb3J5ID8/IHN1cHBsaWVyLkNhdGVnb3J5ID8/IHN1cHBsaWVyLmNhdGVnb3J5RGVzY3JpcHRpb24gPz8gc3VwcGxpZXIuQ2F0ZWdvcnlEZXNjcmlwdGlvbiA/PyAiIiwKICAgICAgICAgICAgICAgICAgICBhZGRyZXNzMTogc3VwcGxpZXIuYWRkcmVzczEgPz8gc3VwcGxpZXIuQWRkcmVzczEgPz8gc3VwcGxpZXIuYWRkcmVzc18xID8/ICIiLAogICAgICAgICAgICAgICAgICAgIGFkZHJlc3MyOiBzdXBwbGllci5hZGRyZXNzMiA/PyBzdXBwbGllci5BZGRyZXNzMiA/PyBzdXBwbGllci5hZGRyZXNzXzIgPz8gIiIsCiAgICAgICAgICAgICAgICAgICAgYWRkcmVzczM6IHN1cHBsaWVyLmFkZHJlc3MzID8/IHN1cHBsaWVyLkFkZHJlc3MzID8/IHN1cHBsaWVyLmFkZHJlc3NfMyA/PyAiIiwKICAgICAgICAgICAgICAgICAgICBhZGRyZXNzNDogc3VwcGxpZXIuYWRkcmVzczQgPz8gc3VwcGxpZXIuQWRkcmVzczQgPz8gc3VwcGxpZXIuYWRkcmVzc180ID8/ICIiLAogICAgICAgICAgICAgICAgICAgIGFkZHJlc3M1OiBzdXBwbGllci5hZGRyZXNzNSA/PyBzdXBwbGllci5BZGRyZXNzNSA/PyBzdXBwbGllci5hZGRyZXNzXzUgPz8gIiIKICAgICAgICAgICAgICAgIH0pKTsKCiAgICAgICAgICAgICAgICBjdXJyZW50UGFnZSA9IE51bWJlcihwYWdpbmF0aW9uLnBhZ2UgPz8gY3VycmVudFBhZ2UpOwogICAgICAgICAgICAgICAgdG90YWxQYWdlcyA9IE51bWJlcihwYWdpbmF0aW9uLnRvdGFsUGFnZXMgPz8gMCk7CiAgICAgICAgICAgICAgICB0b3RhbFJlY29yZHMgPSBOdW1iZXIocGFnaW5hdGlvbi50b3RhbFJlY29yZHMgPz8gc3VwcGxpZXJzLmxlbmd0aCk7CgogICAgICAgICAgICAgICAgcmVuZGVyU3VwcGxpZXJzKCk7CiAgICAgICAgICAgICAgICB1cGRhdGVQYWdpbmF0aW9uKCk7CgogICAgICAgICAgICB9IGNhdGNoIChlcnJvcikgewogICAgICAgICAgICAgICAgaWYgKGVycm9yLm5hbWUgPT09ICJBYm9ydEVycm9yIikgewogICAgICAgICAgICAgICAgICAgIHJldHVybjsKICAgICAgICAgICAgICAgIH0KCiAgICAgICAgICAgICAgICBjb25zb2xlLmVycm9yKCJTdXBwbGllciBsb2FkaW5nIGVycm9yOiIsIGVycm9yKTsKICAgICAgICAgICAgICAgIHNob3dFcnJvcihlcnJvci5tZXNzYWdlIHx8ICJBbiB1bmV4cGVjdGVkIGVycm9yIG9jY3VycmVkLiIpOwogICAgICAgICAgICB9CiAgICAgICAgfQoKICAgICAgICBmdW5jdGlvbiByZW5kZXJTdXBwbGllcnMoKSB7CiAgICAgICAgICAgIGNvbnN0IGJvZHkgPSBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic3VwcGxpZXJSb3dzIik7CgogICAgICAgICAgICBib2R5LmlubmVySFRNTCA9ICIiOwogICAgICAgICAgICBzZWxlY3RlZFN1cHBsaWVyID0gbnVsbDsKCiAgICAgICAgICAgIGRvY3VtZW50LmdldEVsZW1lbnRCeUlkKCJzdXBwbGllckNvdW50IikudGV4dENvbnRlbnQgPQogICAgICAgICAgICAgICAgYCR7dG90YWxSZWNvcmRzLnRvTG9jYWxlU3RyaW5nKCl9IHN1cHBsaWVyJHt0b3RhbFJlY29yZHMgPT09IDEgPyAiIiA6ICJzIn1gOwoKICAgICAgICAgICAgZG9jdW1lbnQuZ2V0RWxlbWVudEJ5SWQoInNlbGVjdEJ1dHRvbiIpLmRpc2FibGVkID0gdHJ1ZTsKCiAgICAgICAgICAgIGlmIChzdXBwbGllcnMubGVuZ3RoID09PSAwKSB7CiAgICAgICAgICAgICAgICBib2R5LmlubmVySFRNTCA9IGAKICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA8dHI+CiAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0ZCBjb2xzcGFuPSI1IiBjbGFzcz0iZW1wdHkiPk5vIHN1cHBsaWVycyBmb3VuZC48L3RkPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgIDwvdHI+CiAgICAgICAgICAgICAgICAgICAgICAgICAgICBgOwogICAgICAgICAgICAgICAgcmV0dXJuOwogICAgICAgICAgICB9CgogICAgICAgICAgICBzdXBwbGllcnMuZm9yRWFjaCgoc3VwcGxpZXIsIGluZGV4KSA9PiB7CiAgICAgICAgICAgICAgICBjb25zdCByb3cgPSBkb2N1bWVudC5jcmVhdGVFbGVtZW50KCJ0ciIpOwoKICAgICAgICAgICAgICAgIHJvdy5pbm5lckhUTUwgPSBgCiAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgPHRkPiR7c2FmZShzdXBwbGllci5jb2RlKX08L3RkPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgIDx0ZD4ke3NhZmUoc3VwcGxpZXIuZGVzY3JpcHRpb24pfTwvdGQ+CiAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgPHRkIGNsYXNzPSJudW1iZXItY2VsbCI+JHtmb3JtYXRBbW91bnQoc3VwcGxpZXIuYmFsYW5jZSl9PC90ZD4KICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA8dGQgY2xhc3M9Im51bWJlci1jZWxsIj4ke2Zvcm1hdEFtb3VudChzdXBwbGllci5jcmVkaXRMaW1pdCl9PC90ZD4KICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA8dGQ+JHtzYWZlKHN1cHBsaWVyLmNhdGVnb3J5KX08L3RkPgogICAgICAgICAgICAgICAgICAgICAgICAgICAgYDsKCiAgICAgICAgICAgICAgICByb3cuYWRkRXZlbnRMaXN0ZW5lcigiY2xpY2siLCAoKSA9PiB7CiAgICAgICAgICAgICAgICAgICAgaGlnaGxpZ2h0U3VwcGxpZXIocm93LCBzdXBwbGllcik7CiAgICAgICAgICAgICAgICB9KTsKCiAgICAgICAgICAgICAgICByb3cuYWRkRXZlbnRMaXN0ZW5lcigiZGJsY2xpY2siLCAoKSA9PiB7CiAgICAgICAgICAgICAgICAgICAgaGlnaGxpZ2h0U3VwcGxpZXIocm93LCBzdXBwbGllcik7CiAgICAgICAgICAgICAgICAgICAgc2VsZWN0U3VwcGxpZXIoKTsKICAgICAgICAgICAgICAgIH0pOwoKICAgICAgICAgICAgICAgIGJvZHkuYXBwZW5kQ2hpbGQocm93KTsKCiAgICAgICAgICAgICAgICAvLyBLZWVwIHRoZSBmaXJzdCByZWNvcmQgc2VsZWN0ZWQgYnkgZGVmYXVsdCwgYXMgaW4gdGhlIG9yaWdpbmFsIGxvb2t1cC4KICAgICAgICAgICAgICAgIGlmIChpbmRleCA9PT0gMCkgewogICAgICAgICAgICAgICAgICAgIGhpZ2hsaWdodFN1cHBsaWVyKHJvdywgc3VwcGxpZXIpOwogICAgICAgICAgICAgICAgfQogICAgICAgICAgICB9KTsKICAgICAgICB9CgogICAgICAgIGZ1bmN0aW9uIGZvcm1hdEFtb3VudCh2YWx1ZSkgewogICAgICAgICAgICByZXR1cm4gTnVtYmVyKHZhbHVlIHx8IDApLnRvTG9jYWxlU3RyaW5nKCJlbi1aQSIsIHsKICAgICAgICAgICAgICAgIG1pbmltdW1GcmFjdGlvbkRpZ2l0czogMiwKICAgICAgICAgICAgICAgIG1heGltdW1GcmFjdGlvbkRpZ2l0czogMgogICAgICAgICAgICB9KTsKICAgICAgICB9CgogICAgICAgIGZ1bmN0aW9uIGhpZ2hsaWdodFN1cHBsaWVyKHJvdywgc3VwcGxpZXIpIHsKICAgICAgICAgICAgZG9jdW1lbnQucXVlcnlTZWxlY3RvckFsbCgiI3N1cHBsaWVyUm93cyB0ciIpLmZvckVhY2goZXhpc3RpbmdSb3cgPT4gewogICAgICAgICAgICAgICAgZXhpc3RpbmdSb3cuY2xhc3NMaXN0LnJlbW92ZSgic2VsZWN0ZWQiKTsKICAgICAgICAgICAgfSk7CgogICAgICAgICAgICByb3cuY2xhc3NMaXN0LmFkZCgic2VsZWN0ZWQiKTsKICAgICAgICAgICAgc2VsZWN0ZWRTdXBwbGllciA9IHN1cHBsaWVyOwoKICAgICAgICAgICAgZG9jdW1lbnQuZ2V0RWxlbWVudEJ5SWQoInNlbGVjdEJ1dHRvbiIpLmRpc2FibGVkID0gZmFsc2U7CiAgICAgICAgfQoKICAgICAgICBmdW5jdGlvbiB1cGRhdGVQYWdpbmF0aW9uKCkgewogICAgICAgICAgICBjb25zdCBkaXNwbGF5ZWRQYWdlID0gdG90YWxQYWdlcyA+IDAgPyBjdXJyZW50UGFnZSA6IDA7CgogICAgICAgICAgICBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgicGFnZUluZm8iKS50ZXh0Q29udGVudCA9CiAgICAgICAgICAgICAgICBgUGFnZSAke2Rpc3BsYXllZFBhZ2V9IG9mICR7dG90YWxQYWdlc31gOwoKICAgICAgICAgICAgZG9jdW1lbnQuZ2V0RWxlbWVudEJ5SWQoInByZXZQYWdlIikuZGlzYWJsZWQgPQogICAgICAgICAgICAgICAgY3VycmVudFBhZ2UgPD0gMSB8fCB0b3RhbFBhZ2VzID09PSAwOwoKICAgICAgICAgICAgZG9jdW1lbnQuZ2V0RWxlbWVudEJ5SWQoIm5leHRQYWdlIikuZGlzYWJsZWQgPQogICAgICAgICAgICAgICAgY3VycmVudFBhZ2UgPj0gdG90YWxQYWdlcyB8fCB0b3RhbFBhZ2VzID09PSAwOwogICAgICAgIH0KCiAgICAgICAgZnVuY3Rpb24gY2hhbmdlUGFnZShkaXJlY3Rpb24pIHsKICAgICAgICAgICAgY29uc3QgbmV4dFBhZ2UgPSBjdXJyZW50UGFnZSArIGRpcmVjdGlvbjsKCiAgICAgICAgICAgIGlmIChuZXh0UGFnZSA8IDEgfHwgbmV4dFBhZ2UgPiB0b3RhbFBhZ2VzKSB7CiAgICAgICAgICAgICAgICByZXR1cm47CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIGN1cnJlbnRQYWdlID0gbmV4dFBhZ2U7CiAgICAgICAgICAgIGxvYWRTdXBwbGllcnNGcm9tQXBpKCk7CiAgICAgICAgfQoKICAgICAgICBmdW5jdGlvbiBzZWxlY3RTdXBwbGllcigpIHsKICAgICAgICAgICAgaWYgKCFzZWxlY3RlZFN1cHBsaWVyKSB7CiAgICAgICAgICAgICAgICByZXR1cm47CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIGlmICh3aW5kb3cucGFyZW50ICYmIHdpbmRvdy5wYXJlbnQgIT09IHdpbmRvdykgewogICAgICAgICAgICAgICAgd2luZG93LnBhcmVudC5wb3N0TWVzc2FnZSh7CiAgICAgICAgICAgICAgICAgICAgdHlwZTogInN1cHBsaWVyLWxvb2t1cDpzZWxlY3RlZCIsCiAgICAgICAgICAgICAgICAgICAgc3VwcGxpZXI6IHNlbGVjdGVkU3VwcGxpZXIKICAgICAgICAgICAgICAgIH0sICIqIik7CgogICAgICAgICAgICAgICAgcmV0dXJuOwogICAgICAgICAgICB9CgogICAgICAgICAgICBpZiAod2luZG93Lm9wZW5lcikgewogICAgICAgICAgICAgICAgd2luZG93Lm9wZW5lci5wb3N0TWVzc2FnZSh7CiAgICAgICAgICAgICAgICAgICAgdHlwZTogInN1cHBsaWVyLWxvb2t1cDpzZWxlY3RlZCIsCiAgICAgICAgICAgICAgICAgICAgc3VwcGxpZXI6IHNlbGVjdGVkU3VwcGxpZXIKICAgICAgICAgICAgICAgIH0sICIqIik7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIGNsb3NlTG9va3VwKCk7CiAgICAgICAgfQoKICAgICAgICBmdW5jdGlvbiBjbG9zZUxvb2t1cCgpIHsKICAgICAgICAgICAgaWYgKHdpbmRvdy5wYXJlbnQgJiYgd2luZG93LnBhcmVudCAhPT0gd2luZG93KSB7CiAgICAgICAgICAgICAgICB3aW5kb3cucGFyZW50LnBvc3RNZXNzYWdlKHsKICAgICAgICAgICAgICAgICAgICB0eXBlOiAic3VwcGxpZXItbG9va3VwOmNsb3NlIgogICAgICAgICAgICAgICAgfSwgIioiKTsKICAgICAgICAgICAgfSBlbHNlIHsKICAgICAgICAgICAgICAgIHdpbmRvdy5jbG9zZSgpOwogICAgICAgICAgICB9CiAgICAgICAgfQoKICAgICAgICBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic3VwcGxpZXJTZWFyY2giKS5hZGRFdmVudExpc3RlbmVyKCJpbnB1dCIsICgpID0+IHsKICAgICAgICAgICAgY2xlYXJUaW1lb3V0KHNlYXJjaFRpbWVvdXQpOwoKICAgICAgICAgICAgc2VhcmNoVGltZW91dCA9IHNldFRpbWVvdXQoKCkgPT4gewogICAgICAgICAgICAgICAgY3VycmVudFBhZ2UgPSAxOwogICAgICAgICAgICAgICAgbG9hZFN1cHBsaWVyc0Zyb21BcGkoKTsKICAgICAgICAgICAgfSwgMzAwKTsKICAgICAgICB9KTsKCiAgICAgICAgZG9jdW1lbnQuYWRkRXZlbnRMaXN0ZW5lcigia2V5ZG93biIsIGV2ZW50ID0+IHsKICAgICAgICAgICAgaWYgKGV2ZW50LmtleSA9PT0gIkVudGVyIikgewogICAgICAgICAgICAgICAgZXZlbnQucHJldmVudERlZmF1bHQoKTsKICAgICAgICAgICAgICAgIHNlbGVjdFN1cHBsaWVyKCk7CiAgICAgICAgICAgIH0KCiAgICAgICAgICAgIGlmIChldmVudC5rZXkgPT09ICJFc2NhcGUiKSB7CiAgICAgICAgICAgICAgICBldmVudC5wcmV2ZW50RGVmYXVsdCgpOwogICAgICAgICAgICAgICAgY2xvc2VMb29rdXAoKTsKICAgICAgICAgICAgfQogICAgICAgIH0pOwoKICAgICAgICAvLyBMb2FkIHRoZSBmaXJzdCBwYWdlIHdoZW4gdGhlIGxvb2t1cCBvcGVucy4KICAgICAgICBsb2FkU3VwcGxpZXJzRnJvbUFwaSgpOwoKICAgICAgICBkb2N1bWVudC5nZXRFbGVtZW50QnlJZCgic3VwcGxpZXJTZWFyY2giKS5mb2N1cygpOwogICAgPC9zY3JpcHQ+CjwvYm9keT4KPC9odG1sPgo='), c => c.charCodeAt(0)));;
    $('supplierLookupModal').classList.add('show');
    $('supplierLookupModal').setAttribute('aria-hidden', 'false');
}

function showSupplierLookupLoadError() {
    const frame = $('supplierLookupFrame');
    try {
        frame.srcdoc = '<!doctype html><html><body style="font:13px Segoe UI,Arial;padding:24px;color:#172b4d"><h3>Unable to load Supplier Lookup</h3><p>Check that <b>supplier_lookup_for_ap.html</b> is deployed in the web application root and refresh this page.</p></body></html>';
    } catch (_) { }
}

function closeSupplierLookup() {
    $('supplierLookupModal').classList.remove('show');
    $('supplierLookupModal').setAttribute('aria-hidden', 'true');
    $('supplierLookupFrame').src = 'about:blank';
}

window.addEventListener('message', event => {
    if (event.origin !== window.location.origin) return;
    const message = event.data || {};
    if (message.type === 'supplier-lookup:selected') {
        const supplier = message.supplier || {};
        const code = String(supplier.code ?? supplier.Code ?? '').trim();
        const name = String(supplier.description ?? supplier.Description ?? '').trim();
        closeSupplierLookup();

        if (supplierLookupContext === 'payment') {
            $('paymentSupplierCode').value = code;
            $('paymentSupplierName').value = name;
            $('paymentFormStatus').textContent = code
                ? 'Supplier selected. Loading outstanding invoices...'
                : 'The selected supplier did not contain a supplier code.';
            if (code) loadPaymentInvoices(code);
        } else {
            $('newSupplierCode').value = code;
            $('newSupplier').value = name;
            $('invoiceFormStatus').textContent = code
                ? 'Supplier selected successfully.'
                : 'The selected supplier did not contain a supplier code.';
            if (code) $('newInvoice').focus();
        }
    } else if (message.type === 'supplier-lookup:close') {
        closeSupplierLookup();
    }
});

$('supplierLookupModal').addEventListener('click', event => {
    if (event.target === $('supplierLookupModal')) closeSupplierLookup();
});
async function saveInvoice() {
    const code = $('newSupplierCode').value.trim();
    const invoice = $('newInvoice').value.trim();
    const date = $('newInvoiceDate').value;
    let due = $('newDueDate').value;
    const amount = Number($('newAmount').value);
    const paid = Number($('newPaid').value || 0);
    const reference = $('newReference').value.trim();
    const status = $('invoiceFormStatus');
    const addButton = document.querySelector('.invoice-add-btn');

    if (!getSelectedStoreCode()) {
        status.textContent = 'Please select a store before adding an invoice.';
        return;
    }
    if (!code || !invoice || !date || !due || !(amount > 0)) {
        status.textContent = 'Please complete supplier code, invoice number, invoice date, due date and a valid invoice amount.';
        return;
    }
    if (paid < 0 || paid > amount) {
        status.textContent = 'Amount paid must be between zero and the invoice amount.';
        return;
    }

    // Match the existing WinForms behaviour: if due date is on or before
    // invoice date, default it to 30 days after the invoice date.
    if (due <= date) {
        const invoiceDate = new Date(`${date}T00:00:00`);
        invoiceDate.setDate(invoiceDate.getDate() + 30);
        due = `${invoiceDate.getFullYear()}-${String(invoiceDate.getMonth() + 1).padStart(2, '0')}-${String(invoiceDate.getDate()).padStart(2, '0')}`;
        $('newDueDate').value = due;
    }

    if (!hasApiAccess()) {
        status.textContent = 'Your session is not authorised. Please sign in again.';
        return;
    }

    const store = getSelectedStoreCode();
    const payload = {
        store,
        supplierCode: code,
        invoiceNumber: invoice,
        reference: reference || null,
        invoiceDate: date,
        dueDate: due,
        invoiceAmount: amount,
        amountPaid: paid
    };

    try {
        addButton.disabled = true;
        addButton.textContent = 'Saving...';
        status.style.color = 'var(--erp-muted)';
        status.textContent = 'Saving supplier invoice...';

        const response = await fetchWithTimeout(`${API_BASE}/accountspayable/supplier-invoices`, {
            method: 'POST',
            headers: apiHeaders({ 'Content-Type': 'application/json' }),
            body: JSON.stringify(payload),
            cache: 'no-store',
            credentials: 'same-origin'
        }, 20000);

        const result = await parseResponse(response, 'Add supplier invoice API');
        status.style.color = 'var(--erp-success-text)';
        status.textContent = `Supplier invoice saved successfully${result.invoiceId || result.data?.invoiceId ? ` (ID: ${result.invoiceId || result.data.invoiceId})` : ''}.`;

        // Refresh all Accounts Payable views for the currently selected store.
        const refreshId = ++storeRefreshSequence;
        await Promise.allSettled([
            loadSupplierInvoices(store, refreshId),
            loadSupplierAgeAnalysis(store, refreshId),
            loadSupplierPayments(store, refreshId)
        ]);

        closeModal();
        setApiStatus(`Supplier invoice added. Accounts Payable refreshed for store ${store}.`);
    } catch (error) {
        console.error('Add supplier invoice failed:', error);
        status.style.color = 'var(--erp-error-text)';
        status.textContent = error.message || 'Unable to save supplier invoice.';
    } finally {
        addButton.disabled = false;
        addButton.textContent = 'Add Invoice';
    }
}

$('paymentDate')?.addEventListener('change', function () {
    if (this.value && !isPaymentDateWithinFinancialYear(this.value)) {
        this.setCustomValidity(`Choose a date between ${paymentFinancialYearStart} and ${paymentFinancialYearEnd}.`);
        this.reportValidity();
        this.value = '';
    } else {
        this.setCustomValidity('');
    }
});

$('newAmount').addEventListener('input', updateInvoiceOutstanding);
$('newPaid').addEventListener('input', updateInvoiceOutstanding);




let paymentFinancialYearStart = '';
let paymentFinancialYearEnd = '';
let paymentPeriodLoadSequence = 0;

async function loadPaymentFinancialYearDates() {
    const dateInput = $('paymentDate');
    const status = $('paymentFormStatus');
    const sequence = ++paymentPeriodLoadSequence;

    dateInput.disabled = true;
    dateInput.removeAttribute('min');
    dateInput.removeAttribute('max');
    paymentFinancialYearStart = '';
    paymentFinancialYearEnd = '';

    try {
        const response = await fetchWithTimeout(
            `${API_BASE}/periods/current-year`,
            { method: 'GET', headers: apiHeaders(), cache: 'no-store', credentials: 'same-origin' },
            15000
        );
        const result = await parseResponse(response, 'Financial periods API');
        if (sequence !== paymentPeriodLoadSequence) return;

        const data = result.data || result;
        const periods = Array.isArray(data.periods) ? data.periods : [];
        const period01 = periods.find(p => Number(p.periodNumber ?? p.PeriodNumber) === 1);
        const period13 = periods.find(p => Number(p.periodNumber ?? p.PeriodNumber) === 13);
        const start = String(period01?.startDate ?? period01?.StartDate ?? '').slice(0, 10);
        const end = String(period13?.endDate ?? period13?.EndDate ?? '').slice(0, 10);

        if (!/^\d{4}-\d{2}-\d{2}$/.test(start) ||
            !/^\d{4}-\d{2}-\d{2}$/.test(end) || start > end) {
            throw new Error('Period 01 start date or Period 13 end date is missing or invalid in the current financial year.');
        }

        paymentFinancialYearStart = start;
        paymentFinancialYearEnd = end;
        dateInput.min = start;
        dateInput.max = end;

        const todayValue = formatLocalDate(new Date());
        dateInput.value = todayValue < start ? start : todayValue > end ? end : todayValue;
        dateInput.disabled = false;

        status.textContent = `Payment date is restricted to the current financial year (${start} to ${end}).`;
        status.style.color = 'var(--erp-muted)';
    } catch (error) {
        if (sequence !== paymentPeriodLoadSequence) return;
        dateInput.value = '';
        dateInput.disabled = true;
        status.textContent = `Unable to load current financial-year dates: ${error.message}`;
        status.style.color = 'var(--erp-error-text)';
        console.error('Financial year period loading failed:', error);
    }
}

function isPaymentDateWithinFinancialYear(value) {
    return !!value && !!paymentFinancialYearStart && !!paymentFinancialYearEnd &&
        value >= paymentFinancialYearStart && value <= paymentFinancialYearEnd;
}

let cashbookLoadSequence = 0;

async function loadPaymentCashbookAccounts() {
    const select = $('paymentCashbookAccount');
    if (!select) return;

    const sequence = ++cashbookLoadSequence;
    const store = getSelectedStoreCode();
    select.disabled = true;
    select.innerHTML = '<option value="">Loading cashbook accounts...</option>';

    if (!store) {
        select.innerHTML = '<option value="">Select a store first...</option>';
        return;
    }

    try {
        const qs = new URLSearchParams({ store });
        const response = await fetchWithTimeout(
            `${API_BASE}/cashbook/cashbooksettings?${qs}`,
            { method: 'GET', headers: apiHeaders(), cache: 'no-store', credentials: 'same-origin' },
            15000
        );
        const result = await parseResponse(response, 'Cashbook settings API');
        if (sequence !== cashbookLoadSequence || store !== getSelectedStoreCode()) return;

        const data = result.data || result;
        const accounts = data.cashbooks || data.Cashbooks ||
            result.cashbooks || result.Cashbooks || [];
        const selected = data.selectedCashbook || data.SelectedCashbook ||
            result.selectedCashbook || result.SelectedCashbook || {};
        const preferred = String(
            selected.number || selected.Number ||
            data.cashbookAcc || data.CashbookAcc ||
            result.cashbookAcc || result.CashbookAcc || ''
        ).trim();

        select.innerHTML = '';

        accounts.forEach(account => {
            const number = String(account.number ?? account.Number ?? '').trim();
            if (!number) return;

            const formatted = String(account.formattedNumber ?? account.FormattedNumber ?? number);
            const description = String(account.description ?? account.Description ?? '').trim();
            const option = document.createElement('option');
            option.value = number;
            option.textContent = description ? `${formatted} - ${description}` : formatted;
            select.appendChild(option);
        });

        if (select.options.length === 0) {
            const empty = document.createElement('option');
            empty.value = '';
            empty.textContent = 'No cashbook accounts configured for this store';
            select.appendChild(empty);
            select.disabled = true;
            $('paymentFormStatus').textContent =
                'No cashbook ledger accounts are configured for the selected store.';
            return;
        }

        // The first cashbook account in the API response is the default selection.
        select.selectedIndex = 0;
        select.disabled = false;
    } catch (error) {
        if (sequence !== cashbookLoadSequence) return;
        select.innerHTML = '<option value="">Could not load cashbook accounts</option>';
        select.disabled = true;
        console.error('Cashbook ledger account loading failed:', error);
        $('paymentFormStatus').textContent =
            `Unable to load cashbook ledger accounts: ${error.message}`;
    }
}

let selectedPaymentInvoice = null;

function recordPayment() {
    const store = getSelectedStoreCode();
    if (!store) {
        alert('Please select a store first.');
        return;
    }

    // Use the invoice currently selected in the Supplier Invoices grid.
    const invoice = invoices.find(i => String(i.id) === String(selectedId));
    if (!invoice) {
        alert('Please select a supplier invoice row first.');
        return;
    }

    const outstanding = remaining(invoice);
    if (outstanding <= 0) {
        alert('The selected supplier invoice is already fully paid.');
        return;
    }

    selectedPaymentInvoice = {
        invoiceId: Number(invoice.id),
        supplierCode: String(invoice.code || ''),
        supplierName: String(invoice.supplier || ''),
        invoiceNumber: String(invoice.invoice || ''),
        reference: String(invoice.reference || ''),
        invoiceAmount: Number(invoice.amount || 0),
        amountPaid: Number(invoice.paid || 0),
        outstanding
    };

    $('paymentSupplierCode').value = selectedPaymentInvoice.supplierCode;
    $('paymentSupplierName').value = selectedPaymentInvoice.supplierName;
    $('paymentInvoiceNumber').value = selectedPaymentInvoice.invoiceNumber;
    $('paymentReference').value = selectedPaymentInvoice.reference;
    $('paymentInvoiceAmount').value = formatAmount(selectedPaymentInvoice.invoiceAmount);
    $('paymentAlreadyPaid').value = formatAmount(selectedPaymentInvoice.amountPaid);
    $('paymentOutstanding').textContent = currency(outstanding);
    $('paymentDate').value = '';
    $('paymentDate').disabled = true;
    $('paymentAmount').value = '0.00';
    $('paymentAmount').max = outstanding.toFixed(2);
    $('paymentFormStatus').textContent = `Invoice ${selectedPaymentInvoice.invoiceNumber} loaded from the selected grid row.`;
    $('paymentModal').classList.add('show');
    loadPaymentFinancialYearDates();
    loadPaymentCashbookAccounts();
    setTimeout(() => $('paymentAmount').focus(), 0);
}

function closePaymentModal() {
    $('paymentModal').classList.remove('show');
    selectedPaymentInvoice = null;
}

async function saveSupplierPayment() {
    const store = getSelectedStoreCode();
    const invoice = selectedPaymentInvoice;
    const invoiceId = invoice ? Number(invoice.invoiceId) : 0;
    const amount = Number($('paymentAmount').value);
    const paymentDate = $('paymentDate').value;
    const cashbookAccount = String($('paymentCashbookAccount')?.value || '').trim();
    const status = $('paymentFormStatus');
    const button = $('savePaymentBtn');

    if (!store) { status.textContent = 'Please select a store.'; return; }
    if (!invoice || !invoiceId) { status.textContent = 'No supplier invoice is selected. Select an invoice row in the grid first.'; return; }
    if (!paymentDate) { status.textContent = 'Select the payment date.'; return; }
    if (!isPaymentDateWithinFinancialYear(paymentDate)) {
        status.textContent = `Payment date must fall between ${paymentFinancialYearStart || 'Period 01'} and ${paymentFinancialYearEnd || 'Period 13'} of the current financial year.`;
        return;
    }
    if ($('paymentDate').disabled) {
        status.textContent = 'The current financial-year dates could not be loaded. Payment cannot be recorded.';
        return;
    }
    if (!cashbookAccount || $('paymentCashbookAccount')?.disabled) {
        status.textContent = 'Select a valid cashbook ledger account for this store.';
        return;
    }
    if (!Number.isFinite(amount) || amount <= 0) { status.textContent = 'Enter a payment amount greater than zero.'; return; }
    if (amount > Number(invoice.outstanding)) {
        status.textContent = `Payment cannot exceed the outstanding balance of ${currency(invoice.outstanding)}.`;
        return;
    }
    if (!hasApiAccess()) { status.textContent = 'Your session has expired. Please sign in again.'; return; }

    try {
        button.disabled = true;
        button.textContent = 'Saving...';
        status.textContent = 'Recording supplier payment...';
        const response = await fetchWithTimeout(`${API_BASE}/accountspayable/supplier-payments`, {
            method: 'POST',
            headers: apiHeaders({ 'Content-Type': 'application/json' }),
            body: JSON.stringify({ store, invoiceId, amountPaid: amount, paymentDate, cashbookAccount }),
            cache: 'no-store',
            credentials: 'same-origin'
        }, 20000);
        const result = await parseResponse(response, 'Record supplier payment API');

        const refreshId = ++storeRefreshSequence;
        paymentPage = 1;
        await Promise.allSettled([
            loadSupplierInvoices(store, refreshId),
            loadSupplierAgeAnalysis(store, refreshId),
            loadSupplierPayments(store, refreshId)
        ]);
        closePaymentModal();
        setApiStatus(`Payment of ${currency(amount)} recorded for invoice ${invoice.invoiceNumber}.`);
    } catch (error) {
        console.error('Recording supplier payment failed:', error);
        status.textContent = error.message || 'Unable to record supplier payment.';
    } finally {
        button.disabled = false;
        button.textContent = 'Record Payment';
    }
}


function viewSupplier() { const x = invoices.find(i => String(i.id) === String(selectedId)); if (!x) { alert('Select an invoice to view its supplier.'); return; } const total = invoices.filter(i => i.code === x.code).reduce((a, i) => a + remaining(i), 0); alert(`Supplier: ${x.supplier}\nSupplier Code: ${x.code}\nOutstanding: ${currency(total)}`); }
function exportCsv() {
    let headers, data;
    if (view === 'payments') {
        headers = ['paymentDay', 'supplier', 'reference', 'invoiceNumber', 'amountPaid'];
        data = payments.map(x => [x.paymentDay, x.supplier, x.reference, x.invoiceNumber, x.amountPaid]);
    }
    if (view === 'ageing') {
        headers = ['supplier', 'supplierCode', 'current', 'days30', 'days60', 'days90', 'days90Plus', 'totalOutstanding'];
        data = ageAnalysis.map(x => [x.supplier, x.code, x.current, x.days30, x.days60, x.days90, x.days90Plus, x.total]);
    } else {
        headers = ['supplier', 'code', 'invoice', 'reference', 'date', 'due', 'amount', 'paid', 'outstanding', 'status'];
        data = filtered().map(x => [x.supplier, x.code, x.invoice, x.reference, x.date, x.due, x.amount, x.paid, remaining(x), statusOf(x)]);
    }
    const lines = [headers.join(','), ...data.map(row => row.map(v => '"' + String(v ?? '').replace(/"/g, '""') + '"').join(','))];
    const blob = new Blob([lines.join('\r\n')], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob), a = document.createElement('a');
    a.href = url;
    a.download = `accounts-payable-${$('storeFilter').value || 'store'}-${view}.csv`;
    a.click();
    URL.revokeObjectURL(url);
}
function closePage() { if (confirm('Close Accounts Payable?')) { if (window.parent !== window) window.parent.postMessage({ type: 'backoffice:close-page', page: 'accountspayable' }, '*'); else $('rowCount').textContent = 'Accounts Payable closed'; } }
document.addEventListener('keydown', e => {
    if (e.key !== 'Escape') return;
    if ($('supplierLookupModal').classList.contains('show')) closeSupplierLookup();
    else if ($('paymentModal').classList.contains('show')) closePaymentModal();
    else if ($('invoiceModal').classList.contains('show')) closeModal();
    else closePage();
});
// Explicit globals keep inline HTML event handlers working when hosted inside the BackOffice page shell.
window.render = render;
window.loadStores = loadStores;
window.onStoreChanged = onStoreChanged;
window.setView = setView;
window.resetFilters = resetFilters;
window.exportCsv = exportCsv;
window.closePage = closePage;
window.openInvoice = openInvoice;
window.recordPayment = recordPayment;
window.closePaymentModal = closePaymentModal;
window.saveSupplierPayment = saveSupplierPayment;
window.viewSupplier = viewSupplier;

function formatLocalDate(date) {
    const y = date.getFullYear();
    const m = String(date.getMonth() + 1).padStart(2, '0');
    const d = String(date.getDate()).padStart(2, '0');
    return `${y}-${m}-${d}`;
}

function setDefaultMonthDates() {
    const now = new Date();
    const first = new Date(now.getFullYear(), now.getMonth(), 1);
    const last = new Date(now.getFullYear(), now.getMonth() + 1, 0);
    $('fromDate').value = formatLocalDate(first);
    $('toDate').value = formatLocalDate(last);
}

function changePage(direction) {
    if (view === 'payments') {
        const next = paymentPage + direction;
        if (next < 1 || next > paymentTotalPages) return;
        paymentPage = next;
        loadSupplierPayments(getSelectedStoreCode(), storeRefreshSequence);
        return;
    }
    const next = invoicePage + direction;
    if (next < 1 || next > invoiceTotalPages) return;
    invoicePage = next;
    loadSupplierInvoices(getSelectedStoreCode(), storeRefreshSequence);
}

function applyInvoiceFilters() {
    invoicePage = 1;
    paymentPage = 1;
    if (view === 'payments') loadSupplierPayments(getSelectedStoreCode(), storeRefreshSequence);
    else loadSupplierInvoices(getSelectedStoreCode(), storeRefreshSequence);
}

// Apply the selected company's currency symbol and number culture before rendering.
loadCurrencyCulture();
applyCurrencyCulture();

// Default to the current calendar month before the first API request.
setDefaultMonthDates();
loadStores();
