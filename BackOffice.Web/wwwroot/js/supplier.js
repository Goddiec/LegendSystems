(() => {
    'use strict';
    // Use the host application's central API configuration. This page may
    // run inside an iframe, so resolve the helpers from the parent when present.
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== 'function' ||
        typeof API_HOST.getApiHeaders !== 'function') {
        throw new Error('Central API configuration is unavailable. Ensure api-config.js is loaded before supplier.js.');
    }

    const API_BASE_URL = API_HOST.apiUrl('api').replace(/\/+$/, '');
    const API = `${API_BASE_URL}/suppliers-details`;
    const STORES_API = `${API_BASE_URL}/stores`;
    const root = document.getElementById('supplierPage');
    if (!root || root.dataset.apiReady === '1') return;
    root.dataset.apiReady = '1';

    const state = { rows: [], index: -1, current: null, isNew: false, stores: [], periods: [], busy: 0 };
    const $ = id => root.querySelector('#' + id);
    const get = (o, k) => { if (!o) return null; const key = Object.keys(o).find(x => x.toLowerCase() === k.toLowerCase()); return key ? o[key] : null; };
    const storeCode = () => String($('supplierStore')?.value || '').trim();
    const token = () => { try { const a = window.parent !== window ? window.parent.BackOfficeAuth : null; return a?.token || window.getBackOfficeSessionToken() || null; } catch { return null; } };
    function toast(message, type = 'info') {
        let host = document.querySelector('.supplier-toast-host');
        if (!host) { host = document.createElement('div'); host.className = 'supplier-toast-host'; Object.assign(host.style, { position: 'fixed', top: '85px', right: '22px', zIndex: '99999', display: 'grid', gap: '8px' }); document.body.appendChild(host); }
        const item = document.createElement('div'); item.textContent = message; Object.assign(item.style, { background: '#10213b', color: '#fff', padding: '12px 16px', borderRadius: '9px', boxShadow: '0 8px 24px #0002', borderLeft: `4px solid ${type === 'error' ? '#c74755' : '#16845b'}`, maxWidth: '360px', font: '12px Segoe UI,Arial' }); host.appendChild(item); setTimeout(() => item.remove(), 3500);
    }
    function busy(message) {
        state.busy++;
        const overlay = document.getElementById('supplierLoadingOverlay');
        const label = document.getElementById('supplierLoadingMessage');
        if (label) label.textContent = message || 'Loading suppliers...';
        if (overlay) {
            overlay.classList.add('active');
            overlay.setAttribute('aria-hidden', 'false');
        }
        root.inert = true;
        root.setAttribute('aria-busy', 'true');
    }
    function unbusy() {
        state.busy = Math.max(0, state.busy - 1);
        if (!state.busy) {
            const overlay = document.getElementById('supplierLoadingOverlay');
            if (overlay) {
                overlay.classList.remove('active');
                overlay.setAttribute('aria-hidden', 'true');
            }
            root.inert = false;
            root.setAttribute('aria-busy', 'false');
        }
    }
    async function api(url, options = {}) {
        const requestHeaders = API_HOST.getApiHeaders({
            Accept: 'application/json',

            ...(options.body && !(options.body instanceof FormData)
                ? { 'Content-Type': 'application/json' }
                : {}),

            ...(options.headers || {})
        });

        const response = await API_HOST.apiFetch(url, {
            ...options,
            headers: requestHeaders
        });

        let result = {};

        try {
            result = await response.json();
        } catch {
            // Response does not contain JSON.
        }

        if (response.status === 401) {
            throw new Error(
                'Your session has expired. Please sign in again.'
            );
        }

        if (response.status === 403) {
            throw new Error(
                'You do not have permission to perform this operation.'
            );
        }

        if (!response.ok || result.success === false) {
            throw new Error(
                result.message ||
                `Request failed (${response.status}).`
            );
        }

        return result;
    }
    function set(id, value) { const el = $(id); if (!el) return; const v = value == null ? '' : String(value); if (el.tagName === 'SELECT' && v && ![...el.options].some(o => o.value === v)) el.add(new Option(v, v)); el.value = v; }
    function check(id, value) { const el = $(id); if (el) el.checked = value === true || Number(value || 0) !== 0 || String(value).toUpperCase() === 'Y'; }
    function setCodeEditable(editable) { const el = $('supplierNumber'); if (el) { el.disabled = !editable; el.readOnly = !editable; } }
    function setOpenItem(value) {
        const openItem = root.querySelector('input[name="supplierProcessingMethod"][value="1"]');
        const balanceForward = root.querySelector('input[name="supplierProcessingMethod"][value="0"]');
        const isOpenItem = value === true || Number(value ?? 1) === 1;
        if (openItem) openItem.checked = isOpenItem;
        if (balanceForward) balanceForward.checked = !isOpenItem;
    }
    function getOpenItem() {
        return root.querySelector('input[name="supplierProcessingMethod"]:checked')?.value === '1' ? 1 : 0;
    }
    async function loadStores(preferred) {
        const result = await api(STORES_API); state.stores = result.data || [];
        const select = $('supplierStore'); select.innerHTML = '';
        state.stores.forEach(s => { const code = String(get(s, 'code') || '').trim(); if (!code) return; const name = String(get(s, 'displayName') || get(s, 'alias') || get(s, 'description') || '').trim(); select.add(new Option(name ? `${code} - ${name}` : code, code)); });
        if (!select.options.length) throw new Error('No stores were returned from /api/stores.');
        const wanted = String(preferred || '').trim(); select.value = [...select.options].some(o => o.value === wanted) ? wanted : select.options[0].value;
    }
    async function loadCategories(selected) {
        const result = await api(`${API}/categories`); const select = $('supplierCategory'); select.innerHTML = '';
        (result.data || []).forEach(c => select.add(new Option(get(c, 'categoryName') || `${get(c, 'code')} - ${get(c, 'description')}`, get(c, 'code'))));
        if (selected != null) set('supplierCategory', selected);
    }

    async function loadVatTypes(selected) {
        const select = $('supplierVatCode');
        if (!select) return;

        const result = await api(`${API_BASE_URL}/vat`);
        const vatTypes = result.data || [];
        select.innerHTML = '';

        vatTypes.forEach(vat => {
            const code = String(get(vat, 'TaxCode') || '').trim();
            if (!code) return;
            const description = String(get(vat, 'TaxDescription') || '').trim();
            const rate = Number(get(vat, 'TaxValue') || 0);
            const rateText = `${rate.toLocaleString('en-ZA', { maximumFractionDigits: 4 })}%`;
            select.add(new Option(`${code} - ${description} (${rateText})`, code));
        });

        if (selected != null) set('supplierVatCode', selected);
        else if (select.options.length) select.selectedIndex = 0;
    }

    async function loadFinancialPeriods() {
        const result = await api(`${API_BASE_URL}/periods/current-year`);
        const data = result.data || {};
        state.periods = Array.isArray(data.periods) ? data.periods : [];
        renderBalances();
    }
    const fields = [
        ['supplierDescription', 'Description'], ['supplierVat', 'TaxNumber'], ['supplierContact', 'Contact'], ['supplierTelephone1', 'Telephone'], ['supplierTelephone2', 'Fax'], ['supplierCK', 'ckNum'], ['supplierCellphone', 'Cellphone'], ['supplierEmail', 'Email'],
        ['productionLeadTime', 'prod_lead_time'], ['transitTime', 'transit_time'], ['customsTime', 'customs_clear_time'], ['delayBuffer', 'expected_delays_buffer'], ['supplierCurrency', 'currency_type'], ['fxRate', 'current_rate'], ['tradeTerms', 'itt'],
        ['bankAccountHolder', 'accName'], ['bankAccountNumber', 'accNumber'], ['bankIdNumber', 'accHolderID'], ['bankName', 'bankName'], ['bankAccountType', 'accType'], ['bankBranchCode', 'branchCode'], ['bankHolderRelationship', 'accHolderRel'], ['bankStatementRef', 'bankStatement'],
        ['paymentTerms', 'payment_terms'], ['supplierCreditLimit', 'CreditLimit'], ['supplierVatCode', 'TaxCode'],
        ['physicalUnit', 'Address1'], ['physicalComplex', 'Address2'], ['physicalStreetNo', 'Address3'], ['physicalStreet', 'Address4'], ['physicalSuburb', 'Address5'], ['physicalCity', 'Address6'], ['physicalProvince', 'Address7'], ['physicalPostal', 'Address8'], ['physicalCountry', 'Address9'],
        ['deliveryUnit', 'Postal1'], ['deliveryComplex', 'Postal2'], ['deliveryStreetNo', 'Postal3'], ['deliveryStreet', 'Postal4'], ['deliverySuburb', 'Postal5'], ['deliveryCity', 'Postal6'], ['deliveryProvince', 'Postal7'], ['deliveryPostal', 'Postal8'], ['deliveryCountry', 'Postal9']
    ];
    function applyNewSupplierDefaults() {
        // Defaults shown on the Parameters tab for a new/empty supplier.
        set('productionLeadTime', '0');
        set('transitTime', '0');
        set('customsTime', '0');
        set('delayBuffer', '0');
        set('supplierCurrency', 'ZAR');
        set('fxRate', '0');
        set('tradeTerms', 'CPT - Carriage Paid To');
        set('supplierCreditLimit', '0');
        setOpenItem(1);
        const creditLimit = $('supplierCreditLimit');
        if (creditLimit) { creditLimit.dataset.numericValue = '0'; creditLimit.value = formatCompanyMoney(0); }
    }

    function clearForm() {
        root.querySelectorAll('input:not([type=checkbox]):not([type=radio]),textarea').forEach(e => {
            if (e.id === 'supplierSearch') return;
            e.value = e.type === 'number' ? '0' : '';
        });

        root.querySelectorAll('input[type=checkbox],input[type=radio]').forEach(e => e.checked = false);

        // Restore business defaults after clearing the rest of the form.
        applyNewSupplierDefaults();
        setCodeEditable(true);
    }
    function supplierCurrencySettings() {
        let parameters = {};
        try {
            parameters = window.parent !== window
                ? (window.parent.BackOfficeParameters || window.BackOfficeParameters || {})
                : (window.BackOfficeParameters || {});
        } catch {
            parameters = window.BackOfficeParameters || {};
        }

        const read = name => {
            const key = Object.keys(parameters || {}).find(k => k.toLowerCase() === name.toLowerCase());
            return key ? parameters[key] : null;
        };

        return {
            symbol: String(read('CurrencySymbol') || 'R').trim(),
            culture: String(read('culture_info') || 'en-ZA').trim()
        };
    }

    function parseCompanyNumber(value) {
        if (typeof value === 'number') return Number.isFinite(value) ? value : 0;

        let text = String(value ?? '').trim();
        if (!text) return 0;

        // A plain number typed by the user (e.g. 100 or 3500) must not
        // be interpreted as cents or have its zeroes removed.
        if (/^[+-]?\d+(?:\.\d+)?$/.test(text)) return Number(text);

        const { culture } = supplierCurrencySettings();
        let decimalSeparator = '.';
        let groupSeparator = ',';

        try {
            const parts = new Intl.NumberFormat(culture).formatToParts(12345.6);
            decimalSeparator = parts.find(p => p.type === 'decimal')?.value || '.';
            groupSeparator = parts.find(p => p.type === 'group')?.value || ',';
        } catch { }

        text = text.replace(/[\u00A0\u202F\s]/g, '');
        text = text.replace(/[A-Za-z$£€¥₹R]/g, '');
        if (groupSeparator) text = text.split(groupSeparator).join('');
        if (decimalSeparator !== '.') text = text.replace(decimalSeparator, '.');
        text = text.replace(/[^0-9.+-]/g, '');

        const parsed = Number(text);
        return Number.isFinite(parsed) ? parsed : 0;
    }

    function formatCompanyMoney(value) {
        const amount = parseCompanyNumber(value);
        const { symbol, culture } = supplierCurrencySettings();
        let formatted;
        try {
            formatted = new Intl.NumberFormat(culture, {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(amount);
        } catch {
            formatted = amount.toFixed(2);
        }
        return `${symbol}${formatted}`;
    }

    function formatBalance(value) {
        return formatCompanyMoney(value);
    }

    function formatCreditLimit() {
        const input = $('supplierCreditLimit');
        if (!input || document.activeElement === input) return;
        input.value = formatCompanyMoney(input.dataset.numericValue ?? input.value);
    }

    function bindCreditLimitFormatting() {
        const input = $('supplierCreditLimit');
        if (!input || input.dataset.currencyBound === '1') return;
        input.dataset.currencyBound = '1';
        input.type = 'text';
        input.inputMode = 'decimal';
        input.min = '';
        input.step = '';

        input.addEventListener('focus', () => {
            const value = parseCompanyNumber(input.value);
            input.value = Number.isFinite(value) ? String(value) : '0';
        });

        input.addEventListener('input', () => {
            // Keep the user's typed digits intact; do not reformat while typing.
            input.value = input.value.replace(/[^0-9,.-]/g, '');
        });

        input.addEventListener('blur', () => {
            const value = parseCompanyNumber(input.value);
            input.dataset.numericValue = String(value);
            input.value = formatCompanyMoney(value);
        });
    }

    function renderBalances(balanceData = null) {
        const body = $('supplierBalanceRows');
        if (!body) return;
        body.innerHTML = '';

        const table = body.closest('table');
        const footerCells = table?.querySelectorAll('tfoot tr td') || [];
        const totals = [
            get(balanceData, 'TotalThisYearBalances'),
            get(balanceData, 'TotalLastYearBalances'),
            get(balanceData, 'TotalThisYearPurchases'),
            get(balanceData, 'TotalLastYearPurchases')
        ];
        footerCells.forEach((cell, index) => {
            if (index > 0) {
                cell.textContent = balanceData ? formatBalance(totals[index - 1]) : '';
                cell.classList.remove('sp-balance-nonzero');
                cell.style.fontWeight = '800';
                cell.style.color = '';
                cell.style.cursor = 'default';
            }
        });

        if (!state.periods.length) {
            const tr = document.createElement('tr');
            const td = document.createElement('td');
            td.colSpan = 5;
            td.textContent = 'No financial periods are configured.';
            td.style.textAlign = 'center';
            td.style.color = '#718096';
            tr.appendChild(td);
            body.appendChild(tr);
            return;
        }

        const thisBalances = get(balanceData, 'ThisYearBalances') || [];
        const lastBalances = get(balanceData, 'LastYearBalances') || [];
        const thisPurchases = get(balanceData, 'ThisYearPurchases') || [];
        const lastPurchases = get(balanceData, 'LastYearPurchases') || [];

        state.periods.forEach(period => {
            const periodNumber = Number(get(period, 'PeriodNumber') || 0);
            const index = periodNumber - 1;
            const tr = document.createElement('tr');

            const periodCell = document.createElement('td');
            periodCell.textContent = String(get(period, 'Description') || '').trim();
            tr.appendChild(periodCell);

            [thisBalances[index], lastBalances[index], thisPurchases[index], lastPurchases[index]]
                .forEach(amount => {
                    const td = document.createElement('td');
                    const numericAmount = Number(amount ?? 0);
                    td.textContent = balanceData ? formatBalance(numericAmount) : '';
                    td.style.textAlign = 'right';
                    td.classList.toggle('sp-balance-nonzero', Number.isFinite(numericAmount) && numericAmount !== 0);
                    tr.appendChild(td);
                });

            body.appendChild(tr);
        });
    }

    async function loadSupplierBalances(supplierCode, selectedStore) {
        if (!supplierCode || !selectedStore) {
            renderBalances(null);
            return;
        }

        const url = `${API_BASE_URL}/suppliers/balances?storeCode=${encodeURIComponent(selectedStore)}&supplierCode=${encodeURIComponent(supplierCode)}`;
        const result = await api(url);
        renderBalances(result.data || null);
    }

    async function loadDetails(row) {
        busy('Loading supplier details...');
        try {
            const id = Number(get(row, 'ID') || 0); const url = id > 0 ? `${API}/details?id=${id}&storeCode=${encodeURIComponent(storeCode())}` : `${API}/details?storeCode=${encodeURIComponent(storeCode())}&supplierCode=${encodeURIComponent(get(row, 'Code') || '')}`;
            const result = await api(url); const s = result.data || {}; state.current = s; state.isNew = false; setCodeEditable(false);
            set('supplierNumber', get(s, 'Code')); set('supplierDescription', get(s, 'Description')); await loadCategories(get(s, 'Category'));
            await Promise.resolve(); fields.forEach(([id, col]) => set(id, get(s, col)));
            const creditLimit = $('supplierCreditLimit');
            if (creditLimit) {
                const creditValue = parseCompanyNumber(get(s, 'CreditLimit') ?? 0);
                creditLimit.dataset.numericValue = String(creditValue);
                creditLimit.value = formatCompanyMoney(creditValue);
            }
            set('supplierStore', get(s, 'Store')); check('supplierBlocked', get(s, 'Blocked')); check('sendToStores', get(s, 'sync_to_store'));
            setOpenItem(get(s, 'open_item') ?? 1);
            await loadSupplierBalances(get(s, 'Code'), get(s, 'Store') || storeCode());
            updateNavigation(); const pill = root.querySelector('.sp-pill'); if (pill) pill.textContent = `● ${get(s, 'Code') || ''} · ${get(s, 'Description') || 'Supplier record'}`;
        } finally { unbusy(); }
    }
    async function loadList(search = '') {
        busy('Loading suppliers...');
        try {
            const result = await api(`${API}/list?storeCode=${encodeURIComponent(storeCode())}&search=${encodeURIComponent(search)}`); state.rows = result.data || []; state.index = state.rows.length ? 0 : -1; updateNavigation();
            if (!state.rows.length) { state.current = null; state.isNew = true; clearForm(); set('supplierNumber', ''); set('supplierDescription', ''); renderBalances(null); updateNavigation(); throw new Error('No suppliers were found for this store/search.'); }
            await loadDetails(state.rows[0]);
        } finally { unbusy(); }
    }
    function updateNavigation() {
        const buttons = { first: state.index <= 0, previous: state.index <= 0, next: state.index < 0 || state.index >= state.rows.length - 1, last: state.index < 0 || state.index >= state.rows.length - 1 };
        Object.entries(buttons).forEach(([action, disabled]) => {
            const button = root.querySelector(`[data-action=\"${action}\"]`);
            if (button) button.disabled = disabled || state.rows.length === 0;
        });
    }
    async function navigate(i) {
        if (!state.rows.length) return;
        const nextIndex = Math.max(0, Math.min(i, state.rows.length - 1));
        if (nextIndex === state.index && state.current) return;
        state.index = nextIndex;
        updateNavigation();
        await loadDetails(state.rows[state.index]);
    }
    function payload() {
        const p = {
            Category: $('supplierCategory').value,
            Blocked: $('supplierBlocked').checked ? 1 : 0,
            sync_to_store: $('sendToStores').checked ? 1 : 0,
            open_item: getOpenItem()
        };

        // These fields map to MySQL numeric columns. Sending "" to a DECIMAL
        // column causes errors such as:
        // Incorrect decimal value: '' for column 'expected_delays_buffer'.
        const decimalFields = new Set([
            'productionLeadTime',
            'transitTime',
            'customsTime',
            'delayBuffer',
            'fxRate',
            'supplierCreditLimit'
        ]);

        fields.forEach(([id, col]) => {
            const el = $(id);
            if (!el) return;

            if (decimalFields.has(id)) {
                const raw = String(el.value ?? '').trim();
                const numericValue = id === 'supplierCreditLimit'
                    ? parseCompanyNumber(raw)
                    : (raw === '' ? 0 : Number(raw));

                if (!Number.isFinite(numericValue)) {
                    throw new Error(`${el.labels?.[0]?.textContent || id} must be a valid number.`);
                }

                p[col] = numericValue;
            } else {
                p[col] = el.value;
            }
        });

        if (state.isNew) {
            p.Code = String($('supplierNumber').value || '').trim().toUpperCase();
            p.Store = storeCode();
        }

        return p;
    }
    async function save() {
        const code = String($('supplierNumber').value || '').trim().toUpperCase(); $('supplierNumber').value = code;
        if (!code) return toast('Supplier number is required.', 'error');
        if (!storeCode()) return toast('Select a store.', 'error');
        if (!$('supplierDescription').value.trim()) return toast('Supplier description is required.', 'error');
        if (!$('supplierCategory').value) return toast('Select a supplier category.', 'error');
        busy(state.isNew ? 'Creating supplier...' : 'Saving supplier changes...');
        try {
            const p = payload();
            if (state.isNew) { const result = await api(`${API}/create`, { method: 'POST', body: JSON.stringify(p) }); await loadList($('supplierSearch').value.trim()); const idx = state.rows.findIndex(x => Number(get(x, 'ID')) === Number(result.id)); if (idx >= 0) await navigate(idx); }
            else { const id = Number(get(state.current, 'ID') || 0); if (!id) throw new Error('Select a supplier or click Add.'); await api(`${API}/update?id=${id}`, { method: 'PUT', body: JSON.stringify(p) }); await loadDetails(state.current); }
        } catch (e) { toast(e.message, 'error'); } finally { unbusy(); }
    }
    async function add() {
        state.isNew = true;
        state.current = null;
        clearForm();
        set('supplierNumber', '');
        set('supplierDescription', '');

        applyNewSupplierDefaults();
        setOpenItem(1);

        await loadCategories();
        if ($('supplierCategory').options.length) $('supplierCategory').selectedIndex = 0;
        set('supplierStore', storeCode());
        renderBalances();

        const pill = root.querySelector('.sp-pill');
        if (pill) pill.textContent = '● New supplier';
        $('supplierNumber').focus();
    }
    async function remove() {
        if (state.isNew || !state.current) return toast('Select an existing supplier first.', 'error');
        if (!confirm(`Delete supplier ${get(state.current, 'Code')}? This cannot be undone.`)) return;
        busy('Deleting supplier...'); try { const id = Number(get(state.current, 'ID')); await api(`${API}/delete?id=${id}`, { method: 'DELETE' }); await loadList($('supplierSearch').value.trim()); } catch (e) { toast(e.message, 'error'); } finally { unbusy(); }
    }
    function openSupplierLookup() {
        // The lookup overlay is outside #supplierPage, so it must be read
        // from document rather than through the root-scoped $ helper.
        const overlay = document.getElementById('supplierLookupOverlay');
        const frame = document.getElementById('supplierLookupFrame');

        if (!overlay || !frame) {
            console.error('Supplier lookup elements are missing from supplier.html.');
            toast('Supplier lookup window could not be opened. Please refresh the page.', 'error');
            return;
        }

        try {
            const lookupUrl = new URL('supplier_lookup.html', document.baseURI);
            frame.onload = () => {
                frame.onload = null;
            };
            frame.src = lookupUrl.href;
            overlay.classList.add('active');
            overlay.setAttribute('aria-hidden', 'false');
        } catch (error) {
            console.error('Unable to open Supplier Lookup:', error);
            toast('Unable to open Supplier Lookup. Check that supplier_lookup.html is in the same folder as supplier.html.', 'error');
        }
    }

    function closeSupplierLookup() {
        const overlay = document.getElementById('supplierLookupOverlay');
        const frame = document.getElementById('supplierLookupFrame');
        if (!overlay) return;
        overlay.classList.remove('active');
        overlay.setAttribute('aria-hidden', 'true');
        if (frame) frame.src = 'about:blank';
    }

    window.addEventListener('message', async event => {
        const data = event.data || {};
        if (data.type === 'supplier-lookup:close') {
            closeSupplierLookup();
            return;
        }

        if (data.type === 'supplier-lookup:selected') {
            const supplier = data.supplier || {};
            const code = String(supplier.code ?? supplier.Code ?? '').trim();
            if (!code) {
                toast('The selected supplier does not have a supplier code.', 'error');
                closeSupplierLookup();
                return;
            }

            $('supplierSearch').value = code;
            closeSupplierLookup();

            try {
                await loadList(code);
            } catch (e) {
                if (!/No suppliers/.test(e.message)) toast(e.message, 'error');
            }
        }
    });

    function bind() {
        root.querySelectorAll('.sp-tab').forEach(tab => tab.addEventListener('click', () => { root.querySelectorAll('.sp-tab').forEach(t => { const a = t === tab; t.classList.toggle('active', a); t.setAttribute('aria-selected', String(a)); }); root.querySelectorAll('.sp-panel').forEach(p => p.classList.toggle('active', p.id === tab.dataset.tab)); }));
        const addressFields = ['Unit', 'Complex', 'StreetNo', 'Street', 'Suburb', 'City', 'Province', 'Postal', 'Country'];
        root.querySelectorAll('[data-copy]').forEach(btn => btn.addEventListener('click', () => { const from = btn.dataset.copy === 'physical' ? 'physical' : 'delivery', to = from === 'physical' ? 'delivery' : 'physical'; addressFields.forEach(f => { const a = $(from + f), b = $(to + f); if (a && b) b.value = a.value; }); }));
        $('supplierNumber')?.addEventListener('input', e => { const a = e.target.selectionStart, b = e.target.selectionEnd; e.target.value = e.target.value.toUpperCase(); try { e.target.setSelectionRange(a, b); } catch { } });
        root.querySelectorAll('[data-action]').forEach(btn => btn.addEventListener('click', async () => { try { switch (btn.dataset.action) { case 'close': window.parent?.postMessage({ type: 'backoffice:close-module', page: 'Suppliers' }, '*'); break; case 'add': await add(); break; case 'save': await save(); break; case 'delete': await remove(); break; case 'reject': if (state.isNew) { state.isNew = false; await loadList($('supplierSearch').value.trim()); } else if (state.current) await loadDetails(state.current); break; case 'first': await navigate(0); break; case 'previous': await navigate(state.index - 1); break; case 'next': await navigate(state.index + 1); break; case 'last': await navigate(state.rows.length - 1); break; case 'active-stores': toast('Store selection is managed by the Store dropdown.'); break; } } catch (e) { toast(e.message, 'error'); } }));
        let timer; $('supplierSearch')?.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => loadList($('supplierSearch').value.trim()).catch(e => { if (!/No suppliers/.test(e.message)) toast(e.message, 'error'); }), 300); });
        $('supplierSearchLookup')?.addEventListener('click', openSupplierLookup);
        $('supplierStore')?.addEventListener('change', () => loadList($('supplierSearch').value.trim()).catch(e => { if (!/No suppliers/.test(e.message)) toast(e.message, 'error'); }));
    }
    async function init() { bind(); bindCreditLimitFormatting(); busy('Loading supplier information...'); try { await loadStores(); await loadCategories(); await loadVatTypes(); await loadFinancialPeriods(); await loadList(); } catch (e) { if (!/No suppliers/.test(e.message)) toast(e.message, 'error'); } finally { unbusy(); } }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
