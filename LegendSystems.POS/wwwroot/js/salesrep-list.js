// BackOffice POS Sales Representative Lookup
const API_BASE_URL = (window.POSApi?.baseUrl || sessionStorage.getItem('legend_systems_pos_api') || 'https://localhost:7361');
let currentPage = 1, pageSize = 10, salesReps = [], totalRecords = 0, totalPages = 1, searchTimer = null, selectedRep = null;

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
        'X-Company': companyDatabase
    };

    if (token) headers.Authorization = `Bearer ${token}`;
    return headers;
}
function escapeHtml(v) { return String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
function getRepCode(r) { return String(r.code ?? r.Code ?? r.employeeCode ?? r.EmployeeCode ?? r.repCode ?? r.RepCode ?? ''); }
function getRepDescription(r) { return String(r.description ?? r.Description ?? r.name ?? r.Name ?? r.employeeName ?? r.EmployeeName ?? ''); }

async function loadSalesReps() {
    const tbody = document.getElementById('repTableBody');
    tbody.innerHTML = '<tr><td colspan="3" class="loadingCell" style="text-align:center;padding:30px">Loading sales representatives...</td></tr>';
    const q = new URLSearchParams({ page: String(currentPage), pageSize: String(pageSize), search: document.getElementById('repSearch').value.trim() });
    try {
        const response = await fetch(`${API_BASE_URL}/api/pos/sales-reps?${q}`, { headers: authHeaders() });
        const text = await response.text();
        let result;
        try { result = text ? JSON.parse(text) : {}; } catch { throw new Error(`Invalid API response (${response.status})`); }
        if (!response.ok) throw new Error(result.message || result.title || `HTTP ${response.status}`);
        salesReps = Array.isArray(result) ? result : (result.data ?? result.Data ?? result.items ?? result.Items ?? []);
        const pg = result.pagination || result.Pagination || {};
        totalRecords = Number(pg.totalRecords ?? pg.TotalRecords ?? result.totalRecords ?? result.TotalRecords ?? salesReps.length);
        totalPages = Math.max(1, Number(pg.totalPages ?? pg.TotalPages ?? Math.ceil(totalRecords / pageSize)));
        currentPage = Number(pg.page ?? pg.Page ?? currentPage);
        renderSalesReps();
    } catch (e) {
        console.error('Sales representative lookup API error:', e);
        tbody.innerHTML = `<tr><td colspan="3" style="text-align:center;padding:30px;color:var(--pos-red-ink,#ff9b9b)">Unable to load sales representatives: ${escapeHtml(e.message)}</td></tr>`;
        document.getElementById('repEmpty').style.display = 'none';
        document.getElementById('repCount').textContent = 'Error';
        document.getElementById('repPageInfo').textContent = '';
    }
}
function renderSalesReps() {
    const tbody = document.getElementById('repTableBody');
    tbody.innerHTML = salesReps.map((r, i) => `<tr data-index="${i}" ondblclick="selectSalesRep(${i})"><td class="itemCode">${escapeHtml(getRepCode(r))}</td><td class="itemDescription">${escapeHtml(getRepDescription(r))}</td><td class="actionCol" style="text-align:center"><button class="itemSelectBtn" onclick="selectSalesRep(${i})">Select</button></td></tr>`).join('');
    document.getElementById('repEmpty').style.display = salesReps.length ? 'none' : 'flex';
    document.getElementById('repCount').textContent = `${totalRecords.toLocaleString()} representatives`;
    document.getElementById('repPageInfo').textContent = totalRecords ? `Showing ${(currentPage - 1) * pageSize + 1}–${Math.min(currentPage * pageSize, totalRecords)} of ${totalRecords} representatives` : 'Showing 0–0 of 0 representatives';
    document.getElementById('repFirst').disabled = currentPage === 1;
    document.getElementById('repPrev').disabled = currentPage === 1;
    document.getElementById('repNext').disabled = currentPage >= totalPages;
    document.getElementById('repLast').disabled = currentPage >= totalPages;
    const numbers = document.getElementById('repPageNumbers');
    let from = Math.max(1, currentPage - 2), to = Math.min(totalPages, from + 4); from = Math.max(1, to - 4);
    numbers.innerHTML = Array.from({ length: Math.max(0, to - from + 1) }, (_, k) => from + k).map(p => `<button class="${p === currentPage ? 'active' : ''}" onclick="goRepPage(${p})">${p}</button>`).join('');
}
function goRepPage(page) { currentPage = Math.max(1, Math.min(totalPages, page)); selectedRep = null; loadSalesReps(); }
function selectSalesRep(index) {
    selectedRep = salesReps[index];
    document.querySelectorAll('#repTableBody tr').forEach(row => row.classList.remove('selected'));
    document.querySelector(`#repTableBody tr[data-index="${index}"]`)?.classList.add('selected');
    const rep = { code: getRepCode(selectedRep), description: getRepDescription(selectedRep) };
    window.parent.postMessage({ type: 'BACKOFFICE_POS_SALESREP_SELECTED', salesRep: rep }, '*');
}
function closeSalesRepLookupPage() { window.parent.postMessage({ type: 'BACKOFFICE_POS_SALESREP_CLOSE' }, '*'); }
document.getElementById('repSearch').addEventListener('input', () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => { currentPage = 1; selectedRep = null; loadSalesReps(); }, 250); });
document.getElementById('clearRepSearch').addEventListener('click', () => { document.getElementById('repSearch').value = ''; currentPage = 1; selectedRep = null; loadSalesReps(); });
document.getElementById('repPageSize').addEventListener('change', e => { pageSize = Number(e.target.value); currentPage = 1; loadSalesReps(); });
document.getElementById('repFirst').addEventListener('click', () => goRepPage(1));
document.getElementById('repPrev').addEventListener('click', () => goRepPage(currentPage - 1));
document.getElementById('repNext').addEventListener('click', () => goRepPage(currentPage + 1));
document.getElementById('repLast').addEventListener('click', () => goRepPage(totalPages));
document.addEventListener('keydown', e => { if (e.key === 'Escape') closeSalesRepLookupPage(); });
loadSalesReps();
