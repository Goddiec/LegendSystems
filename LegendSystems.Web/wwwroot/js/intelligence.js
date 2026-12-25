(() => {
    'use strict';
    const form = document.getElementById('intelForm');
    const input = document.getElementById('intelQuery');
    const result = document.getElementById('intelResult');
    const workspace = document.getElementById('intel');
    const intro = document.getElementById('intelIntro');
    const actions = document.createElement('div');
    actions.className = 'intel-session-actions';
    const status = document.createElement('p');
    status.setAttribute('role', 'status');
    const button = (label, action) => {
        const element = document.createElement('button');
        element.type = 'button';
        element.textContent = label;
        element.addEventListener('click', action);
        return element;
    };
    let restoredHistory = false, historySelection = 0;
    let conversation, pending, mode = 'ask', nextPage = 1;
    const request = (route, options) => window.backOfficeFetch(window.apiUrl('api/intelligence/' + route), options);
    const stop = button('Stop', () => pending?.abort());
    stop.hidden = true;
    const clear = button('New conversation', async () => {
        historySelection++;
        pending?.abort();
        pending = null;
        conversation = null;
        restoredHistory = false;
        result.replaceChildren();
        result.hidden = true;
        intro.hidden = false;
        input.value = '';
        nextPage = 1;
        resizeInput();
        setMode('ask');
        setPanel('closed');
        workspace.classList.remove('intel-conversation');
        stop.hidden = true;
        status.textContent = '';
        status.classList.remove('intel-busy');
        updateJump();
        input.focus({ preventScroll: true });
        try { await request('conversation', { method: 'DELETE' }); } catch { /* Local display is already cleared. */ }
    });
    const title = document.createElement('strong');
    title.className = 'intel-conversation-title';
    title.textContent = 'Business Intelligence';
    actions.append(title, clear, stop);
    workspace.prepend(actions);
    form.before(status);
    status.className = 'intel-status';
    const jump = button('↓', () => result.scrollTo({
        top: result.scrollHeight,
        behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth'
    }));
    jump.className = 'intel-jump';
    jump.hidden = true;
    jump.title = 'Scroll to latest message';
    jump.setAttribute('aria-label', jump.title);
    const composer = document.createElement('div');
    composer.className = 'intel-composer';
    form.before(composer);
    composer.append(jump, status, form);
    const atBottom = () => result.scrollHeight - result.clientHeight - result.scrollTop < 48;
    function updateJump() { jump.hidden = result.hidden || atBottom(); }
    result.addEventListener('scroll', updateJump, { passive: true });
    new ResizeObserver(updateJump).observe(result);
    function resizeInput() {
        input.style.height = 'auto';
        input.style.height = input.scrollHeight + 'px';
    }
    input.addEventListener('input', resizeInput);
    input.addEventListener('keydown', event => {
        if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return;
        event.preventDefault();
        if (!event.repeat && !pending) form.requestSubmit();
    });

    const shell = document.createElement('div');
    shell.className = 'intel-shell';
    workspace.before(shell);
    actions.classList.add('intel-workspace-header');
    shell.append(actions, workspace);
    const historyPanel = document.createElement('aside');
    historyPanel.className = 'intel-history-panel';
    historyPanel.setAttribute('aria-label', 'Conversation history');
    const header = document.createElement('header');
    const historySearch = document.createElement('input');
    historySearch.type = 'search';
    historySearch.placeholder = 'Search conversations';
    historySearch.setAttribute('aria-label', 'Search conversations');
    const historyList = document.createElement('div');
    historyList.className = 'intel-history-list';
    const historyStatus = document.createElement('p');
    historyStatus.setAttribute('role', 'status');
    let panelState = 'closed', historyPage = 1, historySequence = 0, width = 320;
    let restoredStamp;
    try { width = Number(localStorage.getItem('backoffice.intelligence.history-width')) || width; } catch { /* Optional preference. */ }
    width = Math.min(540, Math.max(280, width));
    shell.style.setProperty('--intel-history-width', width + 'px');
    function setPanel(state) {
        panelState = state;
        shell.dataset.history = state;
        historyPanel.hidden = state === 'closed';
        historyToggle.setAttribute('aria-expanded', String(state !== 'closed'));
        if (state === 'closed') historyToggle.focus({ preventScroll: true });
    }
    const historyToggle = button('◫', () => {
        if (panelState !== 'closed') return setPanel('closed');
        setPanel('normal');
        refreshHistory();
    });
    historyToggle.setAttribute('aria-expanded', 'false');
    historyToggle.setAttribute('aria-label', 'History');
    historyToggle.title = 'History';
    actions.append(historyToggle);
    const headerTitle = addText(header, 'strong', '');
    addText(headerTitle, 'span', '◴').setAttribute('aria-hidden', 'true');
    headerTitle.append(document.createTextNode(' History'));
    const controls = document.createElement('div');
    for (const [icon, label, state] of [['−','Minimize','collapsed'],['⤢','Maximize or restore','toggle'],['×','Close','closed']]) {
        const control = button(icon, () => setPanel(state === 'toggle' ? (panelState === 'maximized' ? 'normal' : 'maximized') : state));
        control.title = label;
        control.setAttribute('aria-label', label + ' history');
        controls.append(control);
    }
    header.append(controls);
    const expand = button('☰', () => setPanel('normal'));
    expand.className = 'intel-history-expand';
    expand.setAttribute('aria-label', 'Expand history');
    const resize = document.createElement('div');
    resize.className = 'intel-history-resize';
    resize.tabIndex = 0;
    resize.setAttribute('role', 'separator');
    resize.setAttribute('aria-label', 'Resize history');
    resize.setAttribute('aria-orientation', 'vertical');
    function setWidth(value) {
        width = Math.min(540, Math.max(280, value));
        shell.style.setProperty('--intel-history-width', width + 'px');
        try { localStorage.setItem('backoffice.intelligence.history-width', String(width)); } catch { /* Optional preference. */ }
    }
    resize.addEventListener('pointerdown', event => {
        resize.setPointerCapture(event.pointerId);
        const origin = event.clientX, original = width;
        const move = next => setWidth(original + origin - next.clientX);
        resize.addEventListener('pointermove', move);
        resize.addEventListener('lostpointercapture', () => resize.removeEventListener('pointermove', move), { once: true });
    });
    resize.addEventListener('keydown', event => {
        if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
        event.preventDefault();
        setWidth(width + (event.key === 'ArrowLeft' ? 16 : -16));
    });
    const more = button('More conversations', () => { historyPage++; refreshHistory(true); });
    const searchBox = document.createElement('label');
    searchBox.className = 'intel-history-search';
    addText(searchBox, 'span', '⌕').setAttribute('aria-hidden', 'true');
    searchBox.append(historySearch);
    const newChat = button('', () => clear.click());
    newChat.className = 'intel-history-new';
    addText(newChat, 'span', '+').setAttribute('aria-hidden', 'true');
    newChat.append(document.createTextNode(' New conversation'));
    const footer = document.createElement('footer');
    footer.className = 'intel-history-footer';
    const databaseIcon = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    databaseIcon.setAttribute('viewBox', '0 0 16 16');
    databaseIcon.setAttribute('aria-hidden', 'true');
    const databaseShape = document.createElementNS(databaseIcon.namespaceURI, 'path');
    databaseShape.setAttribute('d', 'M3 4v8c0 3 10 3 10 0V4M3 8c0 3 10 3 10 0M3 4c0-3 10-3 10 0S3 7 3 4');
    databaseIcon.append(databaseShape);
    footer.append(databaseIcon);
    const persistence = addText(footer, 'span', 'Checking company history…');
    persistence.setAttribute('role', 'status');
    historyPanel.append(resize, expand, header, searchBox, newChat, historyStatus, historyList, more, footer);
    shell.append(historyPanel);
    historyPanel.hidden = true;
    shell.dataset.history = 'closed';
    historySearch.addEventListener('input', () => refreshHistory());

    async function getHistoryAccess() {
        try {
            const response = await request('history-context', { cache: 'no-store' });
            return response.ok ? await response.json() : null;
        } catch { return null; }
    }

    async function refreshHistory(append = false) {
        const seq = ++historySequence;
        if (!append) { historyPage = 1; historyList.replaceChildren(); }
        try {
            const query = new URLSearchParams({ page: String(historyPage), search: historySearch.value.trim() });
            const response = await request('history?' + query);
            if (!response.ok) throw new Error('Server history is unavailable.');
            const rows = await response.json();
            if (seq !== historySequence) return;
            persistence.textContent = 'Saved to company database';
            footer.dataset.available = 'true';
            more.hidden = rows.length !== 20;
            historyStatus.textContent = !append && !rows.length ? 'No saved conversations.' : '';
            let group;
            for (const chat of rows) {
                const midnight = new Date();
                midnight.setHours(0, 0, 0, 0);
                const activity = new Date(chat.updated);
                const days = Math.ceil((midnight - activity) / 86400000);
                const next = chat.archived ? 'Archived' : chat.pinned ? 'Pinned' : days <= 0 ? 'Today' :
                    days === 1 ? 'Yesterday' : days <= 7 ? 'Previous 7 days' : days <= 30 ? 'Previous 30 days' : 'Older';
                if (group !== next) addText(historyList, 'h4', next);
                group = next;
                const row = document.createElement('div');
                row.className = 'intel-history-row';
                const open = button('', () => restoreChat(chat.id));
                open.title = chat.title;
                addText(open, 'span', '◌').setAttribute('aria-hidden', 'true');
                const labels = addText(open, 'span', '');
                addText(labels, 'strong', chat.title);
                const stamp = new Date(chat.updated);
                addText(labels, 'small', days <= 0 ? stamp.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) :
                    stamp.toLocaleDateString([], { dateStyle: 'medium' }));
                if (conversation === chat.id) open.setAttribute('aria-current', 'true');
                const menu = document.createElement('details');
                const summary = addText(menu, 'summary', '⋯');
                summary.setAttribute('aria-label', 'Actions for ' + chat.title);
                menu.append(button('Rename', () => {
                    const title = prompt('Conversation title', chat.title)?.trim().slice(0, 100);
                    if (title) changeChat(chat.id, { title });
                }), button(chat.pinned ? 'Unpin' : 'Pin', () => changeChat(chat.id, { pinned: !chat.pinned })),
                button(chat.archived ? 'Unarchive' : 'Archive', () => changeChat(chat.id, { archived: !chat.archived })),
                button('Delete', () => { if (confirm('Permanently delete this conversation?')) changeChat(chat.id); }));
                row.append(open, menu);
                historyList.append(row);
            }
        } catch (error) {
            if (seq === historySequence) {
                historyStatus.textContent = error.message;
                persistence.textContent = 'Company database history unavailable';
                footer.dataset.available = 'false';
            }
        }
    }

    async function changeChat(id, update) {
        try {
            const response = await request('history/' + id, update ? {
                method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(update)
            } : { method: 'DELETE' });
            if (!response.ok) throw new Error('The conversation could not be changed.');
            if (!update && conversation === id) clear.click();
            await refreshHistory();
        } catch (error) { historyStatus.textContent = error.message; }
    }

    async function restoreChat(id) {
        const selected = ++historySelection;
        if (pending) {
            historyStatus.textContent = 'Finish or stop the current response before switching conversations.';
            return;
        }
        try {
            const access = await getHistoryAccess();
            if (!access) throw new Error('Current company access could not be verified.');
            const response = await request('history/' + id);
            if (!response.ok) throw new Error('This conversation is unavailable under your current permissions.');
            const data = await response.json();
            if (pending || selected !== historySelection) return;
            result.replaceChildren();
            status.textContent = '';
            restoredStamp = access;
            restoredHistory = true;
            for (const turn of data.turns) show(startTurn(turn.question), { conversation: id, result: turn.result }, turn.question);
            if (matchMedia('(max-width: 760px)').matches) setPanel('closed');
            else refreshHistory();
            scrollConversation();
        } catch (error) { historyStatus.textContent = error.message; }
    }

    document.addEventListener('visibilitychange', async () => {
        if (document.hidden || !restoredHistory || !restoredStamp) return;
        const latest = await getHistoryAccess();
        if (!latest || latest.company !== restoredStamp.company || latest.user !== restoredStamp.user ||
            latest.fingerprint !== restoredStamp.fingerprint) {
            clear.click();
            status.textContent = 'Saved results were cleared because access could not be verified.';
        }
    });

    function setMode(value) {
        mode = value;
        document.querySelectorAll('.intel-modes [data-mode]').forEach(b =>
            b.setAttribute('aria-pressed', String(b.dataset.mode === mode)));
    }
    document.querySelectorAll('.intel-modes [data-mode]').forEach(b => b.addEventListener('click', () => {
        setMode(b.dataset.mode);
        input.focus();
    }));
    document.querySelectorAll('#intel [data-q]').forEach(b => b.addEventListener('click', () => {
        input.value = b.dataset.q;
        setMode('search');
        input.focus();
    }));
    document.getElementById('intelLibrary').onclick = () => window.openLearningCentre();

    function addText(parent, tag, text) {
        const element = document.createElement(tag);
        element.textContent = text;
        parent.append(element);
        return element;
    }
    function exportRows(headings, rows) {
        // Keep text cells inert when CSV is opened in a spreadsheet.
        const cell = value => {
            const text = String(value);
            const prefix = /^[=+@-]/.test(text.trimStart()) || /^[\t\r\n]/.test(text) ? "'" : '';
            return '"' + prefix + text.replaceAll('"', '""') + '"';
        };
        const blob = new Blob([[headings, ...rows].map(row => row.map(value => typeof value === 'number' ? value : cell(value ?? '')).join(',')).join('\r\n')], { type: 'text/csv;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const anchor = document.createElement('a');
        anchor.href = url;
        anchor.download = 'backoffice-intelligence.csv';
        anchor.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
    function scrollConversation() {
        result.scrollTop = result.scrollHeight;
        updateJump();
    }
    function startTurn(question) {
        workspace.classList.add('intel-conversation');
        intro.hidden = true;
        result.hidden = false;
        const bubble = addText(result, 'p', question);
        bubble.className = 'intel-question';
        const article = document.createElement('article');
        article.className = 'intel-answer';
        result.append(article);
        scrollConversation();
        return article;
    }
    function iconButton(label, path, action) {
        const element = button('', action);
        element.title = label;
        element.setAttribute('aria-label', label);
        const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        svg.setAttribute('viewBox', '0 0 24 24');
        svg.setAttribute('aria-hidden', 'true');
        const shape = document.createElementNS(svg.namespaceURI, 'path');
        shape.setAttribute('d', path);
        svg.append(shape);
        element.append(svg);
        return element;
    }
    function show(article, payload, question) {
        if (payload.clarification) {
            addText(article, 'p', payload.clarification);
            return;
        }
        if (payload.document) {
            const document = payload.document;
            addText(article, 'h4', document.name);
            if (document.kind === 'CSV') {
                addText(article, 'p', document.rows + ' data rows');
                addText(article, 'p', 'Columns ' + document.columns.join(', '));
            } else {
                addText(article, 'p', document.lines + ' lines');
                for (const line of document.matches) addText(article, 'p', line);
                if (!document.matches.length) addText(article, 'p', 'No matching text was found.');
            }
            return;
        }
        const data = payload.result;
        conversation = payload.conversation;
        let locale;
        try { locale = data.locale ? Intl.getCanonicalLocales(data.locale)[0] : undefined; } catch { /* Invalid configuration uses the browser locale. */ }
        const number = new Intl.NumberFormat(locale, { maximumFractionDigits: 3 });
        const money = data.currency ? new Intl.NumberFormat(locale, { style: 'currency', currency: data.currency }) : number;
        const financial = !['units', 'stock'].includes(data.metric);
        const format = value => (financial ? money : number).format(value);
        const date = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeZone: 'UTC' });
        const start = new Date(data.from);
        const end = new Date(Date.parse(data.until) - 86400000);
        const period = data.group === 'inactive' ? 'Since ' + date.format(start) :
            ['stock', 'stock-value', 'receivable'].includes(data.metric) ? 'As of ' + date.format(start) :
            +start === +end ? date.format(start) : date.formatRange(start, end);
        const ledger = data.metric === 'ledger';
        const documents = data.group === "documents";
        const supplier = data.metric === "suppliers";
        const [headline, labelHeading, valueHeading] = ({
            product: ['Top-selling products', 'Item code', 'Quantity sold'],
            'sold-items': ['Items sold', 'Item code', 'Net quantity sold'],
            branch: ['Sales by branch', 'Store code', 'Net sales'],
            month: ['Monthly sales', 'Month', 'Net sales'],
            day: ['Daily sales', 'Date', 'Net sales'],
            forecast: ['Estimated net sales', 'Date', 'Forecast net sales'],
            reorder: ['Below reorder minimum', 'Store and item code', 'On hand'],
            inactive: ['Items without recent sales', 'Item code', 'On hand'],
            stock: ['Stock availability', 'Item code', 'On hand'],
            valuation: ['Stock valuation', 'Measure', 'Inventory value'],
            gross: ['Gross profit', 'Measure', 'Gross profit'],
            overdue: ['Overdue customer balances', 'Store · customer code', 'Overdue amount'],
            balance: ['Outstanding customer balances', 'Store · customer code', 'Outstanding amount'],
            due: ['Supplier invoices due', 'Store · supplier code', 'Amount due'],
            directory: supplier ? ['Suppliers', 'Supplier code', 'Supplier name'] : ['Customers', 'Customer code', 'Customer name'],
            ledger: ['Ledger account balances', 'Account code', 'Account description'],
            'zero-ledger': ['Ledger accounts with zero current balance', 'Account code', 'Account description'],
            documents: [data.metric === 'credit-notes' ? 'Credit notes' : 'Tax invoices', 'Document number', 'Document date'],
            users: ['Company users', 'Username', 'Name or description'],
            buyers: ['Customers who purchased', 'Customer code', 'Customer name']
        })[data.group] || ['Sales excluding tax', 'Measure', 'Net sales'];
        const product = ['product', 'sold-items'].includes(data.group);
        const itemListing = data.group === 'sold-items';
        const stockDetails = data.metric === 'stock' && data.pageSize > 0;
        const scalar = data.total != null && !['forecast', 'day', 'month', 'branch'].includes(data.group);
        const headings = product ? [itemListing ? 'Row' : 'Rank', labelHeading, 'Product description', valueHeading] :
            scalar ? ['Reporting period', valueHeading] : stockDetails ? ['Item or store · item code', 'Item description', valueHeading] : [labelHeading, valueHeading];
        const users = data.metric === 'users';
        const customers = data.metric === 'customers' || supplier;
        if (ledger) headings.push('Category', 'Store code', 'Store name', 'Current accounting year', 'Previous accounting year');
        if (documents) headings.push('Store', 'Customer code', 'Customer name');
        const trade = ['receivable', 'payable'].includes(data.metric);
        if (trade) headings.splice(1, 0, data.metric === 'receivable' ? 'Customer name' : 'Supplier name');
        if (users) headings.push('User group', 'Account status');
        const buyers = data.group === 'buyers';
        if (buyers) headings.push('Sales invoices', 'Last purchase');
        if ((product || buyers || documents) && data.includesNetSales) headings.push(documents ? 'Amount excluding tax' : 'Net sales');
        const rows = scalar ? [[period, data.total]] : data.rows.map((row, index) => product ?
            [(itemListing ? (data.page - 1) * data.pageSize : 0) + index + 1, row.label, row.description ?? '', row.value, ...(data.includesNetSales ? [row.netSales] : [])] :
            ledger ? [row.label, row.description, row.category, row.storeCode, row.storeName, row.value, row.priorBalance] :
            documents ? [row.label, row.lastPurchase, row.storeCode, row.accountCode, row.description,
                ...(data.includesNetSales ? [row.netSales] : [])] : stockDetails ? [row.label, row.description ?? '', row.value] : users ? [row.label, row.description, row.groupName, row.accountStatus] : customers ? [row.label, row.description ?? '',
                ...(buyers ? [row.value, row.lastPurchase, ...(data.includesNetSales ? [row.netSales] : [])] : [])] : trade ? [row.label, row.description ?? '', row.value] : [row.label, row.value]);

        addText(article, 'h3', headline);
        if (data.fiscalLabel) addText(article, 'p', data.fiscalLabel).className = 'intel-period';
        if (data.group !== 'directory' && !users && !ledger) addText(article, 'p', period).className = 'intel-period';
        if (data.totalUnits != null) addText(article, 'p', 'Net quantity across matching items ' + number.format(data.totalUnits));
        if (data.totalNetSales != null) addText(article, 'p', 'Net sales across matching items ' + money.format(data.totalNetSales));
        if (data.total != null) addText(article, 'strong', format(data.total)).className = 'intel-amount';
        const previousPeriod = data.previousFrom && data.previousUntil
            ? date.formatRange(new Date(data.previousFrom), new Date(Date.parse(data.previousUntil) - 86400000)) : null;
        if (data.previous != null) {
            addText(article, 'p', (data.fiscalComparisonLabel || 'Previous period') + (previousPeriod ? ' (' + previousPeriod + ')' : '') + ' ' + format(data.previous));
            addText(article, 'p', 'Difference from previous period ' + format(data.total - data.previous));
        }
        if (data.changePercent != null) {
            const percentage = new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits: 1 });
            addText(article, 'p', 'Change ' + percentage.format(data.changePercent / 100));
        }
        if (!rows.length) addText(article, 'p', buyers ? 'No customers made qualifying purchases in your assigned stores during this period.' : 'No matching records in your assigned stores.');
        const requestedChart = data.chart && !['none', 'table'].includes(data.chart);
        const comparison = data.previous != null && data.total != null;
        const chartRows = comparison ? [{ label: 'Current period', value: data.total },
            { label: 'Previous period', value: data.previous }] : data.rows;
        const chartable = comparison || ['forecast', 'branch', 'month', 'day', 'product'].includes(data.group);
        if (data.chart !== 'table' && chartable && chartRows.length > 0 && chartRows.length <= 24 &&
            (requestedChart || comparison || ['forecast', 'branch', 'month', 'day'].includes(data.group))) {
            const chart = document.createElement('div');
            chart.className = 'intel-chart';
            const selector = document.createElement('select');
            selector.setAttribute('aria-label', 'Chart style');
            selector.add(new Option('Bars', 'bars'));
            if (['forecast', 'day', 'month'].includes(data.group) && chartRows.length > 1) selector.add(new Option('Line', 'line'));
            const share = data.group === 'branch' && chartRows.every(row => row.value >= 0) &&
                chartRows.some(row => row.value > 0);
            if (share) selector.add(new Option('Share', 'share'));
            const preferred = data.chart === 'pie' ? 'share' : data.chart === 'line' || (['forecast', 'day', 'month'].includes(data.group) && data.chart !== 'bar') ? 'line' : 'bars';
            if ([...selector.options].some(option => option.value === preferred)) selector.value = preferred;
            else if (requestedChart) addText(article, 'p', 'That chart type does not fit these results. Showing bars instead.');
            function paint() {
                chart.replaceChildren();
                const maximum = Math.max(1, ...chartRows.map(row => Math.abs(row.value)));
                if (selector.value === 'line') {
                    const canvas = document.createElement('canvas');
                    canvas.width = 620;
                    canvas.height = 180;
                    canvas.setAttribute('aria-label', 'Sales trend. Exact values appear in the table.');
                    canvas.setAttribute('role', 'img');
                    chart.append(canvas);
                    const ctx = canvas.getContext('2d');
                    if (!ctx) return;
                    const minimum = Math.min(0, ...chartRows.map(row => row.value));
                    ctx.strokeStyle = getComputedStyle(article).color;
                    ctx.lineWidth = 3;
                    ctx.beginPath();
                    chartRows.forEach((row, index) => {
                        const x = 14 + 592 * index / (chartRows.length - 1);
                        const y = 166 - 152 * (row.value - minimum) / (maximum - minimum);
                        if (index) ctx.lineTo(x, y);
                        else ctx.moveTo(x, y);
                    });
                    ctx.stroke();
                    return;
                }
                if (selector.value === 'share') {
                    const disk = document.createElement('div');
                    disk.className = 'intel-chart-share';
                    disk.setAttribute('role', 'img');
                    disk.setAttribute('aria-label', 'Branch sales share. Exact values appear in the table.');
                    const total = chartRows.reduce((sum, row) => sum + row.value, 0);
                    let start = 0;
                    disk.style.backgroundImage = 'conic-gradient(' + chartRows.map((row, index) => {
                        const end = start + row.value / total * 100;
                        const sector = 'hsl(' + ((index * 137.508) % 360) + ' 65% 46%) ' + start + '% ' + end + '%';
                        start = end;
                        return sector;
                    }).join(',') + ')';
                    chart.append(disk);
                    return;
                }
                for (const row of chartRows) {
                    const item = document.createElement('div');
                    addText(item, 'span', row.label);
                    const bar = document.createElement('meter');
                    bar.min = chartRows.some(r => r.value < 0) ? -maximum : 0;
                    bar.max = maximum;
                    bar.value = row.value;
                    bar.setAttribute('aria-label', row.label + ' ' + format(row.value));
                    item.append(bar);
                    addText(item, 'span', format(row.value));
                    chart.append(item);
                }
            }
            selector.addEventListener('change', paint);
            if (selector.options.length > 1) article.append(selector);
            article.append(chart);
            paint();
        } else if (requestedChart) {
            addText(article, 'p', 'These results do not provide a suitable chart series. Use the amount or table below.');
        }
        if (!scalar && rows.length) {
            const wrapper = document.createElement('div');
            wrapper.className = 'intel-table-scroll';
            wrapper.tabIndex = 0;
            wrapper.setAttribute('role', 'region');
            wrapper.setAttribute('aria-label', headline + ' results');
            const table = document.createElement('table');
            const header = table.createTHead().insertRow();
            const numeric = index => ledger ? index >= 5 : documents ? index === 5 : users ? false : product ? index === 0 || index >= 3 : stockDetails || trade ? index === 2 : customers ? buyers && (index === 2 || index === 4) : index === 1;
            headings.forEach((heading, index) => {
                const cell = addText(header, 'th', heading);
                cell.scope = 'col';
                cell.classList.toggle('intel-number', numeric(index));
            });
            const body = table.createTBody();
            for (const row of rows) {
                const line = body.insertRow();
                row.forEach((value, index) => {
                    const display = ((buyers && index === 3) || (documents && index === 1)) && value ? date.format(new Date(value)) : typeof value !== 'number' ? value ?? '—' :
                        buyers ? (index === 4 ? money : number).format(value) :
                        product ? (index === 4 ? money : number).format(value) : format(value);
                    addText(line, 'td', display).classList.toggle('intel-number', numeric(index));
                });
            }
            wrapper.append(table);
            article.append(wrapper);
        }
        if (data.pageSize > 0) {
            const start = (data.page - 1) * data.pageSize;
            const count = number.format(data.matchCount);
            addText(article, 'p', data.requestedLimit ?
                'Ranked results · ' + rows.length + ' of ' + count + ' matching' :
                rows.length ? 'Showing ' + number.format(start + 1) + '–' + number.format(start + rows.length) + ' of ' + count :
                    count + ' matching records.');
            if (!data.requestedLimit && (data.page > 1 || start + rows.length < data.matchCount)) {
                const navigation = document.createElement('div');
                navigation.className = 'intel-session-actions';
                const go = page => {
                    if (pending) return;
                    input.value = question;
                    setMode('search');
                    nextPage = page;
                    form.requestSubmit();
                };
                if (data.page > 1) navigation.append(button('Previous page', () => go(data.page - 1)));
                if (start + rows.length < data.matchCount) navigation.append(button('Next page', () => go(data.page + 1)));
                article.append(navigation);
            }
        }
        addText(article, 'p', data.definition).className = 'intel-definition';
        const scope = document.createElement('details');
        scope.className = 'intel-scope';
        addText(scope, 'summary', 'Data scope · ' + data.stores.length + ' assigned ' + (data.stores.length === 1 ? 'store' : 'stores'));
        addText(scope, 'p', data.stores.join(', '));
        if (!users) article.append(scope);

        const followups = document.createElement('div');
        followups.className = 'intel-session-actions intel-followups';
        const suggestions = ['sales', 'units'].includes(data.metric) ?
            ['Break down by branch', 'Compare with the previous month', 'Show the top 10 products'] : ({
                stock: ['Show stock on hand', 'Which products are below reorder minimum?', 'Show products with no sales in 90 days'],
                'stock-value': ['Show stock on hand', 'Which products are below reorder minimum?'],
                receivable: ['Which customers have overdue invoices?', 'Show outstanding customer balances'],
                payable: ['Show outstanding customer balances'],
                profit: ['Show total sales this month', 'Show the top 10 products this month']
            })[data.metric];
        if (suggestions) {
            for (const label of suggestions) {
                if ((label === 'Show stock on hand' && data.group === 'stock') ||
                    (label.includes('reorder minimum') && data.group === 'reorder') ||
                    (label.includes('90 days') && data.group === 'inactive') ||
                    (label.includes('overdue') && data.group === 'overdue') ||
                    (label === 'Show outstanding customer balances' && data.group === 'balance') ||
                    (label.startsWith('Break') && data.group === 'branch') ||
                    (label.startsWith('Show') && product) ||
                    (label.startsWith('Compare') && data.previous != null)) continue;
                followups.append(button(label, () => { input.value = label; form.requestSubmit(); }));
            }
            article.append(followups);
        }

        const tools = document.createElement('div');
        tools.className = 'intel-session-actions intel-result-tools';
        tools.append(iconButton('Copy answer', 'M8 8h12v12H8z M4 16V4h12', async () => {
            const displayRows = scalar ? [] : rows.map(row => row.map((value, index) =>
                typeof value !== 'number' ? value ?? '' : product || buyers ? (index === 4 ? money : number).format(value) : format(value)).join('\t'));
            const summary = [headline, period, scalar ? format(data.total) : headings.join('\t'), ...displayRows, data.definition];
            if (data.previous != null) summary.push('Previous period' + (previousPeriod ? ' (' + previousPeriod + ')' : '') + ' ' + format(data.previous));
            try { await navigator.clipboard.writeText(summary.join('\n')); status.textContent = 'Answer copied.'; }
            catch { status.textContent = 'Clipboard unavailable.'; }
        }));
        if (rows.length) tools.append(iconButton(data.pageSize > 0 ? 'Export page as CSV' : 'Export CSV', 'M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4', () => exportRows(headings, rows)));
        article.append(tools);
    }

    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (pending) return;
        const question = input.value.trim();
        if (!question) return;
        if (mode === 'learn' || (mode === 'ask' && /^(?:explain|what is meant by)\b/i.test(question) &&
            !/\b(?:show|compare|forecast|list|today|yesterday|this month|last month)\b/i.test(question))) {
            const words = question.toLowerCase().match(/[a-z]+/g) || [];
            const ignored = new Set(['what', 'when', 'which', 'where', 'create', 'process', 'with', 'does']);
            const guides = Object.entries(guideContent).map(([name, guide]) => ({
                name, guide, score: words.filter(word => word.length >= 4 && !ignored.has(word) &&
                    (name + ' ' + guide.text).toLowerCase().includes(word)).length
            })).filter(guide => guide.score > 0).sort((a, b) => b.score - a.score).slice(0, 3);
            const article = startTurn(question);
            const learning = new AbortController();
            pending = learning;
            stop.hidden = false;
            let verified = [];
            try {
                const response = await request('knowledge', { method: 'POST', signal: learning.signal, headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ text: question }) });
                if (response.ok) verified = (await response.json()).rules || [];
            } catch { /* Existing Learning Centre guides still work. */ }
            if (pending !== learning) return;
            pending = null;
            stop.hidden = true;
            if (!article.isConnected || learning.signal.aborted) return;
            for (const rule of verified) {
                addText(article, 'h3', rule.title);
                addText(article, 'p', rule.explanation);
                addText(article, 'small', rule.id + ' · Version ' + rule.version + ' · ' + rule.source);
            }
            if (!guides.length && !verified.length) addText(article, 'p', 'No guide matched. Browse the Learning Centre for more resources.');
            for (const match of guides) {
                addText(article, 'p', match.guide.text);
                article.append(button('Open ' + match.name, () => window.openGuide(match.name)));
            }
            scrollConversation();
            input.value = '';
            return;
        }
        const selected = window.intelSelectedFiles || [];
        if (selected.length > 1 || selected.some(file => file.size > 4096 || !/\.(txt|csv)$/i.test(file.name))) {
            status.textContent = 'Select one UTF-8 TXT or CSV file of up to 4 KB.';
            return;
        }
        const page = nextPage;
        nextPage = 1;
        const eventQuestion = !selected.length && /\b(?:birthdays?|born|date of birth|public holidays?|christmas|new year|special occasions?|announcements?|work anniversar(?:y|ies)|(?:company |important |upcoming )events?)\b/i.test(question);
        const controller = new AbortController();
        pending = controller;
        const article = startTurn(question);
        stop.hidden = false;
        status.classList.add('intel-busy');
        status.textContent = 'Searching…';
        try {
            let attachment;
            if (selected.length) {
                const file = selected[0];
                const bytes = new Uint8Array(await file.arrayBuffer());
                attachment = { name: file.name, content: btoa(String.fromCharCode(...bytes)) };
            }
            const send = eventQuestion ? (route, options) => window.backOfficeFetch(window.apiUrl('api/personalization/question'), options) : request;
            const response = await send('questions', { method: 'POST', signal: controller.signal,
                headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: question, conversation, externalInterpretation: mode === "ask", attachment, page }) });
            const payload = await response.json().catch(() => ({}));
            if (pending !== controller) return;
            if (!response.ok) throw new Error(response.status === 401 ? 'Your session expired. Sign in and reselect the company.' :
                payload.message === 'A licensed company session is required.' ? 'The company session is unavailable. Reselect the company before retrying.' :
                payload.message || (response.status === 403
                ? 'This report is outside your company licence or ERP permissions.' : 'Intelligence is unavailable.'));
            const followLatest = atBottom();
            if (eventQuestion) {
                addText(article, 'h3', payload.title || 'Company events');
                if (payload.events?.length) {
                    const formatter = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeZone: 'UTC' });
                    const list = document.createElement('ul');
                    for (const event of payload.events) addText(list, 'li', formatter.format(new Date(event.date)) + ' · ' + event.title);
                    article.append(list);
                } else if (Array.isArray(payload.events)) addText(article, 'p', 'No matching events are visible to you.');
            } else {
                show(article, payload, question);
                if (payload.saved && panelState !== 'closed') refreshHistory();
                if (payload.saved === false) {
                    persistence.textContent = 'Latest result was not saved';
                    footer.dataset.available = 'false';
                }
            }
            if (followLatest) scrollConversation();
            else updateJump();
            input.value = '';
            resizeInput();
            status.textContent = payload.result || eventQuestion ? (payload.saved === false ? 'Search completed. This result was not saved.' : 'Search completed.') : 'Response ready.';
        } catch (error) {
            if (pending === controller) {
                status.textContent = '';
                const followLatest = atBottom();
                const message = error.name === 'AbortError' ? 'Search stopped.' :
                    error instanceof TypeError ? 'Could not connect to Intelligence. Check your connection and retry.' : error.message;
                addText(article, 'p', message);
                article.append(button('Retry', () => {
                    if (pending) return;
                    input.value = question;
                    nextPage = page;
                    form.requestSubmit();
                }));
                if (followLatest) scrollConversation();
                else updateJump();
            }
        } finally {
            if (pending === controller) {
                pending = null;
                status.classList.remove('intel-busy');
                stop.hidden = true;
                input.focus({ preventScroll: true });
            }
        }
    });
})();
