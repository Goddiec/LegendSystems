// BackOffice POS Customer Lookup API
function resolveApiBaseUrl() {
    try {
        const host = window.parent !== window ? window.parent : window;
        if (host.API_BASE_URL) return String(host.API_BASE_URL).trim().replace(/\/+$/, '');
        if (typeof host.apiUrl === 'function') {
            const url = host.apiUrl('api/pos/customers');
            if (url) return String(url).replace(/\/api\/pos\/customers\/?$/i, '').replace(/\/+$/, '');
        }
    } catch (error) {
        console.warn('Could not read API URL from parent POS:', error);
    }

    try {
        const saved = localStorage.getItem('legend_systems_api_url');
        if (saved) return String(saved).trim().replace(/\/+$/, '');
    } catch { }

    return (window.POSApi?.baseUrl || sessionStorage.getItem('legend_systems_pos_api') || 'https://localhost:7361');
}
const API_BASE_URL = resolveApiBaseUrl();
const STORE_CODE = sessionStorage.getItem('legend_systems_pos_store') || '';
let currentPage = 1, pageSize = 10, customers = [], totalRecords = 0, totalPages = 1, searchTimer = null;
const currency = value => 'R' + Number(value || 0).toLocaleString('en-ZA', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
function getStoredPosToken() {
    for (const key of ['legend_systems_pos_token', 'access_token', 'accessToken', 'jwtToken', 'token']) { const token = sessionStorage.getItem(key) || localStorage.getItem(key); if (token && token.trim()) return token.trim(); }
    for (const storage of [sessionStorage, localStorage]) for (const key of ['legend_systems_pos_auth', 'auth', 'user', 'loginData']) { try { const v = JSON.parse(storage.getItem(key) || '{}'); const token = v.token || v.accessToken || v.access_token || v.jwt; if (token) return token; } catch { } }
    return '';
}
function getSelectedCompanyDatabase() {
    // Current POS Till Settings/login key, plus the shared API configuration key.
    const keys = [
        'legend_systems_pos_company',
        'legend_systems_company_database',
        'companyDatabase',
        'company_database',
        'BACKOFFICE_COMPANY_DATABASE'
    ];

    for (const storage of [sessionStorage, localStorage]) {
        for (const key of keys) {
            try {
                const value = (storage.getItem(key) || '').trim();
                if (value) return value;
            } catch { }
        }
    }

    // Fallback to the parent POS window when this page is hosted in an iframe.
    try {
        const host = window.parent !== window ? window.parent : window;
        const value =
            host.POS_COMPANY_DATABASE ||
            host.BACKOFFICE_COMPANY_DATABASE ||
            host.BackOfficeAuth?.companyDatabase ||
            host.BackOfficeAuth?.companyDatabaseName;

        if (value && String(value).trim()) return String(value).trim();
    } catch (error) {
        console.warn('Could not read company database from parent POS:', error);
    }

    return '';
}

function authHeaders() {
    const token = getStoredPosToken();
    const companyDatabase = getSelectedCompanyDatabase();

    if (!companyDatabase || !/^[A-Za-z0-9_]+$/.test(companyDatabase)) {
        throw new Error('Company database is not configured. Open Till Settings, enter the company database name, test the connection and save settings.');
    }

    const headers = {
        Accept: 'application/json',
        'X-Company': companyDatabase
    };

    if (token) headers.Authorization = `Bearer ${token}`;
    return headers;
}
function escapeHtml(v) { return String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
function normalizeCustomer(c) { const repCode = c.salesRepCode ?? c.SalesRepCode ?? c.sales_rep_code ?? c.SALESREP ?? c.salesrep ?? c.salesRep ?? c.SalesRep ?? c.repCode ?? c.RepCode ?? c.salesmanCode ?? c.SalesmanCode ?? c.salesman ?? c.Salesman ?? c.rep ?? c.Rep ?? c.agentCode ?? c.AgentCode ?? ''; const repDescription = c.salesRepDescription ?? c.SalesRepDescription ?? c.sales_rep_description ?? c.repDescription ?? c.RepDescription ?? c.salesRepName ?? c.SalesRepName ?? c.salesmanName ?? c.SalesmanName ?? ''; return { ...c, code: String(c.code ?? c.Code ?? c.customerCode ?? c.CustomerCode ?? ''), description: String(c.description ?? c.Description ?? c.customerName ?? c.CustomerName ?? ''), creditLimit: Number(c.creditLimit ?? c.CreditLimit ?? 0), balance: Number(c.balance ?? c.Balance ?? 0), salesRep: String(repCode), salesRepCode: String(repCode), salesRepDescription: String(repDescription) }; }
async function loadCustomers() {
    const tbody = document.getElementById('customerTableBody'); tbody.innerHTML = '<tr><td colspan="6" class="loadingCell" style="text-align:center;padding:30px">Loading customers...</td></tr>';
    const params = new URLSearchParams({ storeCode: STORE_CODE, page: String(currentPage), pageSize: String(pageSize), search: document.getElementById('customerSearch').value.trim() });
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/customers?${params}`, { headers: authHeaders() }); const text = await response.text(); let result; try { result = text ? JSON.parse(text) : {}; } catch { throw new Error(`Invalid API response (${response.status})`); }
        if (!response.ok) throw new Error(result.message || result.title || `HTTP ${response.status}`);
        customers = (Array.isArray(result) ? result : (result.data ?? result.Data ?? result.items ?? result.Items ?? [])).map(normalizeCustomer);
        const pg = result.pagination || result.Pagination || {}; totalRecords = Number(pg.totalRecords ?? pg.TotalRecords ?? result.totalRecords ?? result.TotalRecords ?? customers.length); totalPages = Math.max(1, Number(pg.totalPages ?? pg.TotalPages ?? Math.ceil(totalRecords / pageSize))); currentPage = Number(pg.page ?? pg.Page ?? currentPage); renderCustomers();
    } catch (e) { console.error('Customer lookup API error:', e); tbody.innerHTML = `<tr><td colspan="6" style="text-align:center;padding:30px;color:var(--pos-red-ink,#ff9b9b)">Unable to load customers: ${escapeHtml(e.message)}</td></tr>`; document.getElementById('customerEmpty').style.display = 'none'; document.getElementById('customerCount').textContent = 'Error'; document.getElementById('pageInfo').textContent = ''; }
}
function renderCustomers() {
    const tbody = document.getElementById('customerTableBody'); tbody.innerHTML = customers.map(c => `<tr ondblclick="selectCustomer('${escapeJs(c.code)}')" title="Double-click to select"><td class="itemCode">${escapeHtml(c.code)}</td><td class="itemDescription" title="${escapeHtml(c.description)}">${escapeHtml(c.description)}</td><td class="numeric customerCredit">${currency(c.creditLimit)}</td><td class="numeric customerBalance">${currency(c.balance)}</td><td>${escapeHtml(c.salesRep)}</td><td class="actionCol" style="text-align:center"><button class="customerSelectBtn" onclick="event.stopPropagation();selectCustomer('${escapeJs(c.code)}')">Select</button></td></tr>`).join('');
    document.getElementById('customerEmpty').style.display = customers.length ? 'none' : 'flex'; document.getElementById('customerCount').textContent = totalRecords.toLocaleString() + ' customers'; const start = (currentPage - 1) * pageSize; const end = Math.min(start + pageSize, totalRecords); document.getElementById('pageInfo').textContent = totalRecords ? `Showing ${start + 1}–${end} of ${totalRecords} customers` : 'Showing 0–0 of 0 customers';
    document.getElementById('firstPage').disabled = currentPage === 1; document.getElementById('prevPage').disabled = currentPage === 1; document.getElementById('nextPage').disabled = currentPage >= totalPages; document.getElementById('lastPage').disabled = currentPage >= totalPages;
    let from = Math.max(1, currentPage - 2), to = Math.min(totalPages, from + 4); from = Math.max(1, to - 4); document.getElementById('pageNumbers').innerHTML = Array.from({ length: Math.max(0, to - from + 1) }, (_, i) => from + i).map(p => `<button class="${p === currentPage ? 'active' : ''}" onclick="goPage(${p})">${p}</button>`).join('');
}
function escapeJs(v) { return String(v).replace(/\\/g, '\\\\').replace(/'/g, "\\'"); }
function goPage(page) { currentPage = Math.max(1, Math.min(totalPages, page)); loadCustomers(); }
function filterCustomers() { clearTimeout(searchTimer); currentPage = 1; searchTimer = setTimeout(loadCustomers, 250); }
function selectCustomer(code) { const c = customers.find(x => x.code === code); if (!c) return; const payload = { type: 'BACKOFFICE_POS_CUSTOMER_SELECTED', customer: { ...c, code: c.code, description: c.description, creditLimit: c.creditLimit, balance: c.balance, salesRep: c.salesRep, salesRepCode: c.salesRepCode, salesRepDescription: c.salesRepDescription } }; if (window.parent && window.parent !== window) window.parent.postMessage(payload, '*'); else if (window.opener && !window.opener.closed) { window.opener.postMessage(payload, '*'); window.close(); } }
function closeCustomerLookupPage() { if (window.parent && window.parent !== window && typeof window.parent.closeCustomerLookup === 'function') window.parent.closeCustomerLookup(); else if (window.opener && !window.opener.closed) window.close(); }
document.getElementById('customerSearch').addEventListener('input', filterCustomers); document.getElementById('clearSearch').addEventListener('click', () => { document.getElementById('customerSearch').value = ''; filterCustomers(); }); document.getElementById('pageSize').addEventListener('change', e => { pageSize = Number(e.target.value); currentPage = 1; loadCustomers(); }); document.getElementById('firstPage').addEventListener('click', () => goPage(1)); document.getElementById('prevPage').addEventListener('click', () => goPage(currentPage - 1)); document.getElementById('nextPage').addEventListener('click', () => goPage(currentPage + 1)); document.getElementById('lastPage').addEventListener('click', () => goPage(totalPages)); loadCustomers();
