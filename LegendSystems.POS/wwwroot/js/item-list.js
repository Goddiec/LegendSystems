// BackOffice POS Item Lookup API
const API_BASE_URL = (window.POSApi?.baseUrl || sessionStorage.getItem('legend_systems_pos_api') || 'https://localhost:7361');
const STORE_CODE = sessionStorage.getItem('legend_systems_pos_store') || '';
let currentPage = 1, pageSize = 10, filteredItems = [], totalRecords = 0, totalPages = 1, searchTimer = null;
const currency = value => 'R' + Number(value || 0).toLocaleString('en-ZA', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
function getStoredPosToken() {
    const keys = ['legend_systems_pos_token', 'access_token', 'accessToken', 'jwtToken', 'token'];
    for (const key of keys) {
        const token = sessionStorage.getItem(key) || localStorage.getItem(key);
        if (token && token.trim()) return token.trim();
    }
    for (const storage of [sessionStorage, localStorage]) {
        for (const key of ['legend_systems_pos_auth', 'auth', 'user', 'loginData']) {
            try {
                const value = JSON.parse(storage.getItem(key) || '{}');
                const token = value.token || value.accessToken || value.access_token || value.jwt;
                if (token) return token;
            } catch { }
        }
    }
    return '';
}
function getCompanyDatabase() {
    // The POS startup/login flow stores the active database under this key.
    const keys = ['legend_systems_pos_company', 'companyDatabase', 'company_database'];

    for (const storage of [sessionStorage, localStorage]) {
        for (const key of keys) {
            try {
                const value = (storage.getItem(key) || '').trim();
                if (value) return value;
            } catch (error) {
                console.warn(`Unable to read ${key} from storage.`, error);
            }
        }
    }

    // Fallback for lookup pages opened inside the main POS window.
    try {
        return String(
            window.parent?.POS_COMPANY_DATABASE ||
            window.parent?.companyDatabase ||
            window.parent?.BackOfficeAuth?.companyDatabase ||
            ''
        ).trim();
    } catch {
        return '';
    }
}

function authHeaders() {
    const token = getStoredPosToken();
    const companyDatabase = getCompanyDatabase();

    if (!companyDatabase || !/^[A-Za-z0-9_]{1,64}$/.test(companyDatabase)) {
        throw new Error('Company database is not configured. Please check Till Settings and restart the POS.');
    }

    const headers = {
        Accept: 'application/json',
        'Content-Type': 'application/json',
        'X-Company': companyDatabase
    };

    if (token) headers.Authorization = `Bearer ${token}`;
    return headers;
}
function normalizeItem(i) {
    return {
        code: String(i.itemCode ?? i.ItemCode ?? i.code ?? i.Code ?? i.item_code ?? ''),
        description: String(i.description ?? i.Description ?? i.description_1 ?? i.Description_1 ?? ''),
        onHand: Number(i.onHand ?? i.OnHand ?? i.qtyOnHand ?? i.QtyOnHand ?? i.stockOnHand ?? i.StockOnHand ?? 0),
        available: Number(i.available ?? i.Available ?? i.availableQty ?? i.AvailableQty ?? i.qtyAvailable ?? i.QtyAvailable ?? 0),
        price: Number(i.sellingIncl1 ?? i.SellingIncl1 ?? i.selling_incl_1 ?? i.Selling_Incl_1 ?? i.price ?? i.Price ?? i.sellingPrice ?? i.SellingPrice ?? 0)
    };
}
function escapeHtml(v) { return String(v).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
async function loadItems() {
    const q = document.getElementById('itemSearch').value.trim();
    const tbody = document.getElementById('itemTableBody');
    tbody.innerHTML = '<tr><td colspan="6" class="loadingCell">Loading items...</td></tr>';
    try {
        const params = new URLSearchParams({ storeCode: STORE_CODE, search: q, page: String(currentPage), pageSize: String(pageSize) });
        const response = await fetch(`${API_BASE_URL}/api/pos/items/lookup?${params}`, { headers: authHeaders() });
        const text = await response.text();
        let result;
        try { result = text ? JSON.parse(text) : {}; } catch { throw new Error(`Invalid API response (${response.status})`); }
        if (!response.ok) throw new Error(result.message || result.title || `HTTP ${response.status}`);
        const data = Array.isArray(result) ? result : (result.data ?? result.Data ?? result.items ?? result.Items ?? []);
        filteredItems = data.map(normalizeItem).filter(i => i.code);
        const pg = result.pagination || result.Pagination || {};
        totalRecords = Number(pg.totalRecords ?? pg.TotalRecords ?? result.totalRecords ?? result.TotalRecords ?? filteredItems.length);
        totalPages = Math.max(1, Number(pg.totalPages ?? pg.TotalPages ?? Math.ceil(totalRecords / pageSize)));
        currentPage = Number(pg.page ?? pg.Page ?? currentPage);
        renderItems();
    } catch (e) {
        console.error('Item lookup API error:', e);
        tbody.innerHTML = `<tr><td colspan="6" class="loadingCell errorCell">Unable to load items: ${escapeHtml(e.message)}</td></tr>`;
        document.getElementById('itemEmpty').style.display = 'none';
        document.getElementById('itemCount').textContent = 'Error';
        document.getElementById('pageInfo').textContent = '';
    }
}
function renderItems() {
    const tbody = document.getElementById('itemTableBody');
    tbody.innerHTML = filteredItems.map(item => `
        <tr ondblclick="selectItem('${escapeHtml(item.code)}')" title="Double-click to add this item">
            <td class="itemCode">${escapeHtml(item.code)}</td>
            <td class="itemDescription" title="${escapeHtml(item.description)}">${escapeHtml(item.description)}</td>
            <td class="numeric stockQty ${item.onHand <= 10 ? 'stockLow' : ''}">${item.onHand.toLocaleString()}</td>
            <td class="numeric stockQty stockAvailable">${item.available.toLocaleString()}</td>
            <td class="numeric">${currency(item.price)}</td>
            <td class="actionCol" style="text-align:center"><button class="itemSelectBtn" onclick="selectItem('${escapeHtml(item.code)}')">Select</button></td>
        </tr>`).join('');
    document.getElementById('itemEmpty').style.display = filteredItems.length ? 'none' : 'flex';
    document.getElementById('itemCount').textContent = totalRecords + ' items';
    document.getElementById('pageInfo').textContent = totalRecords ? `Showing ${(currentPage - 1) * pageSize + 1}–${Math.min(currentPage * pageSize, totalRecords)} of ${totalRecords} items` : 'Showing 0–0 of 0 items';
    document.getElementById('firstPage').disabled = currentPage === 1;
    document.getElementById('prevPage').disabled = currentPage === 1;
    document.getElementById('nextPage').disabled = currentPage >= totalPages;
    document.getElementById('lastPage').disabled = currentPage >= totalPages;
    const numbers = document.getElementById('pageNumbers');
    let from = Math.max(1, currentPage - 2), to = Math.min(totalPages, from + 4); from = Math.max(1, to - 4);
    numbers.innerHTML = Array.from({ length: Math.max(0, to - from + 1) }, (_, k) => from + k).map(p => `<button class="${p === currentPage ? 'active' : ''}" onclick="goPage(${p})">${p}</button>`).join('');
}
function goPage(page) { currentPage = Math.max(1, Math.min(totalPages, page)); loadItems(); }
function filterItems() { clearTimeout(searchTimer); currentPage = 1; searchTimer = setTimeout(loadItems, 250); }
function selectItem(code) {
    const item = filteredItems.find(i => i.code === code);
    if (!item) return;
    const payload = { type: 'BACKOFFICE_POS_ITEM_SELECTED', item: { code: item.code, description: item.description, price: item.price, onHand: item.onHand, available: item.available } };
    if (window.parent && window.parent !== window) window.parent.postMessage(payload, '*');
    else if (window.opener && !window.opener.closed) { window.opener.postMessage(payload, '*'); window.close(); }
}
document.getElementById('itemSearch').addEventListener('input', filterItems);
document.getElementById('clearSearch').addEventListener('click', () => { document.getElementById('itemSearch').value = ''; filterItems(); });
document.getElementById('pageSize').addEventListener('change', e => { pageSize = Number(e.target.value); currentPage = 1; loadItems(); });
document.getElementById('firstPage').addEventListener('click', () => goPage(1));
document.getElementById('prevPage').addEventListener('click', () => goPage(currentPage - 1));
document.getElementById('nextPage').addEventListener('click', () => goPage(currentPage + 1));
document.getElementById('lastPage').addEventListener('click', () => goPage(totalPages));
function closeItemLookupPage() { if (window.parent && window.parent !== window && typeof window.parent.closeItemLookup === 'function') window.parent.closeItemLookup(); else if (window.opener && !window.opener.closed) window.close(); }
loadItems();
