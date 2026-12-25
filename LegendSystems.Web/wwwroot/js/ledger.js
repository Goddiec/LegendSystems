(() => {
    'use strict';
    const root = document.getElementById('ledgerPage');
    if (!root || root.dataset.apiReady === '1') return;
    root.dataset.apiReady = '1';

    // Use the central API configuration from the host application.
    // Ledger can be displayed inside a same-origin iframe/modal.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== 'function' ||
        typeof API_HOST.getApiHeaders !== 'function') {
        throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded before ledger.js.");
    }

    const API_BASE = API_HOST.apiUrl('api').replace(/\/+$/, '');
    const API_ORIGIN = API_BASE.replace(/\/api$/i, '');
    const API = `${API_ORIGIN}/api/ledger-details`;
    console.info('[LEDGER] Script started', { page: location.href, apiBase: API, time: new Date().toISOString() });
    const $ = id => document.getElementById(id);
    const state = { rows: [], index: -1, currentId: null, currentNumber: '', currentStore: '', isNew: false, busy: 0, initialRelease: null, lookups: null, periods: [] };
    const overlay = $('ledgerLoadingOverlay');
    const message = $('ledgerLoadingMessage');
    const page = root;

    function busyStart(text) {
        state.busy++;
        if (message) message.textContent = text || 'Please wait...';
        if (overlay) { overlay.classList.add('active'); overlay.setAttribute('aria-hidden', 'false'); }
        page.inert = true; page.setAttribute('aria-busy', 'true');
        let ended = false;
        return () => { if (ended) return; ended = true; state.busy = Math.max(0, state.busy - 1); if (!state.busy) { overlay?.classList.remove('active'); overlay?.setAttribute('aria-hidden', 'true'); page.inert = false; page.removeAttribute('aria-busy'); } };
    }
    async function api(path, options = {}, useStoresRoute = false, endpointBase = API) {
        const method = (options.method || 'GET').toUpperCase();
        const url = useStoresRoute ? `${API_ORIGIN}/api/stores` : endpointBase + path;
        const requestId = `ledger-${Date.now()}-${Math.random().toString(16).slice(2, 8)}`;
        const headers = API_HOST.getApiHeaders({
            ...(options.body && !(options.body instanceof FormData)
                ? { 'Content-Type': 'application/json' }
                : {}),
            ...(options.headers || {})
        });
        console.groupCollapsed(`[LEDGER API] ${method} ${url}`);
        console.info('Request ID:', requestId);
        console.groupEnd();
        let response;
        try {
            response = await API_HOST.apiFetch(url, { ...options, mode: 'cors', headers });
        } catch (error) {
            console.error('[LEDGER API] Network/CORS/TLS failure', { requestId, method, url, error });
            throw new Error(`Cannot reach the BackOffice API at ${API_ORIGIN}. Check that the API is running, HTTPS certificate is trusted, and CORS allows ${location.origin}. Browser detail: ${error.message}`);
        }
        const raw = await response.text();
        let data = {};
        try { data = raw ? JSON.parse(raw) : {}; } catch { data = { message: raw }; }
        console.info('[LEDGER API] Response', { requestId, method, url, status: response.status, statusText: response.statusText, body: data });
        if (!response.ok) {
            const detail = data.message || data.title || raw || response.statusText;
            throw new Error(`API ${method} ${url} returned HTTP ${response.status}: ${detail}`);
        }
        return data;
    }

    const val = (id) => ($(id)?.value ?? '').trim();
    const set = (id, v) => { const e = $(id); if (e) e.value = v == null ? '' : String(v); };
    const pick = (obj, ...names) => { for (const n of names) { if (obj && obj[n] !== undefined && obj[n] !== null) return obj[n]; const k = Object.keys(obj || {}).find(x => x.toLowerCase() === n.toLowerCase()); if (k) return obj[k]; } return ''; };
    function toDbBoolean(value) {
        if (value === true || value === 1) return true;
        if (value === false || value === 0 || value === null || value === undefined) return false;
        const normalized = String(value).trim().toLowerCase();
        return ['1', 'true', 'yes', 'y', 'on', 'blocked'].includes(normalized);
    }
    function fillSelect(el, rows, placeholder, valueKey = 'code', textKey = 'description', selected = '') {
        if (!el) return; el.innerHTML = ''; if (placeholder) { const o = document.createElement('option'); o.value = ''; o.textContent = placeholder; el.appendChild(o); }
        (rows || []).forEach(r => { const o = document.createElement('option'); o.value = pick(r, valueKey); const code = String(pick(r, valueKey) || '').trim(); const description = String(pick(r, textKey) || '').trim(); o.textContent = el.id === 'financialCategory' ? (code && description ? `${code} - ${description}` : (description || code)) : (description || code); el.appendChild(o); });
        if (selected !== undefined && selected !== null) el.value = String(selected);
    }
    function setStatus(text) { if ($('ledgerStatus')) $('ledgerStatus').textContent = text; }
    function updateNavigation() { const at = state.index; for (const [a, disabled] of [['first', at <= 0], ['previous', at <= 0], ['next', at < 0 || at >= state.rows.length - 1], ['last', at < 0 || at >= state.rows.length - 1]]) { const b = root.querySelector(`[data-action="${a}"]`); if (b) b.disabled = disabled; } const del = root.querySelector('[data-action="delete"]'); if (del) del.disabled = state.isNew || !state.currentId; }
    function accountNumber() { return (val('mainAccount') + val('subAccount')).toUpperCase(); }
    function syncNumberInputs() { set('mainAccount', val('mainAccount').toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, 4)); set('subAccount', val('subAccount').toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, 3)); }
    function periodNumber(period, index) {
        return Number(pick(period, 'PeriodNumber', 'periodNumber')) || index + 1;
    }

    function periodLabel(period, index) {
        const number = periodNumber(period, index);
        // Period names come from tblledgerparameters via PeriodController.
        // Do not infer month names or hardcode a January-December sequence here.
        const description = String(pick(period, 'Description', 'description') || '').trim();
        return description || `Period ${number}`;
    }

    function getLedgerCurrencySettings() {
        const parameters = window.parent?.BackOfficeParameters || window.BackOfficeParameters || {};
        const getValue = name => {
            const key = Object.keys(parameters).find(k => k.toLowerCase() === name.toLowerCase());
            return key ? parameters[key] : '';
        };
        return {
            symbol: String(getValue('CurrencySymbol') || 'R').trim(),
            culture: String(getValue('culture_info') || 'en-ZA').trim()
        };
    }

    function money(value) {
        const amount = Number(value ?? 0);
        const settings = getLedgerCurrencySettings();
        const safeAmount = Number.isFinite(amount) ? amount : 0;
        let formatted;
        try {
            formatted = new Intl.NumberFormat(settings.culture || 'en-ZA', {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(safeAmount);
        } catch {
            formatted = new Intl.NumberFormat('en-ZA', {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(safeAmount);
        }
        return `${settings.symbol || ''}${settings.symbol ? ' ' : ''}${formatted}`;
    }

    function clearBalanceTotals() {
        if ($('totalThisBalance')) $('totalThisBalance').textContent = money(0);
        if ($('totalLastBalance')) $('totalLastBalance').textContent = money(0);
    }

    function renderBalanceRows(data = {}) {
        const body = $('balanceRows');
        if (!body) return;

        // The API may return either { data: { BalanceThis01: ... } } or
        // { data: [{ BalanceThis01: ... }] }. Normalize both responses.
        const record = Array.isArray(data) ? (data[0] || {}) : (data || {});
        body.innerHTML = '';

        let thisTotal = 0;
        let lastTotal = 0;
        const periods = state.periods || [];

        periods.forEach((period, index) => {
            const number = periodNumber(period, index);
            const suffix = String(number).padStart(2, '0');
            const thisValue = Number(pick(record, `BalanceThis${suffix}`) || 0);
            const lastValue = Number(pick(record, `BalanceLast${suffix}`) || 0);
            thisTotal += thisValue;
            lastTotal += lastValue;

            const tr = document.createElement('tr');
            const labelCell = document.createElement('td');
            labelCell.className = 'period-name';
            labelCell.textContent = periodLabel(period, index);
            tr.appendChild(labelCell);

            for (const amount of [thisValue, lastValue]) {
                const td = document.createElement('td');
                td.textContent = money(amount);
                td.style.textAlign = 'right';

                // Highlight only non-zero period values. The Totals row is
                // rendered separately below and is intentionally untouched.
                if (Number.isFinite(amount) && amount !== 0) {
                    td.style.fontWeight = '700';
                    td.style.color = '#155eef';
                }

                tr.appendChild(td);
            }
            body.appendChild(tr);
        });

        if (!periods.length) {
            const tr = document.createElement('tr');
            const td = document.createElement('td');
            td.colSpan = 3;
            td.textContent = 'No financial periods are configured.';
            td.style.textAlign = 'center';
            tr.appendChild(td);
            body.appendChild(tr);
        }

        if ($('totalThisBalance')) $('totalThisBalance').textContent = money(thisTotal);
        if ($('totalLastBalance')) $('totalLastBalance').textContent = money(lastTotal);
    }

    function normalizeStoreCode(store) {
        // Store options display as "001 - BitDenver"; the database stores only "001".
        return String(store || '').trim().split(/\s*[-–—]\s*/)[0].trim().slice(0, 3).toUpperCase();
    }

    async function loadAccountBalances(number = state.currentNumber, store = state.currentStore) {
        // Match the legacy ledger key exactly: Main Account + Sub Account, plus the 3-char store code.
        const accountNumber = (String(val('mainAccount') || '').trim() + String(val('subAccount') || '').trim()).toUpperCase() || String(number || '').trim().toUpperCase();
        const storeCode = normalizeStoreCode(store || val('ledgerStore'));
        if (!accountNumber || !storeCode) {
            renderBalanceRows({});
            return;
        }

        try {
            const response = await api(`/balances?number=${encodeURIComponent(accountNumber)}&store=${encodeURIComponent(storeCode)}`);
            const data = response.data ?? response;
            renderBalanceRows(data);
            console.info('[LEDGER] Account balances loaded', {
                number: accountNumber,
                store: storeCode,
                response
            });
        } catch (error) {
            renderBalanceRows({});
            console.error('[LEDGER] Could not load account balances:', error);
            setStatus(`BALANCE ERROR: ${error.message}`);
        }
    }

    function loadBudgetRows(data = {}) {
        const body = $('budgetRows');
        if (!body) return;
        body.innerHTML = '';

        const periods = state.periods || [];
        periods.forEach((period, index) => {
            const tr = document.createElement('tr');
            const td = document.createElement('td');
            td.className = 'period-name';
            td.textContent = periodLabel(period, index);
            tr.appendChild(td);

            for (const [i, prefix] of ['BudgetThis', 'BudgetLast', 'BudgetNext'].entries()) {
                const cell = document.createElement('td');
                const input = document.createElement('input');
                input.type = 'number';
                input.step = '.01';
                input.min = '0';
                input.className = 'l-budget-edit';
                input.dataset.column = String(i);
                input.dataset.dbcolumn = prefix + String(Number(pick(period, 'PeriodNumber', 'periodNumber') || index + 1)).padStart(2, '0');
                input.value = Number(pick(data, input.dataset.dbcolumn) || 0).toFixed(2);
                input.addEventListener('input', recalcBudgets);
                cell.appendChild(input);
                tr.appendChild(cell);
            }
            body.appendChild(tr);
        });

        if (!periods.length) {
            const tr = document.createElement('tr');
            const td = document.createElement('td');
            td.colSpan = 4;
            td.textContent = 'No financial periods are configured.';
            td.style.textAlign = 'center';
            tr.appendChild(td);
            body.appendChild(tr);
        }

        recalcBudgets();
    }
    function recalcBudgets() { const body = $('budgetRows'); if (!body) return; const totals = [0, 0, 0]; body.querySelectorAll('input').forEach(i => totals[Number(i.dataset.column)] += Number(i.value) || 0);['totalCurrentBudget', 'totalPreviousBudget', 'totalFutureBudget'].forEach((id, i) => { if ($(id)) $(id).textContent = totals[i].toLocaleString('en-ZA', { minimumFractionDigits: 2, maximumFractionDigits: 2 }); }); }
    function setFormEnabled(enabled) {
        root.querySelectorAll('input,select,textarea').forEach(e => {
            if (e.id === 'ledgerSearch') return;
            // Account number components are editable only while creating a new account.
            if (e.id === 'mainAccount' || e.id === 'subAccount') {
                e.disabled = !enabled || !state.isNew;
                return;
            }
            e.disabled = !enabled;
        });
        root.querySelectorAll('[data-action="save"],[data-action="add"],[data-action="reject"],[data-action="delete"]').forEach(b => b.disabled = !enabled);
    }
    function clearForm() { renderBalanceRows({});['mainAccount', 'subAccount', 'accountName', 'accountDescription', 'ledgerNotes'].forEach(id => set(id, ''));['ledgerBlocked', 'sendToStores'].forEach(id => { if ($(id)) $(id).checked = false; });['financialCategory', 'subCategory', 'lastCategory', 'taxCode'].forEach(id => set(id, '')); loadBudgetRows({}); }
    function readBudgets() { const result = {}; root.querySelectorAll('#budgetRows input[data-dbcolumn]').forEach(i => { result[i.dataset.dbcolumn] = Number(i.value) || 0; }); return result; }
    function payload() {
        // New accounts construct Number from Main Account + Sub Account.
        // Existing accounts preserve the exact Number loaded from tblledger.
        if (state.isNew) syncNumberInputs();
        const mainAccount = val('mainAccount');
        const subAccount = val('subAccount');
        const fullNumber = state.isNew
            ? `${mainAccount}${subAccount}`.toUpperCase()
            : String(state.currentNumber || '').trim().toUpperCase();
        return {
            mainAccount,
            subAccount,
            number: fullNumber,
            description: val('accountDescription') || val('accountName'),
            store: state.isNew ? val('ledgerStore') : (state.currentStore || val('ledgerStore')),
            category: val('financialCategory'),
            subCategory: val('subCategory'),
            lastCategory: val('lastCategory'),
            defaultTax: val('taxCode'),
            taxType: val('taxCode'),
            blocked: $('ledgerBlocked')?.checked || false,
            sendToStore: $('sendToStores')?.checked || false,
            status: 1,
            budgets: readBudgets()
        };
    }
    async function loadDetails(id) {
        const end = busyStart('Loading ledger account details...'); try {
            const r = await api(`/details?id=${encodeURIComponent(id)}&store=${encodeURIComponent(val("ledgerStore"))}`); const d = r.data || {}; state.currentId = Number(pick(d, 'ID', 'id')); state.isNew = false;
            const number = String(pick(d, 'Number', 'number') || '').trim().toUpperCase();
            state.currentNumber = number;
            state.currentStore = String(pick(d, 'Store', 'store') || '').trim();
            const blockedValue = pick(d, 'Blocked', 'blocked', 'Block', 'block');
            const sendToStoreValue = pick(d, 'SendToStore', 'sendToStore');
            set('mainAccount', number.slice(0, 4));
            set('subAccount', number.slice(4, 7));
            set('accountName', pick(d, 'SubDescription', 'SubAccountName') || pick(d, 'Description', 'description'));
            set('accountDescription', pick(d, 'Description', 'description'));
            set('ledgerStore', pick(d, 'Store', 'store'));
            if ($('ledgerBlocked')) $('ledgerBlocked').checked = toDbBoolean(blockedValue);
            if ($('sendToStores')) $('sendToStores').checked = toDbBoolean(sendToStoreValue);
            console.info('[LEDGER] Loaded account flags from database', {
                id: state.currentId,
                number,
                blockedRaw: blockedValue,
                blockedChecked: $('ledgerBlocked')?.checked,
                sendToStoreRaw: sendToStoreValue,
                sendToStoreChecked: $('sendToStores')?.checked
            });
            set('financialCategory', pick(d, 'Category', 'category')); syncAccountTypeFromCategory(pick(d, 'Category', 'category')); set('subCategory', pick(d, 'SubCategory', 'subCategory')); set('lastCategory', pick(d, 'LastCategory', 'lastCategory')); set('taxCode', pick(d, 'DefaultTax', 'defaultTax')); set('ledgerNotes', pick(d, 'Notes', 'notes')); loadBudgetRows(d); await loadAccountBalances(number, state.currentStore); setFormEnabled(true); setStatus(`● ${number} — ${pick(d, 'Description', 'description')}`); updateNavigation();
        } finally { end(); }
    }
    async function loadDetailsByComposite(number, store) {
        const end = busyStart('Reloading saved ledger account...');
        try {
            const r = await api(`/details?number=${encodeURIComponent(number)}&store=${encodeURIComponent(store)}`);
            const d = r.data || {};
            state.currentId = Number(pick(d, 'ID', 'id')) || null;
            state.isNew = false;
            const loadedNumber = String(pick(d, 'Number', 'number') || number).trim().toUpperCase();
            state.currentNumber = loadedNumber;
            state.currentStore = String(pick(d, 'Store', 'store') || store).trim();
            set('mainAccount', loadedNumber.slice(0, 4));
            set('subAccount', loadedNumber.slice(4, 7));
            set('accountName', pick(d, 'SubDescription', 'SubAccountName') || pick(d, 'Description', 'description'));
            set('accountDescription', pick(d, 'Description', 'description'));
            set('ledgerStore', pick(d, 'Store', 'store') || store);
            if ($('ledgerBlocked')) $('ledgerBlocked').checked = toDbBoolean(pick(d, 'Blocked', 'blocked', 'Block', 'block'));
            if ($('sendToStores')) $('sendToStores').checked = toDbBoolean(pick(d, 'SendToStore', 'sendToStore'));
            set('financialCategory', pick(d, 'Category', 'category')); syncAccountTypeFromCategory(pick(d, 'Category', 'category'));
            set('subCategory', pick(d, 'SubCategory', 'subCategory')); set('lastCategory', pick(d, 'LastCategory', 'lastCategory'));
            set('taxCode', pick(d, 'DefaultTax', 'defaultTax')); set('ledgerNotes', pick(d, 'Notes', 'notes'));
            loadBudgetRows(d); await loadAccountBalances(loadedNumber, state.currentStore); setFormEnabled(true); updateNavigation();
            console.info('[LEDGER] Reloaded saved account by Number + Store', { id: state.currentId, number: loadedNumber, store });
        } finally { end(); }
    }
    async function loadList(search = '') { const end = busyStart('Loading ledger accounts...'); try { const store = val('ledgerStore'); const r = await api(`/list?storeCode=${encodeURIComponent(store)}&search=${encodeURIComponent(search)}`); state.rows = r.data || []; state.index = state.rows.length ? 0 : -1; if (state.index >= 0) await loadDetails(pick(state.rows[0], 'ID', 'id')); else { state.currentId = null; state.isNew = false; clearForm(); setStatus('● No ledger accounts found'); updateNavigation(); } } finally { end(); } }
    async function loadFinancialPeriods() {
        try {
            const response = await api('/current-year', {}, false, `${API_ORIGIN}/api/periods`);
            const data = response.data || {};
            state.periods = Array.isArray(data.periods) ? data.periods : [];
            console.info('[LEDGER] Financial periods loaded', {
                financialYear: data.financialYear,
                count: state.periods.length,
                periods: state.periods
            });
        } catch (error) {
            // A period configuration/API issue must not prevent the ledger itself
            // from opening. The page displays a clear empty-state message instead.
            state.periods = [];
            console.error('[LEDGER] Could not load financial periods:', error);
        }

        renderBalanceRows({});
        loadBudgetRows({});
    }

    async function loadLookups() {
        console.info('[LEDGER] Loading classification lookups and stores...');
        // Stores are supplied by the shared StoresController at GET /api/stores.
        // Its DTO returns Code, Alias, Description and DisplayName (not Name).
        const [l, s, vatResponse] = await Promise.all([
            api('/lookups'),
            api('/stores', {}, true),
            api('', {}, false, `${API_ORIGIN}/api/vat`)
        ]);
        state.lookups = l;
        fillSelect($('financialCategory'), l.categories, 'Select category');
        fillSelect($('subCategory'), l.subCategories, 'Select sub-category');
        fillSelect($('lastCategory'), l.lastCategories, 'Select last category');

        // Tax Processing is populated directly from GET /api/vat (VatController).
        const taxSelect = $('taxCode');
        const taxes = Array.isArray(vatResponse?.data) ? vatResponse.data : [];
        if (taxSelect) {
            taxSelect.innerHTML = '';
            const placeholder = document.createElement('option');
            placeholder.value = '';
            placeholder.textContent = taxes.length ? 'Select tax type' : 'No tax types available';
            taxSelect.appendChild(placeholder);
            taxes.forEach(tax => {
                const code = String(pick(tax, 'TaxCode', 'tax_code') || '').trim();
                const description = String(pick(tax, 'TaxDescription', 'tax_description') || '').trim();
                if (!code) return;
                const option = document.createElement('option');
                option.value = code;
                option.textContent = description ? `${code} - ${description}` : code;
                taxSelect.appendChild(option);
            });
        }
        const stores = Array.isArray(s.data) ? s.data : [];
        const storeSelect = $('ledgerStore');
        if (storeSelect) {
            // Show the store code together with its alias/description, e.g. 001 - BitDenver.
            storeSelect.innerHTML = '';
            stores.forEach(store => {
                const code = String(pick(store, 'code', 'Code') || '').trim();
                const alias = String(pick(store, 'alias', 'Alias') || '').trim();
                const description = String(pick(store, 'description', 'Description') || '').trim();
                const display = alias || description || String(pick(store, 'displayName', 'DisplayName') || '').trim();
                const option = document.createElement('option');
                option.value = code;
                option.textContent = code && display ? `${code} - ${display}` : (code || display);
                storeSelect.appendChild(option);
            });
            // No Select Store placeholder. Select the first store returned by tblmultistore.
            if (stores.length) {
                storeSelect.value = String(pick(stores[0], 'code', 'Code'));
                console.info('[LEDGER] Stores loaded', stores.map(x => ({
                    code: pick(x, 'code', 'Code'),
                    alias: pick(x, 'alias', 'Alias'),
                    description: pick(x, 'description', 'Description'),
                    optionText: `${String(pick(x, 'code', 'Code') || '').trim()} - ${String(pick(x, 'alias', 'Alias') || pick(x, 'description', 'Description') || '').trim()}`
                })));
            } else {
                storeSelect.innerHTML = '';
                console.warn('[LEDGER] Stores API returned no stores.');
            }
        }
    }
    function syncAccountTypeFromCategory(categoryValue = val('financialCategory')) {
        const code = String(categoryValue || '').trim().toUpperCase();
        const type = code.startsWith('I') ? 'income' : (code.startsWith('B') ? 'balance' : null);
        if (!type) return;
        const radio = root.querySelector(`input[name="accountType"][value="${type}"]`);
        if (radio) radio.checked = true;
        console.info('[LEDGER] Account type selected from category', { category: code, accountType: type });
    }
    async function navigate(action) { if (!state.rows.length) return; let i = state.index; if (action === 'first') i = 0; if (action === 'previous') i = Math.max(0, i - 1); if (action === 'next') i = Math.min(state.rows.length - 1, i + 1); if (action === 'last') i = state.rows.length - 1; if (i === state.index) return; state.index = i; await loadDetails(pick(state.rows[i], 'ID', 'id')); updateNavigation(); }
    async function save() {
        const isCreate = state.isNew;
        const p = payload();
        const fullNumber = p.number;

        console.group('[LEDGER] Save validation');
        console.info('Operation:', isCreate ? 'CREATE' : 'UPDATE');
        console.info('Main Account:', p.mainAccount);
        console.info('Sub Account:', p.subAccount);
        console.info('Number sent to API:', p.number);
        console.info('Store sent to API:', p.store);
        console.info('Current record ID (display/navigation only):', state.currentId);
        console.groupEnd();

        if (isCreate) {
            if (p.mainAccount.length !== 4 || p.subAccount.length !== 3) {
                alert('Main Account No. must contain exactly 4 characters and Sub Account No. must contain exactly 3 characters.');
                return;
            }
            if (fullNumber.length !== 7) {
                alert('The combined ledger account number must contain exactly 7 characters.');
                return;
            }
        } else if (!fullNumber || fullNumber.length !== 7 || !p.store) {
            alert('The original ledger account Number or Store is missing. Reload the account and try again.');
            return;
        }

        if (!p.description) { alert('Account description is required.'); return; }
        if (!p.store) { alert('Please select a store.'); return; }

        const end = busyStart(isCreate ? 'Creating ledger account...' : 'Updating ledger account...');
        try {
            // Create remains unchanged. Update identifies the record by Number + Store.
            const result = isCreate
                ? await api('/create', { method: 'POST', body: JSON.stringify(p) })
                : await api('/update', { method: 'PUT', body: JSON.stringify(p) });

            console.info('[LEDGER] Save succeeded', {
                operation: isCreate ? 'CREATE' : 'UPDATE',
                number: fullNumber,
                store: p.store,
                response: result
            });

            state.isNew = false;
            state.currentNumber = fullNumber;
            state.currentStore = p.store;

            await loadList('');
            const rowIndex = state.rows.findIndex(row =>
                String(pick(row, 'Number', 'number')).trim().toUpperCase() === fullNumber &&
                String(pick(row, 'Store', 'store')).trim() === p.store
            );
            if (rowIndex >= 0) state.index = rowIndex;

            await loadDetailsByComposite(fullNumber, p.store);
            setStatus(`● Saved ${fullNumber} successfully`);
        } catch (e) {
            console.error('[LEDGER] Save failed', { error: e, payload: p, number: fullNumber, store: p.store });
            setStatus(`SAVE ERROR: ${e.message}`);
            alert(e.message);
        } finally {
            end();
        }
    }
    async function add() { state.isNew = true; state.currentId = null; state.currentNumber = ''; state.currentStore = ''; state.index = -1; clearForm(); set('mainAccount', ''); set('subAccount', ''); setStatus('● New ledger account'); setFormEnabled(true); updateNavigation(); }
    async function remove() { if (state.isNew) return; const p = payload(); const number = String(state.currentNumber || '').trim().toUpperCase(); if (number.length !== 7 || !p.store) { alert('A valid account number and store are required.'); return; } if (!confirm(`Delete ledger account ${number} from store ${p.store}?`)) return; const end = busyStart('Deleting ledger account...'); try { await api(`/delete?number=${encodeURIComponent(number)}&store=${encodeURIComponent(p.store)}`, { method: 'DELETE' }); state.currentId = null; await loadList(''); } catch (e) { alert(e.message); } finally { end(); } }
    async function reject() { if (state.isNew) { state.isNew = false; state.currentNumber = ''; state.currentStore = ''; await loadList(''); return; } if (state.currentId) await loadDetails(state.currentId); }
    root.querySelectorAll('.l-tab').forEach(tab => tab.addEventListener('click', () => { root.querySelectorAll('.l-tab').forEach(t => { const active = t === tab; t.classList.toggle('active', active); t.setAttribute('aria-selected', String(active)); }); root.querySelectorAll('.l-panel').forEach(p => p.classList.toggle('active', p.id === 'panel-' + tab.dataset.tab)); }));
    root.querySelectorAll('[data-action]').forEach(btn => btn.addEventListener('click', async () => { const a = btn.dataset.action; try { if (a === 'close') { root.dispatchEvent(new CustomEvent('ledger:close', { bubbles: true })); return; } if (a === 'add') return add(); if (a === 'save') return save(); if (a === 'delete') return remove(); if (a === 'reject') return reject(); if (['first', 'previous', 'next', 'last'].includes(a)) return navigate(a); if (a === 'active-stores') { $('ledgerStore')?.focus(); return; } } catch (e) { console.error('[LEDGER]', e); alert(e.message); } }));
    $('ledgerStore')?.addEventListener('change', () => loadList(val('ledgerSearch')));
    $('financialCategory')?.addEventListener('change', () => syncAccountTypeFromCategory());
    $('ledgerSearch')?.addEventListener('keydown', e => { if (e.key === 'Enter') loadList(val('ledgerSearch')); });

    // Ledger account lookup: select an account in the popup and load it here.
    let ledgerLookupOverlay = null;

    function closeLedgerLookup() {
        if (!ledgerLookupOverlay) return;
        const frame = ledgerLookupOverlay.querySelector('iframe');
        if (frame) frame.src = 'about:blank';
        ledgerLookupOverlay.remove();
        ledgerLookupOverlay = null;
    }

    function openLedgerLookup() {
        if (ledgerLookupOverlay) {
            ledgerLookupOverlay.classList.add('active');
            return;
        }

        const overlay = document.createElement('div');
        overlay.className = 'ledger-lookup-overlay active';
        overlay.id = 'ledgerLookupOverlay';

        const dialog = document.createElement('div');
        dialog.className = 'ledger-lookup-dialog erp-modal';

        const frame = document.createElement('iframe');
        frame.title = 'Ledger account lookup';
        frame.src = 'ledgeraccount_lookup.html?v=ledger-lookup-20261128';

        dialog.appendChild(frame);
        overlay.appendChild(dialog);
        overlay.addEventListener('click', event => {
            if (event.target === overlay) closeLedgerLookup();
        });

        document.body.appendChild(overlay);
        ledgerLookupOverlay = overlay;
    }

    $('ledgerLookupButton')?.addEventListener('click', openLedgerLookup);

    window.addEventListener('message', async event => {
        const data = event.data || {};

        if (data.type === 'ledger-account-lookup:close') {
            closeLedgerLookup();
            return;
        }

        if (data.type !== 'ledger-account-lookup:selected' || !data.account) return;

        const account = data.account;
        const accountNumber = String(account.number || '').trim().toUpperCase();
        const selectedStore = String(account.store || val('ledgerStore')).trim();

        closeLedgerLookup();

        if (!accountNumber) {
            setStatus('Please select a valid ledger account.');
            return;
        }

        set('ledgerSearch', accountNumber);
        if (selectedStore) set('ledgerStore', selectedStore);

        try {
            await loadList(accountNumber);
            const index = state.rows.findIndex(row =>
                String(pick(row, 'Number', 'number')).trim().toUpperCase() === accountNumber
            );
            if (index >= 0) {
                state.index = index;
                await loadDetails(pick(state.rows[index], 'ID', 'id'));
            }
        } catch (error) {
            console.error('[LEDGER] Lookup selection could not be loaded:', error);
            setStatus(`LOAD ERROR: ${error.message}`);
            alert(error.message);
        }
    });
    ['mainAccount', 'subAccount'].forEach(id => $(id)?.addEventListener('input', syncNumberInputs));
    $('accountName')?.addEventListener('input', () => { if (!$('accountDescription').value) $('accountDescription').value = $('accountName').value; });
    (async () => { const end = busyStart('Preparing ledger maintenance...'); try { console.info('[LEDGER] Checking API route:', `${API}/ping`); const ping = await api('/ping'); console.info('[LEDGER] API ping successful:', ping); await loadLookups(); await loadFinancialPeriods(); await loadList(''); console.info('[LEDGER] Initialisation completed', { accounts: state.rows.length, store: val('ledgerStore') }); } catch (e) { console.error('[LEDGER] Initialisation failed', { message: e.message, stack: e.stack, apiBase: API_ORIGIN, page: location.href }); setStatus(`ERROR: ${e.message}`); alert(e.message); } finally { end(); } })();
})();
