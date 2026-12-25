(() => {
    'use strict';

    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    const API_BASE = `${API_HOST.apiUrl('api')}/customer-details`;

    const state = { customers: [], index: -1, current: null, stores: [], loading: false, saving: false, original: null, isNew: false };
    const $ = id => document.getElementById(id);

    const value = (obj, name) => {
        if (!obj) return null;
        const key = Object.keys(obj).find(k => k.toLowerCase() === name.toLowerCase());
        return key ? obj[key] : null;
    };
    const storeCode = () => String($('customerStore')?.value || '').trim();
    const set = (id, v) => { const el = $(id); if (!el) return; const str = v == null ? '' : String(v); if (el.tagName === 'SELECT' && str !== '') { let option = [...el.options].find(o => o.value === str || o.text.trim() === str); if (!option) { option = new Option(str, str); el.add(option); } el.value = option.value; } else el.value = str; };
    const setCheck = (id, v) => { const el = $(id); if (el) el.checked = Number(v || 0) !== 0 || v === true || String(v).toUpperCase() === 'Y'; };
    // Existing customer codes are identifiers and must not be edited.
    // Keep the code field editable only when no customer record is loaded.
    function setCustomerCodeEditable(editable) {
        const code = $('customerNumber');
        if (!code) return;
        code.disabled = !editable;
        code.readOnly = !editable;
        code.setAttribute('aria-disabled', editable ? 'false' : 'true');
        code.title = editable ? 'Enter a customer code for a new customer.' : 'Customer code cannot be changed for an existing customer.';
    }
    const field = (id, column, type = 'text') => ({ id, column, type });

    const mappings = [
        field('customerDescription', 'Description'), field('vatNumber', 'VatNumber'), field('ckNumber', 'ck_number'),
        field('contactPerson', 'CustomerName'), field('telephone1', 'Tel'), field('telephone2', 'Fax'),
        field('cellphone', 'Cellphone'), field('dateOfBirth', 'Birthday', 'date'), field('email', 'Email'), field('jobTitle', 'job_tile'),
        field('physicalUnit', 'PhysicalAddress1'), field('physicalComplex', 'PhysicalAddress2'), field('physicalStreetNo', 'PhysicalAddress3'),
        field('physicalStreet', 'PhysicalAddress4'), field('physicalSuburb', 'PhysicalAddress5'), field('physicalCity', 'PhysicalAddress6'),
        field('physicalProvince', 'PhysicalAddress7'), field('physicalPostal', 'PhysicalAddress8'), field('physicalCountry', 'PhysicalAddress9'),
        field('deliveryUnit', 'Address01'), field('deliveryComplex', 'Address02'), field('deliveryStreetNo', 'Address03'),
        field('deliveryStreet', 'Address04'), field('deliverySuburb', 'Address05'), field('deliveryCity', 'Address06'),
        field('deliveryProvince', 'Address07'), field('deliveryPostal', 'Address08'), field('deliveryCountry', 'Address09'),
        field('salesRepCode', 'SalesRep'), field('creditLimit', 'Creditlimit'), field('singlesBale', 'bale'), field('singlesPack', 'pack'),
        field('stateVat', 'ieNumber'), field('ieIndicator', 'ieIndicator'), field('stateUf', 'company_uf'), field('municipalityCode', 'municipality_code'),
        field('cgicFee', 'cgic_fee'), field('discount', 'Discount'), field('ipoNumber', 'lpo_number'), field('cpfCnpj', 'cnpjNumber'),
        field('bankStatementRef', 'reference'), field('bankPaymentReference', 'bank_payment_reference'), field('firstName', 'first_name'), field('lastName', 'last_name'), field('gender', 'gender'),
        field('ethnicity', 'ethnicity'), field('employmentStatus', 'employment_status'), field('loyaltyTier', 'loyalty_tier'),
        field('contactMethod', 'contact_method'), field('loyaltyCard', 'card_number'), field('loyaltyReferral', 'bitconnectReferralCode'),
        field('userField1', 'UserDefined1'), field('userField2', 'UserDefined2'), field('userField3', 'UserDefined3'),
        field('userField4', 'UserDefined4'), field('userField5', 'UserDefined5'), field('userField6', 'UserDefined6')
    ];

    function showBusy(message) {
        const overlay = $('customerLoadingOverlay');
        if (!overlay) return;
        $('customerLoadingMessage').textContent = message;
        overlay.classList.add('active'); overlay.setAttribute('aria-hidden', 'false');
        const page = document.querySelector('.customer-page'); if (page) page.inert = true;
    }
    function hideBusy() {
        const overlay = $('customerLoadingOverlay');
        if (overlay) { overlay.classList.remove('active'); overlay.setAttribute('aria-hidden', 'true'); }
        const page = document.querySelector('.customer-page'); if (page) page.inert = false;
    }
    async function api(url, options = {}) {

        if (typeof API_HOST.getApiHeaders !== 'function') {
            throw new Error(
                'Central API headers function not found. Please ensure api-config.js is loaded before customer.js.'
            );
        }

        // Get authentication and selected-company headers.
        const headers = API_HOST.getApiHeaders({
            ...(options.body ? { 'Content-Type': 'application/json' } : {}),
            ...(options.headers || {})
        });

        const response = await API_HOST.apiFetch(url, {
            ...options,
            headers: headers
        });

        let result = {};

        try {
            result = await response.json();
        } catch {
            // Response was not JSON.
        }

        if (response.status === 401) {
            throw new Error('Authentication failed. Please sign in again.');
        }

        if (response.status === 403) {
            throw new Error('You do not have permission to perform this action.');
        }

        if (!response.ok || result.success === false) {
            throw new Error(
                result.message || `Request failed (${response.status}).`
            );
        }

        return result;
    }
    function ensureOption(select, val, label) {
        if (!select || val == null || val === '') return;
        const str = String(val);
        if (![...select.options].some(o => o.value === str)) select.add(new Option(label || str, str));
        select.value = str;
    }
    async function loadStores(selectedCode) {
        const select = $('customerStore');
        if (!select) throw new Error('The Store dropdown (customerStore) was not found on the page.');

        const previous = selectedCode || select.value || '';
        const result = await api(`${window.parent.apiUrl('api')}/stores`);
        state.stores = Array.isArray(result.data) ? result.data : [];

        select.innerHTML = '';
        select.add(new Option('Select store...', ''));
        state.stores.forEach(store => {
            const code = String(value(store, 'code') || '').trim();
            if (!code) return;
            const displayName = String(value(store, 'displayName') || value(store, 'alias') || value(store, 'description') || '').trim();
            select.add(new Option(displayName ? `${code} - ${displayName}` : code, code));
        });

        const preferred = String(previous || '').trim();
        if (preferred && [...select.options].some(option => option.value === preferred)) {
            select.value = preferred;
        } else if (state.stores.length) {
            const firstCode = String(value(state.stores[0], 'code') || '').trim();
            select.value = firstCode;
        }

        if (!state.stores.length) {
            throw new Error('No stores were returned from /api/stores. Please check tblmultistore.');
        }
    }

    async function loadCategories(selected) {
        const result = await api(`${API_BASE}/categories`);
        const select = $('customerCategory'); select.innerHTML = '';
        (result.data || []).forEach(c => select.add(new Option(value(c, 'categoryName') || `${value(c, 'code')} - ${value(c, 'description')}`, value(c, 'code'))));
        ensureOption(select, selected);
    }

    // Load VAT codes from tbltaxtypes through GET /api/vat.
    // The option value is the tax_code so the customer saves the actual code,
    // while the visible text includes its description and percentage.
    async function loadPriceLists(selectedCode) {
        const select = $('priceList');
        if (!select) throw new Error('The Price List dropdown (priceList) was not found.');
        const result = await api(`${window.parent.apiUrl('api')}/price-list`);
        const rows = Array.isArray(result.data) ? result.data : [];
        const previous = String(selectedCode ?? select.value ?? '').trim();
        select.innerHTML = '';
        rows.forEach(item => {
            const rawCode = String(value(item, 'Code') ?? '').trim();
            if (!rawCode) return;
            const code = rawCode.substring(0, 3);
            const description = String(value(item, 'Description') ?? '').trim();
            select.add(new Option(description ? `${rawCode} - ${description}` : rawCode, code));
        });
        const match = [...select.options].find(option =>
            option.value === previous.substring(0, 3) ||
            option.text.trim() === previous ||
            option.text.trim().startsWith(`${previous} -`)
        );
        if (match) select.value = match.value;
        else if (select.options.length) select.selectedIndex = 0;
    }

    async function loadVatTypes(selectedCode) {
        const select = $('vatCode');
        if (!select) throw new Error('The VAT dropdown (vatCode) was not found on the page.');

        const result = await api(`${window.parent.apiUrl('api')}/vat`);
        const taxes = Array.isArray(result.data) ? result.data : [];
        const previous = String(selectedCode ?? select.value ?? '').trim();

        select.innerHTML = '';

        taxes.forEach(tax => {
            const code = String(value(tax, 'TaxCode') ?? '').trim();
            if (!code) return;

            const description = String(value(tax, 'TaxDescription') ?? '').trim();
            const rate = Number(value(tax, 'TaxValue') ?? 0);
            const rateText = Number.isFinite(rate)
                ? `${Number.isInteger(rate) ? rate : rate.toFixed(2)}%`
                : '';

            const label = [code, description, rateText ? `(${rateText})` : '']
                .filter(Boolean)
                .join(' - ')
                .replace(' - (', ' (');

            select.add(new Option(label || code, code));
        });

        // Older customer records may contain the displayed text instead of
        // just tax_code. Resolve that back to the matching code when possible.
        const normalized = previous.toLowerCase();
        const match = [...select.options].find(option =>
            option.value.toLowerCase() === normalized ||
            option.text.toLowerCase() === normalized ||
            option.text.toLowerCase().startsWith(`${normalized} -`) ||
            option.text.toLowerCase().startsWith(`${normalized} `)
        );

        if (match) {
            select.value = match.value;
        } else if (select.options.length > 0) {
            select.selectedIndex = 0;
        }
    }
    let salesRepRows = [];
    let selectedSalesRep = null;
    let salesRepPage = 1;
    const salesRepPageSize = 15;

    function renderSalesRepRows() {
        const list = $('salesRepList');
        if (!list) return;
        list.innerHTML = '';
        const total = salesRepRows.length;
        const pageCount = Math.max(1, Math.ceil(total / salesRepPageSize));
        salesRepPage = Math.min(Math.max(1, salesRepPage), pageCount);
        const startIndex = (salesRepPage - 1) * salesRepPageSize;
        const pageRows = salesRepRows.slice(startIndex, startIndex + salesRepPageSize);

        $('salesRepCount').textContent = `${total.toLocaleString()} sales representatives`;
        $('salesRepPageLabel').textContent = `Page ${salesRepPage} of ${pageCount}`;
        $('salesRepPrev').disabled = salesRepPage <= 1;
        $('salesRepNext').disabled = salesRepPage >= pageCount;
        $('selectSalesRep').disabled = !selectedSalesRep;

        if (!pageRows.length) {
            const row = document.createElement('tr');
            const cell = document.createElement('td');
            cell.colSpan = 2;
            cell.className = 'sales-rep-empty';
            cell.textContent = 'No sales representatives found.';
            row.appendChild(cell);
            list.appendChild(row);
            return;
        }

        pageRows.forEach(rep => {
            const code = String(value(rep, 'Code') ?? '').trim();
            const description = String(value(rep, 'Description') ?? '').trim();
            const row = document.createElement('tr');
            row.className = selectedSalesRep && String(value(selectedSalesRep, 'Code')) === code ? 'selected' : '';
            const codeCell = document.createElement('td');
            const descriptionCell = document.createElement('td');
            codeCell.textContent = code;
            descriptionCell.textContent = description;
            row.append(codeCell, descriptionCell);
            row.addEventListener('click', () => {
                selectedSalesRep = rep;
                renderSalesRepRows();
            });
            row.addEventListener('dblclick', () => {
                selectedSalesRep = rep;
                confirmSalesRepSelection();
            });
            list.appendChild(row);
        });
    }

    async function loadSalesReps(search = '') {
        const result = await api(`${window.parent.apiUrl('api')}/salesman?search=${encodeURIComponent(search)}`);
        salesRepRows = Array.isArray(result.data) ? result.data : [];
        selectedSalesRep = null;
        salesRepPage = 1;
        renderSalesRepRows();
    }

    function confirmSalesRepSelection() {
        if (!selectedSalesRep) return;
        const code = String(value(selectedSalesRep, 'Code') ?? '').trim();
        const description = String(value(selectedSalesRep, 'Description') ?? '').trim();
        set('salesRepCode', code);
        set('salesRepName', description);
        closeSalesRepModal();
    }

    async function openSalesRepModal() {
        const modal = $('salesRepModal');
        if (!modal) return;
        modal.classList.add('show');
        $('salesRepSearch').value = '';
        selectedSalesRep = null;
        $('selectSalesRep').disabled = true;
        $('salesRepList').innerHTML = '<tr><td colspan="2" class="sales-rep-empty">Loading sales representatives...</td></tr>';
        $('salesRepSearch').focus();
        try { await loadSalesReps(''); }
        catch (error) {
            $('salesRepList').innerHTML = '';
            const row = document.createElement('tr');
            const cell = document.createElement('td');
            cell.colSpan = 2;
            cell.className = 'sales-rep-empty';
            cell.textContent = error.message || 'Unable to load sales representatives.';
            row.appendChild(cell);
            $('salesRepList').appendChild(row);
        }
    }

    function closeSalesRepModal() { $('salesRepModal')?.classList.remove('show'); }

    // Customer lookup window
    function openCustomerLookup() {
        const overlay = $('customerLookupOverlay');
        const frame = $('customerLookupFrame');
        if (!overlay || !frame) {
            alert('The customer lookup window is not available on this page.');
            return;
        }

        const params = new URLSearchParams({
            storeCode: storeCode(), v: "customer-lookup-202612"
        });

        frame.src = `customer_lookup.html?${params.toString()}`;
        overlay.classList.add('show');
        overlay.setAttribute('aria-hidden', 'false');
    }

    function closeCustomerLookup() {
        const overlay = $('customerLookupOverlay');
        const frame = $('customerLookupFrame');
        if (!overlay) return;

        overlay.classList.remove('show');
        overlay.setAttribute('aria-hidden', 'true');
        if (frame) frame.src = 'about:blank';
    }

    function bindCustomerLookup() {
        $('openCustomerLookup')?.addEventListener('click', openCustomerLookup);

        $('customerLookupOverlay')?.addEventListener('mousedown', event => {
            if (event.target === $('customerLookupOverlay')) closeCustomerLookup();
        });

        window.addEventListener('message', async event => {
            const frame = $('customerLookupFrame');
            if (!frame || event.source !== frame.contentWindow || !event.data) return;

            if (event.data.type === 'customer-lookup:close') {
                closeCustomerLookup();
                return;
            }

            if (event.data.type === 'customer-lookup:selected' && event.data.customer) {
                const customer = event.data.customer;
                closeCustomerLookup();

                try {
                    const code = String(value(customer, 'Code') || '').trim();
                    if (code) $('customerSearch').value = code;

                    // Keep the existing navigation state consistent with the selected record.
                    state.current = customer;
                    state.original = null;
                    state.isNew = false;
                    setCustomerCodeEditable(false);
                    await loadDetails(customer);
                } catch (error) {
                    alert(error.message || 'Unable to load the selected customer.');
                }
            }
        });

        document.addEventListener('keydown', event => {
            if (event.key === 'Escape' && $('customerLookupOverlay')?.classList.contains('show')) {
                closeCustomerLookup();
            }
        });
    }

    function bindSalesRepLookup() {
        $('salesRepCode')?.setAttribute('disabled', 'disabled');
        $('salesRepCode')?.setAttribute('readonly', 'readonly');
        $('searchSalesRep')?.addEventListener('click', openSalesRepModal);
        $('closeSalesRepModal')?.addEventListener('click', closeSalesRepModal);
        $('cancelSalesRep')?.addEventListener('click', closeSalesRepModal);
        $('selectSalesRep')?.addEventListener('click', confirmSalesRepSelection);
        $('salesRepPrev')?.addEventListener('click', () => { salesRepPage--; renderSalesRepRows(); });
        $('salesRepNext')?.addEventListener('click', () => { salesRepPage++; renderSalesRepRows(); });
        $('salesRepModal')?.addEventListener('click', event => {
            if (event.target === $('salesRepModal')) closeSalesRepModal();
        });
        let timer;
        $('salesRepSearch')?.addEventListener('input', () => {
            clearTimeout(timer);
            timer = setTimeout(async () => {
                try { await loadSalesReps($('salesRepSearch').value.trim()); }
                catch (error) { $('salesRepList').textContent = error.message || 'Unable to search sales representatives.'; }
            }, 250);
        });
        document.addEventListener('keydown', event => {
            if (!$('salesRepModal')?.classList.contains('show')) return;
            if (event.key === 'Escape') closeSalesRepModal();
            if (event.key === 'Enter') { event.preventDefault(); confirmSalesRepSelection(); }
        });
    }


    function clearForm() {
        setCustomerCodeEditable(true);
        document.querySelectorAll('.customer-page input:not([type=checkbox]):not([type=radio]), .customer-page textarea').forEach(el => { if (el.id !== 'customerSearch') el.value = ''; });
        document.querySelectorAll('.customer-page input[type=checkbox]').forEach(el => el.checked = false);
        document.querySelectorAll('.customer-page input[type=radio]').forEach(el => el.checked = el.value === 'balance');
    }
    function getCustomerCurrencySettings() {
        let parameters = {};
        try {
            parameters = window.parent !== window
                ? (window.parent.BackOfficeParameters || window.BackOfficeParameters || {})
                : (window.BackOfficeParameters || {});
        } catch {
            parameters = window.BackOfficeParameters || {};
        }

        const getParam = name => {
            const key = Object.keys(parameters || {}).find(k => k.toLowerCase() === name.toLowerCase());
            return key ? parameters[key] : null;
        };

        return {
            symbol: String(getParam('CurrencySymbol') || 'R').trim(),
            culture: String(getParam('culture_info') || 'en-ZA').trim()
        };
    }

    function formatCompanyNumber(v) {
        const number = Number(v ?? 0);
        if (!Number.isFinite(number)) return '0.00';

        const { culture } = getCustomerCurrencySettings();
        try {
            return new Intl.NumberFormat(culture, {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(number);
        } catch {
            return new Intl.NumberFormat('en-ZA', {
                minimumFractionDigits: 2,
                maximumFractionDigits: 2
            }).format(number);
        }
    }

    function formatMoney(v) {
        const number = Number(v ?? 0);
        const { symbol } = getCustomerCurrencySettings();
        return `${symbol}${formatCompanyNumber(Number.isFinite(number) ? number : 0)}`;
    }

    function parseCompanyNumber(v) {
        if (v == null || v === '') return 0;
        if (typeof v === 'number') return Number.isFinite(v) ? v : 0;

        const { culture, symbol } = getCustomerCurrencySettings();
        let text = String(v).trim();
        if (!text) return 0;

        if (symbol) text = text.replaceAll(symbol, '');
        text = text.replace(/[\s\u00a0\u202f]/g, '');

        try {
            const parts = new Intl.NumberFormat(culture).formatToParts(12345.6);
            const group = parts.find(p => p.type === 'group')?.value;
            const decimal = parts.find(p => p.type === 'decimal')?.value;
            if (group) text = text.replaceAll(group, '');
            if (decimal && decimal !== '.') text = text.replace(decimal, '.');
        } catch { }

        text = text.replace(/[^0-9+.-]/g, '');
        const number = Number(text);
        return Number.isFinite(number) ? number : 0;
    }

    window.formatCompanyMoney = formatMoney;
    window.formatCompanyNumber = formatCompanyNumber;
    window.parseCompanyNumber = parseCompanyNumber;
    function renderBalances(c) {
        const tbody = $('balanceRows');
        if (!tbody) return;

        const months = [
            'January', 'February', 'March', 'April', 'May', 'June',
            'July', 'August', 'September', 'October', 'November',
            'December', 'January'
        ];

        // Column order: This Year Sales, Last Year Balance,
        // Last Year Sales, This Year Balance.
        const totalFields = ['SalesBal', 'LastBal', 'LastSalesBal', 'Balance'];
        const totals = [0, 0, 0, 0];

        tbody.innerHTML = '';

        for (let i = 1; i <= 13; i++) {
            const n = String(i).padStart(2, '0');
            const row = document.createElement('tr');

            const periodCell = document.createElement('td');
            periodCell.textContent = `${n} - ${months[i - 1]}`;
            row.appendChild(periodCell);

            totalFields.forEach((field, columnIndex) => {
                const amount = parseCompanyNumber(value(c, `${field}${n}`));
                totals[columnIndex] += amount;

                const cell = document.createElement('td');
                cell.textContent = formatMoney(amount);

                // Apply emphasis only to individual monthly values.
                // The Totals row is rendered separately and remains unchanged.
                if (Math.abs(amount) > 0.0000001) {
                    cell.classList.add('balance-value-nonzero');
                    cell.title = 'Non-zero monthly balance';
                }

                row.appendChild(cell);
            });

            tbody.appendChild(row);
        }

        const footerCells = document.querySelectorAll('.balance-table tfoot tr td');
        if (footerCells.length >= 5) {
            totals.forEach((total, index) => {
                footerCells[index + 1].textContent = formatMoney(total);
                footerCells[index + 1].classList.remove('balance-value-nonzero');
                footerCells[index + 1].style.fontWeight = '';
                footerCells[index + 1].style.color = '';
                footerCells[index + 1].style.cursor = '';
                footerCells[index + 1].removeAttribute('title');
            });
        }
    }
    async function loadDetails(customer) {
        const customerId = customer && typeof customer === 'object' ? Number(value(customer, 'ID') || 0) : 0;
        const code = customer && typeof customer === 'object' ? value(customer, 'Code') : customer;
        showBusy('Loading customer details...');
        try {
            const detailsUrl = customerId > 0
                ? `${API_BASE}/details?id=${encodeURIComponent(customerId)}&storeCode=${encodeURIComponent(storeCode())}`
                : `${API_BASE}/details?storeCode=${encodeURIComponent(storeCode())}&customerCode=${encodeURIComponent(code)}`;
            const result = await api(detailsUrl);
            const c = result.data || {}; state.isNew = false; state.current = c; state.original = JSON.stringify(c);
            set('customerNumber', value(c, 'Code'));
            setCustomerCodeEditable(false); set('customerDescription', value(c, 'Description'));
            await loadCategories(value(c, 'Category'));
            await loadVatTypes(value(c, 'TaxCode'));
            await loadPriceLists(value(c, 'PriceRegime'));
            mappings.forEach(m => {
                const v = value(c, m.column);
                if (m.type === 'date') set(m.id, v && !String(v).startsWith('0001') ? String(v).slice(0, 10) : '');
                else if (['creditLimit', 'cgicFee', 'discount'].includes(m.id)) set(m.id, v == null || v === '' ? '' : formatMoney(parseCompanyNumber(v)));
                else set(m.id, v);
            });
            ensureOption($('customerStore'), value(c, 'Store'));
            setCheck('blocked', value(c, 'Blocked'));
            setCheck('cashCustomer', value(c, 'CashAccount'));
            setCheck('hideCredit', value(c, 'hide_credit_limit'));
            set('vatCode', value(c, 'TaxCode')); set('priceList', value(c, 'PriceRegime'));
            set('promotionPriceList', value(c, 'PromoCode')); set('terms', value(c, 'terms'));
            set('bankStatementRef', value(c, 'reference'));
            const method = Number(value(c, 'open_item') || 0) === 1 ? 'open' : 'balance';
            const radio = document.querySelector(`input[name="processingMethod"][value="${method}"]`); if (radio) radio.checked = true;
            renderBalances(c);
            const status = document.querySelector('.p-status'); if (status) status.textContent = `● ${value(c, 'Code')} · ${value(c, 'Description') || 'Customer record'}`;
        } finally { hideBusy(); }
    }
    async function loadList(search = '') {
        showBusy('Loading customers...');
        try {
            const result = await api(`${API_BASE}/list?storeCode=${encodeURIComponent(storeCode())}&search=${encodeURIComponent(search)}`);
            state.customers = result.data || []; state.index = state.customers.length ? 0 : -1;
            if (!state.customers.length) { state.current = null; state.original = null; clearForm(); set('customerNumber', ''); set('customerDescription', ''); setCustomerCodeEditable(true); throw new Error('No customers were found for this store/search.'); }
            await loadDetails(state.customers[0]);
        } finally { hideBusy(); }
    }
    async function navigate(index) {
        if (!state.customers.length) return;
        state.index = Math.max(0, Math.min(index, state.customers.length - 1));
        await loadDetails(state.customers[state.index]);
    }
    function buildPayload() {
        const payload = { Category: $('customerCategory').value, Blocked: $('blocked').checked ? 1 : 0, CashAccount: $('cashCustomer').checked ? 1 : 0, hide_credit_limit: $('hideCredit').checked ? 1 : 0, open_item: document.querySelector('input[name="processingMethod"]:checked')?.value === 'open' ? 1 : 0, TaxCode: $('vatCode').value, PriceRegime: $('priceList').value, PromoCode: $('promotionPriceList').value, terms: $('terms').value };
        mappings.forEach(m => {
            const el = $(m.id);
            if (!el) return;
            payload[m.column] = ['creditLimit', 'cgicFee', 'discount'].includes(m.id) ? parseCompanyNumber(el.value) : el.value;
        });
        if (state.isNew) { payload.Code = $('customerNumber').value.trim(); payload.Store = storeCode(); }
        return payload;
    }
    async function saveCustomer() {
        const code = String($('customerNumber')?.value || '').trim();
        if (!code) return alert('Customer code is required.');
        if (!storeCode()) return alert('Please select a store.');
        if (!$('customerDescription').value.trim()) return alert('Customer description is required.');
        if (!$('customerCategory').value) return alert('Select a customer category.');

        showBusy(state.isNew ? 'Creating new customer...' : 'Saving customer changes...');
        try {
            const payload = buildPayload();
            if (state.isNew) {
                const result = await api(`${API_BASE}/create`, { method: 'POST', body: JSON.stringify(payload) });
                state.isNew = false;
                setCustomerCodeEditable(false);
                await loadList($('customerSearch')?.value.trim() || '');
                const createdId = Number(result.id || 0);
                const createdIndex = state.customers.findIndex(c => Number(value(c, 'ID')) === createdId);
                if (createdIndex >= 0) await navigate(createdIndex);
            } else {
                if (!state.current) return alert('Select a customer first, or click Add to create one.');
                const customerId = Number(value(state.current, 'ID') || 0);
                const updateUrl = customerId > 0
                    ? `${API_BASE}/update?id=${encodeURIComponent(customerId)}`
                    : `${API_BASE}/update?storeCode=${encodeURIComponent(storeCode())}&customerCode=${encodeURIComponent(code)}`;
                await api(updateUrl, { method: 'PUT', body: JSON.stringify(payload) });
                await loadDetails(state.current);
            }
        } catch (e) { alert(e.message); }
        finally { hideBusy(); }
    }
    async function startNewCustomer() {
        state.isNew = true;
        state.current = null;
        state.original = null;
        clearForm();
        setCustomerCodeEditable(true);
        set('customerNumber', '');
        set('customerDescription', '');
        await loadCategories();
        await loadVatTypes('');
        await loadPriceLists('');
        const category = $('customerCategory');
        if (category?.options.length) category.selectedIndex = 0;
        setCheck('blocked', false);
        setCheck('cashCustomer', false);
        setCheck('hideCredit', false);
        renderBalances({});
        const status = document.querySelector('.p-status');
        if (status) status.textContent = '● New customer';
        $('customerNumber')?.focus();
    }
    function bindTabsAndCopy() {
        $('generateBankPaymentReference')?.addEventListener('click', () => {
            const code = $('customerNumber').value.trim().toUpperCase();
            if (!code) { alert('Enter or select a customer number first.'); return; }
            if (code.length > 100) { alert('Customer number exceeds the reference length. Enter a custom reference.'); return; }
            const input = $('bankPaymentReference');
            if (input.value.trim() && input.value.trim() !== code && !confirm('Replace the current payment reference?')) return;
            input.value = code;
        });
        $('copyBankPaymentReference')?.addEventListener('click', async () => {
            const input = $('bankPaymentReference');
            const reference = input.value.trim().toUpperCase();
            if (!reference) { alert('Enter or generate a payment reference first.'); return; }
            try { await navigator.clipboard.writeText(reference); alert('Payment reference copied. Save any changes before sharing it.'); }
            catch { input.focus(); input.select(); alert('Press Ctrl+C to copy the selected reference.'); }
        });
        document.querySelectorAll('.tab-button').forEach(button => button.addEventListener('click', () => {
            const target = button.dataset.tab;
            document.querySelectorAll('.tab-button').forEach(tab => { const active = tab === button; tab.classList.toggle('active', active); tab.setAttribute('aria-selected', active ? 'true' : 'false'); });
            document.querySelectorAll('.tab-panel').forEach(panel => panel.classList.toggle('active', panel.id === `panel-${target}`));
        }));
        $('copyPhysical')?.addEventListener('click', () => {
            [['physicalUnit', 'deliveryUnit'], ['physicalComplex', 'deliveryComplex'], ['physicalStreetNo', 'deliveryStreetNo'], ['physicalStreet', 'deliveryStreet'], ['physicalSuburb', 'deliverySuburb'], ['physicalCity', 'deliveryCity'], ['physicalProvince', 'deliveryProvince'], ['physicalPostal', 'deliveryPostal'], ['physicalCountry', 'deliveryCountry']].forEach(([a, b]) => set(b, $(a).value));
        });
    }
    function bindToolbar() {
        document.querySelectorAll('[data-action]').forEach(button => button.addEventListener('click', async () => {
            try {
                switch (button.dataset.action) {
                    case 'Close': if (confirm('Close customer maintenance? Unsaved changes may be lost.')) window.parent?.postMessage({ type: 'backoffice:close-module', page: 'Customers' }, '*'); break;
                    case 'Save': await saveCustomer(); break;
                    case 'First': await navigate(0); break;
                    case 'Previous': await navigate(state.index - 1); break;
                    case 'Next': await navigate(state.index + 1); break;
                    case 'Last': await navigate(state.customers.length - 1); break;
                    case 'Reject': if (state.isNew) { state.isNew = false; await loadList($('customerSearch')?.value.trim() || ''); } else if (state.current) await loadDetails(state.current); break;
                    case 'Add': await startNewCustomer(); break;
                    case 'Delete': alert('Customer deletion is not enabled.'); break;
                }
            } catch (e) { alert(e.message); }
        }));
    }
    let searchTimer;
    function init() {
        bindTabsAndCopy(); bindToolbar(); bindSalesRepLookup(); bindCustomerLookup();
        const creditLimit = $('creditLimit');
        if (creditLimit) {
            // Keep the credit limit editable while displaying company currency/culture.
            creditLimit.type = 'text';
            creditLimit.inputMode = 'decimal';
            creditLimit.autocomplete = 'off';
            creditLimit.disabled = false;
            creditLimit.readOnly = false;
            creditLimit.removeAttribute('readonly');
            creditLimit.removeAttribute('disabled');
        }

        // Currency fields are stored as numeric values. Show the configured
        // currency symbol and culture when not editing, and plain numbers while focused.
        ['creditLimit', 'cgicFee', 'discount'].forEach(id => {
            const input = $(id);
            if (!input || input.dataset.currencyFormattingBound === 'true') return;
            input.dataset.currencyFormattingBound = 'true';
            input.type = 'text';
            input.inputMode = 'decimal';
            input.autocomplete = 'off';

            input.addEventListener('focus', () => {
                const raw = input.value.trim();
                if (raw) input.value = String(parseCompanyNumber(raw));
            });
            input.addEventListener('blur', () => {
                const raw = input.value.trim();
                if (raw) input.value = formatMoney(parseCompanyNumber(raw));
            });
        });
        setCustomerCodeEditable(true);
        $('customerSearch')?.addEventListener('input', () => {
            clearTimeout(searchTimer); searchTimer = setTimeout(async () => { try { await loadList($('customerSearch').value.trim()); } catch (e) { if (!/No customers/.test(e.message)) alert(e.message); } }, 300);
        });
        $('customerStore')?.addEventListener('change', async () => {
            if (!storeCode()) return;
            try { await loadList($('customerSearch').value.trim()); }
            catch (e) { if (!/No customers/.test(e.message)) alert(e.message); }
        });
        showBusy('Loading stores...');
        loadStores()
            .then(() => Promise.all([loadVatTypes(''), loadPriceLists('')]))
            .then(() => loadList())
            .catch(e => alert(e.message))
            .finally(hideBusy);
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
