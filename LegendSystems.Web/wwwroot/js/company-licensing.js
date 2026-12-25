(() => {
    'use strict';
    const statuses = ['Active', 'Expiring soon', 'Grace period', 'Expired', 'Suspended', 'Pending activation', 'Unlicensed'];
    const plans = ['Trial', 'Monthly', 'Quarterly', 'Half-yearly', 'Annual', 'Lifetime', 'Custom'];
    let preferredSearch = '';
    const node = (tag, text, className) => {
        const element = document.createElement(tag);
        if (text !== undefined) element.textContent = text;
        if (className) element.className = className;
        return element;
    };
    const button = (text, action) => {
        const element = node('button', text);
        element.type = 'button';
        element.addEventListener('click', action);
        return element;
    };
    const select = (values, current) => {
        const control = node('select');
        for (const item of values) {
            const option = node('option', item || 'All statuses');
            option.value = item;
            control.append(option);
        }
        if (current) control.value = current;
        return control;
    };
    const input = (type, value) => Object.assign(node('input'), { type, value: value ?? '' });
    const field = (parent, text, control) => {
        const label = node('label', text, 'licence-field');
        label.append(control);
        parent.append(label);
        return control;
    };
    const localDate = value => {
        if (!value) return '';
        const d = new Date(value);
        return new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
    };
    const date = value => value ? new Date(value).toLocaleString() : '—';
    const iso = control => control.value ? new Date(control.value).toISOString() : null;
    const money = value => Number(value).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

    function table(headers, rows) {
        const wrap = node('div', undefined, 'licence-table');
        const grid = node('table');
        const head = grid.createTHead().insertRow();
        for (const label of headers) head.append(node('th', label));
        const body = grid.createTBody();
        for (const cells of rows) {
            const row = body.insertRow();
            for (const cell of cells) {
                const target = row.insertCell();
                if (cell instanceof Node) target.append(cell);
                else target.textContent = String(cell ?? '—');
            }
        }
        if (!rows.length) {
            const empty = body.insertRow().insertCell();
            empty.colSpan = headers.length;
            empty.textContent = 'No records match.';
        }
        wrap.append(grid);
        return wrap;
    }

    function dialog(title) {
        const box = node('dialog', undefined, 'licence-detail erp-modal');
        const heading = node('h2', title);
        heading.id = 'licence-dialog-' + crypto.randomUUID();
        box.setAttribute('aria-labelledby', heading.id);
        box.append(heading);
        document.body.append(box);
        box.addEventListener('close', () => box.remove(), { once: true });
        box.showModal();
        return box;
    }

    function period(parent, renewal, current) {
        const plan = field(parent, 'Subscription type', select(plans, current?.subscriptionType || 'Trial'));
        const start = field(parent, renewal ? 'Start override for expired licences' : 'Start (browser local time)', input('datetime-local'));
        if (!renewal) start.value = localDate(new Date());
        const days = field(parent, 'Trial duration (days)', select(['7', '14', '30'], '14'));
        const end = field(parent, 'Custom expiry (browser local time)', input('datetime-local'));
        days.dataset.trialDuration = '';
        function sync() {
            days.parentElement.hidden = plan.value !== 'Trial';
            end.parentElement.hidden = plan.value !== 'Custom';
            end.required = plan.value === 'Custom';
        }
        plan.addEventListener('change', sync);
        sync();
        return () => ({ subscriptionType: plan.value, startsAt: iso(start), trialDays: Number(days.value), expiresAt: iso(end) });
    }

    async function render(results, request, notice) {
        const board = node('section', undefined, 'licence-board');
        const overview = node('div', undefined, 'licence-overview');
        const form = node('form', undefined, 'licence-filters');
        const search = field(form, 'Search', input('search', preferredSearch));
        preferredSearch = '';
        const status = field(form, 'Status', select(['', ...statuses]));
        const run = node('button', 'Filter');
        run.type = 'submit';
        form.append(run);
        const listing = node('div');
        board.append(overview, form, listing);
        results.replaceChildren(board);
        let page = 1;
        let generation = 0;
        form.addEventListener('submit', event => { event.preventDefault(); page = 1; void load(); });

        async function load() {
            const attempt = ++generation;
            try {
                const params = new URLSearchParams({ page: String(page) });
                if (search.value.trim()) params.set('search', search.value.trim());
                if (status.value) params.set('status', status.value);
                const data = await request('licences?' + params);
                if (!board.isConnected || attempt !== generation) return;
                const totals = [['Registered companies', data.totalCompanies], ...statuses.map(state => [state, data.counts[state] || 0])];
                overview.replaceChildren(...totals.map(([label, count]) => {
                    const card = node('div');
                    card.append(node('span', label), node('strong', String(count)));
                    return card;
                }));
                const rows = data.companies.map(company => {
                    const badge = node('span', company.status, 'licence-state');
                    badge.dataset.state = company.status;
                    return [company.company, company.reference, badge, date(company.expiresAt),
                    company.maxUsers == null ? company.activeUsers :
                        company.activeUsers + ' / ' + company.maxUsers + (company.activeUsers > company.maxUsers ? ' (over limit)' : ''),
                    button(company.reference ? 'Manage licence' : 'Register licence', () => void manage(company, data.modules))];
                });
                const previous = button('Previous', () => { page--; void load(); });
                const next = button('Next', () => { page++; void load(); });
                previous.disabled = page === 1;
                next.disabled = !data.hasMore;
                const controls = node('div', undefined, 'licence-actions');
                controls.append(previous, node('span', 'Page ' + page), next);
                listing.replaceChildren(table(['Company', 'Registration reference', 'Status', 'Expiry', 'Authorised users', 'Actions'], rows), controls);
            } catch (error) { if (board.isConnected && attempt === generation) notice(error.message, true); }
        }

        async function manage(company, availableModules, renewing = false) {
            const path = 'licences/' + company.id;
            let licence, stores;
            try { ({ licence, stores } = await request(path)); }
            catch (error) { notice(error.message, true); return; }
            if (!board.isConnected) return;
            const box = dialog(company.company + ' · ' + (renewing ? 'Renew subscription' : licence ? 'Manage licence' : 'Register licence'));
            const form = node('form');
            const fields = node('div', undefined, 'licence-fields');
            form.append(fields);
            box.append(form);
            const feedback = node('p', '', 'licence-dialog-status');
            feedback.setAttribute('role', 'status');
            if (licence) {
                box.insertBefore(node('p', 'Registration ' + licence.reference + ' · Expires ' + date(licence.expiresAt)), form);
                const storeStatus = stores == null ? 'Store count unavailable' : 'Stores: ' + stores + ' / ' + licence.maxStores +
                    (stores > licence.maxStores ? ' (over the licensed limit)' : '');
                box.insertBefore(node('p', storeStatus), form);
            }
            const readPeriod = renewing || !licence ? period(fields, renewing, licence) : null;
            let read;
            let endpoint;
            if (renewing) {
                const payment = node('fieldset');
                payment.append(node('legend', 'Manual payment (optional)'));
                const grid = node('div', undefined, 'licence-fields');
                const amount = field(grid, 'Amount', input('number')); amount.min = '.01'; amount.step = '.01';
                const currency = field(grid, 'Currency code', input('text')); currency.maxLength = 3;
                const paid = field(grid, 'Payment date', input('datetime-local', localDate(new Date())));
                const method = field(grid, 'Payment method', input('text')); method.maxLength = 60;
                const reference = field(grid, 'Payment reference', input('text')); reference.maxLength = 120;
                payment.append(grid);
                form.append(payment);
                let pricing, reprice;
                if (licence.package) {
                    try { pricing = (await request('subscription-packages')).packages.find(item => item.id === licence.package.id)?.settings; }
                    catch (error) { box.close(); notice(error.message, true); return; }
                    if (!box.open) return;
                    if (pricing) reprice = field(form, 'Use current package prices for the renewed agreement (' +
                        pricing.currency + ' ' + money(pricing.monthly) + ' monthly / ' + money(pricing.annual) + ' annual)', input('checkbox'));
                }
                const operationId = crypto.randomUUID();
                endpoint = '/renew';
                read = () => ({
                    ...readPeriod(), revision: licence.revision, operationId,
                    packagePricingRevision: reprice?.checked ? pricing.revision : null,
                    payment: amount.value ? {
                        amount: Number(amount.value), currency: currency.value.trim().toUpperCase(),
                        paidAt: iso(paid), method: method.value, reference: reference.value
                    } : null
                });
            } else {
                let packages;
                try { ({ packages } = await request('subscription-packages')); }
                catch (error) { box.close(); notice(error.message, true); return; }
                if (!box.open) return;
                const choices = node('select');
                choices.append(Object.assign(node('option', licence && !licence.package ? 'Existing allocations' : 'Select a package'), { value: '' }));
                for (const packageItem of packages.filter(item => item.settings.active || item.id === licence?.package?.id))
                    choices.append(Object.assign(node('option', packageItem.settings.name), { value: String(packageItem.id) }));
                choices.value = String(licence?.package?.id ?? '');
                choices.required = !licence;
                field(fields, 'Subscription package', choices);
                const summary = node('p', '', 'licence-package-preview');
                form.append(summary);
                const selected = () => packages.find(item => String(item.id) === choices.value);
                const preview = () => {
                    const settings = selected()?.settings;
                    if (!settings) {
                        summary.textContent = licence ? 'Current modules: ' + licence.modules.join(', ') : 'Choose an active package.';
                        return;
                    }
                    const additions = settings.modules.filter(module => !licence?.modules.includes(module));
                    const removals = (licence?.modules ?? []).filter(module => !settings.modules.includes(module));
                    const changes = licence && selected().id !== licence.package?.id;
                    summary.textContent = [
                        'Modules: ' + (settings.modules.join(', ') || 'None'),
                        'Monthly ' + settings.currency + ' ' + money(settings.monthly) + ' · Annual ' + settings.currency + ' ' + money(settings.annual),
                        'Users ' + (changes ? licence.maxUsers + ' → ' : '') + settings.maxUsers +
                        ' · Stores ' + (changes ? licence.maxStores + ' → ' : '') + settings.maxStores,
                        settings.trialDays + ' day default trial · ' + settings.graceDays + ' day grace period',
                        changes ? 'Effective when saved. Added: ' + (additions.join(', ') || 'None') + ' · Removed: ' + (removals.join(', ') || 'None') : '',
                        changes && licence.package ? 'Current agreement: ' + licence.package.currency + ' ' + money(licence.package.monthly) +
                            ' monthly / ' + money(licence.package.annual) + ' annual' : '',
                        changes && (stores > settings.maxStores || company.activeUsers > settings.maxUsers)
                            ? 'Current usage exceeds the new limits. Existing users and stores will be retained.' : ''
                    ].filter(Boolean).join('\n');
                    const trial = fields.querySelector('[data-trial-duration]');
                    if (trial) trial.value = String(settings.trialDays);
                };
                choices.addEventListener('change', preview);
                preview();
                const notes = node('textarea'); notes.maxLength = 2000; notes.value = licence?.notes ?? '';
                field(form, 'Administrative notes', notes);
                endpoint = '/settings';
                read = () => ({
                    ...(readPeriod?.() ?? { subscriptionType: licence.subscriptionType }),
                    revision: licence?.revision ?? 0, notes: notes.value, packageId: selected()?.id ?? null,
                    packageRevision: selected()?.settings.revision ?? null
                });
            }

            const controls = node('div', undefined, 'licence-actions');
            const save = node('button', renewing ? 'Renew subscription' : 'Save licence', 'admin-primary');
            save.type = 'submit';
            controls.append(save, button('Close', () => box.close()));
            if (licence && !renewing) {
                if (licence.expiresAt) controls.append(button('Renew…', () => { box.close(); void manage(company, availableModules, true); }));
                controls.append(button(licence.suspended ? 'Reactivate…' : 'Suspend…', async event => {
                    if (!confirm(licence.suspended ? 'Reactivate this licence?' : 'Suspend company access?')) return;
                    const button = event.currentTarget;
                    button.disabled = true;
                    try {
                        await request(path + '/status', { revision: licence.revision, suspended: !licence.suspended });
                        box.close(); await load();
                    } catch (error) { feedback.textContent = error.message; button.disabled = false; }
                }));
                controls.append(button('Payment and audit history', () => { box.close(); void history(path, company.company); }));
            }
            form.append(controls, feedback);
            form.addEventListener('submit', async event => {
                event.preventDefault();
                if (!renewing && licence && read().packageId && read().packageId !== licence.package?.id &&
                    !confirm('Apply the reviewed package change and limits now?')) return;
                if (renewing && !confirm('Record this subscription renewal and its payment details?')) return;
                save.disabled = true;
                try { const result = await request(path + endpoint, read()); box.close(); await load(); notice(result.message); }
                catch (error) { feedback.textContent = error.message; }
                finally { save.disabled = false; }
            });
        }

        async function history(path, name) {
            const box = dialog(name + ' · Licence history');
            const body = node('div');
            box.append(body, button('Close', () => box.close()));
            let historyPage = 1;
            async function loadHistory() {
                try {
                    const data = await request(path + '/history?page=' + historyPage);
                    if (!box.isConnected) return;
                    const previous = button('Previous', () => { historyPage--; void loadHistory(); });
                    const next = button('Next', () => { historyPage++; void loadHistory(); });
                    previous.disabled = historyPage === 1; next.disabled = !data.hasMore;
                    body.replaceChildren(node('h3', 'Renewals and payments'),
                        table(['Period', 'Previous expiry', 'New expiry', 'Payment', 'Paid on', 'Method', 'Reference', 'Administrator'],
                            data.renewals.map(row => [row.subscriptionType, date(row.previousExpiry), date(row.expiresAt),
                            row.payment ? row.payment.currency + ' ' + money(row.payment.amount) : '—', date(row.payment?.paidAt),
                            row.payment?.method, row.payment?.reference, row.actorId])),
                        node('h3', 'Audit history'),
                        table(['Date', 'Action', 'Administrator', 'Revision'],
                            data.audit.map(row => [date(row.createdAt), row.action, row.actorId, row.snapshot.Revision])),
                        previous, next);
                } catch (error) { body.textContent = error.message; }
            }
            await loadHistory();
        }

        await load();
    }

    async function renderPackages(results, request, notice) {
        const endpoint = 'subscription-packages';
        const data = await request(endpoint);
        const panel = node('div', undefined, 'licence-board');
        if (!results.isConnected) return;
        results.replaceChildren(panel);
        const controls = node('div', undefined, 'licence-actions');
        const create = button('Create package', () => void edit());
        create.classList.add('admin-primary');
        controls.append(create, button('Renewal settings', () => settings()));
        panel.append(controls);
        const cards = node('div', undefined, 'licence-package-grid');
        panel.append(cards);
        if (!data.packages.length) cards.append(node('p', 'No subscription packages have been created.'));
        for (const item of data.packages) {
            const settings = item.settings;
            const card = node('article', undefined, 'licence-package-card');
            const modules = node('ul');
            for (const module of settings.modules) { const entry = data.catalogue.find(m => m.code === module); modules.append(node('li', entry ? entry.name + (entry.active ? '' : ' (inactive)') : module)); }
            card.append(node('h3', settings.name), node('strong', settings.currency + ' ' + money(settings.monthly) + ' / month'),
                node('p', settings.description || (settings.active ? 'Active' : 'Inactive')), modules,
                node('p', item.assigned + ' assigned · ' + (settings.active ? 'Active' : 'Inactive')),
                button('Manage package', () => void edit(item)), button('Duplicate', () => void edit(item, true)));
            cards.append(card);
        }

        function settings() {
            const box = dialog('Renewal settings');
            const form = node('form');
            const days = field(form, 'Warning threshold (days)', input('number', data.preferences.warningDays));
            days.min = 1; days.max = 365; days.required = true;
            const contact = field(form, 'Renewal contact', input('text', data.preferences.renewalContact)); contact.maxLength = 200;
            const instructions = field(form, 'Payment instructions for company administrators', node('textarea'));
            instructions.value = data.preferences.paymentInstructions; instructions.maxLength = 1000;
            const email = node('fieldset');
            email.append(node('legend', 'Email reminder dates (UTC)'));
            const intervals = [14, 7, 3, 1, 0].map(day => {
                const check = input('checkbox', day);
                check.checked = (data.preferences.emailDays ?? [14, 7, 3, 1, 0]).includes(day);
                field(email, day ? day + ' days before expiry' : 'Expiry date', check);
                return check;
            });
            form.append(email);
            bind(form, box, async () => request(endpoint + '/preferences', {
                warningDays: Number(days.value), renewalContact: contact.value, paymentInstructions: instructions.value,
                emailDays: intervals.filter(interval => interval.checked).map(interval => Number(interval.value))
            }));
        }

        async function edit(item, duplicate = false) {
            try {
                const detail = item && !duplicate ? await request(endpoint + '/' + item.id) : null;
                if (!panel.isConnected) return;
                const current = item?.settings;
                const box = dialog(duplicate ? 'Duplicate package' : item ? 'Manage package' : 'Create package');
                box.classList.add('module-package-dialog');
                const form = node('form');
                const grid = node('div', undefined, 'licence-fields');
                form.append(grid);
                const name = field(grid, 'Package name', input('text', duplicate ? current.name + ' copy' : current?.name));
                name.maxLength = 100; name.required = true;
                const description = field(grid, 'Description', node('textarea')); description.maxLength = 500;
                description.value = current?.description || '';
                const monthly = field(grid, 'Monthly price', input('number', current?.monthly ?? 0));
                const annual = field(grid, 'Annual price', input('number', current?.annual ?? 0));
                for (const control of [monthly, annual]) { control.min = 0; control.step = '.01'; control.required = true; }
                const currency = field(grid, 'Currency code', input('text', current?.currency));
                currency.maxLength = 3; currency.minLength = 3; currency.required = true;
                const users = field(grid, 'Maximum users', input('number', current?.maxUsers ?? 1));
                const stores = field(grid, 'Maximum stores', input('number', current?.maxStores ?? 1));
                for (const control of [users, stores]) { control.min = 1; control.max = 100000; control.required = true; }
                const trial = field(grid, 'Default trial days', select(['7', '14', '30'], String(current?.trialDays ?? 14)));
                const grace = field(grid, 'Default grace days', input('number', current?.graceDays ?? 0));
                grace.min = 0; grace.max = 365; grace.required = true;
                const active = field(grid, 'Available for new licences', input('checkbox')); active.checked = current?.active ?? true;
                const group = node('fieldset'); group.append(node('legend', 'Included modules'));
                const modules = node('div', undefined, 'licence-modules');
                const toggles = [];
                const categories = new Map();
                for (const module of data.catalogue) {
                    if (!module.active && !current?.modules.includes(module.code)) continue;
                    if (!categories.has(module.category)) {
                        const section = node('section', undefined, 'module-category');
                        section.append(node('h3', module.category)); modules.append(section); categories.set(module.category, section);
                    }
                    const checkbox = input('checkbox', module.code);
                    checkbox.checked = current?.modules.includes(module.code) ?? false;
                    const label = node('label', undefined, 'module-check');
                    label.append(checkbox, node('span', module.name + (module.active ? '' : ' (inactive)')));
                    categories.get(module.category).append(label); toggles.push(checkbox);
                }
                group.append(modules); form.append(group);
                const allocated = () => toggles.filter(toggle => toggle.checked).map(toggle => toggle.value);
                if (detail) {
                    const list = node('details');
                    list.append(node('summary', 'Assigned companies (' + detail.companies.length + ')'),
                        node('p', detail.companies.map(company => company.company).join(', ') || 'None'));
                    const history = node('details');
                    history.append(node('summary', 'Change history'), table(['Date', 'Administrator', 'Change'], detail.history.map(row => [
                        date(row.createdAt), String(row.actorId), (row.snapshot.next?.Modules || []).join(', ')
                    ])));
                    form.append(list, history);
                }
                bind(form, box, async () => {
                    const modules = allocated();
                    if (detail) {
                        const added = modules.filter(module => !current.modules.includes(module));
                        const removed = current.modules.filter(module => !modules.includes(module));
                        if (!confirm(detail.companies.length + ' assigned companies. Add: ' + (added.join(', ') || 'None') +
                            '. Remove: ' + (removed.join(', ') || 'None') + '. Save these changes?')) return false;
                    }
                    return request(endpoint + '/' + (detail ? item.id : 0), {
                        name: name.value, description: description.value, monthly: Number(monthly.value), annual: Number(annual.value),
                        currency: currency.value.toUpperCase(), maxUsers: Number(users.value), maxStores: Number(stores.value),
                        trialDays: Number(trial.value), graceDays: Number(grace.value), active: active.checked, modules,
                        revision: detail ? current.revision : 0
                    });
                });
            } catch (error) { notice(error.message, true); }
        }

        function bind(form, box, savePackage) {
            const save = node('button', 'Save', 'admin-primary'); save.type = 'submit';
            const controls = node('div', undefined, 'licence-actions');
            const feedback = node('p'); feedback.setAttribute('role', 'status');
            controls.append(save, button('Cancel', () => box.close()));
            form.append(controls, feedback); box.append(form);
            form.addEventListener('submit', async event => {
                event.preventDefault();
                save.disabled = true;
                try {
                    if (await savePackage() === false) return;
                    box.close();
                    await renderPackages(results, request, notice);
                    notice('Saved.');
                } catch (error) { feedback.textContent = error.message; }
                finally { save.disabled = false; }
            });
        }
    }

    async function renderModules(results, request, notice) {
        const endpoint = 'module-registry';
        const data = await request(endpoint);
        const panel = node('div', undefined, 'licence-board'); results.replaceChildren(panel);
        const actions = node('div', undefined, 'licence-actions');
        const create = button('Create module', () => editModule()); create.classList.add('admin-primary');
        actions.append(create, button('Create category', () => editCategory())); panel.append(actions);
        const search = input('search'); search.placeholder = 'Search modules'; search.setAttribute('aria-label', 'Search modules'); panel.append(search);
        const listing = node('div'); panel.append(listing);
        function draw() {
            const term = search.value.toLowerCase();
            listing.replaceChildren(table(['Module', 'Code', 'Category', 'Order', 'Status', 'Actions'], data.modules.filter(m => (m.name + ' ' + m.code + ' ' + m.category).toLowerCase().includes(term)).map(m => [m.name, m.code, m.category, m.order, m.active ? 'Active' : 'Inactive', button('Manage', () => editModule(m))])));
        }
        search.addEventListener('input', draw); draw();
        panel.append(node('h3', 'Module categories'), table(['Category', 'Order', 'Actions'], data.categories.map(c => [c.name, c.order, button('Manage', () => editCategory(c))])));
        function finish(box, form, saveAction) {
            const controls = node('div', undefined, 'licence-actions'); const save = node('button', 'Save', 'admin-primary'); save.type = 'submit';
            const feedback = node('p'); feedback.setAttribute('role', 'status'); controls.append(save, button('Cancel', () => box.close())); form.append(controls, feedback); box.append(form);
            form.addEventListener('submit', async e => { e.preventDefault(); save.disabled = true; try { await saveAction(); box.close(); await renderModules(results, request, notice); notice('Saved.'); } catch (error) { feedback.textContent = error.message; } finally { save.disabled = false; } });
        }
        function editModule(m) {
            const box = dialog(m ? 'Manage module' : 'Create module'); const form = node('form'); const grid = node('div', undefined, 'licence-fields'); form.append(grid);
            const code = field(grid, 'Module code', input('text', m?.code)); code.required = true; code.maxLength = 32; code.pattern = '[a-z][a-z0-9_-]{0,31}'; code.readOnly = !!m;
            const name = field(grid, 'Module name', input('text', m?.name)); name.required = true; name.maxLength = 150;
            const description = field(grid, 'Description', node('textarea')); description.value = m?.description ?? ''; description.maxLength = 500;
            const category = node('select'); category.append(Object.assign(node('option', 'Other'), { value: '' })); for (const c of data.categories) category.append(Object.assign(node('option', c.name), { value: String(c.id) })); category.value = String(m?.categoryId ?? ''); field(grid, 'Category', category);
            const order = field(grid, 'Display order', input('number', m?.order ?? 0)); order.min = 0; order.required = true;
            const active = input('checkbox'); active.checked = m?.active ?? true; const label = node('label', undefined, 'module-check'); label.append(active, node('span', 'Active')); form.append(label);
            form.append(node('p', 'Inactive modules lose effective access. Existing package allocations are retained. New module codes require implemented ERP routes and menu mappings.'));
            finish(box, form, () => request(endpoint + '/' + (m?.id ?? 0), { code: code.value, name: name.value, description: description.value, categoryId: category.value ? Number(category.value) : null, order: Number(order.value), active: active.checked }));
        }
        function editCategory(c) {
            const box = dialog(c ? 'Manage category' : 'Create category'); const form = node('form'); const name = field(form, 'Category name', input('text', c?.name)); name.required = true; name.maxLength = 100;
            const order = field(form, 'Display order', input('number', c?.order ?? 0)); order.min = 0; order.required = true;
            finish(box, form, () => request(endpoint + '/categories/' + (c?.id ?? 0), { name: name.value, order: Number(order.value) }));
        }
    }
    window.BackOfficeLicensing = Object.freeze({ render, renderPackages, renderModules, search: value => { preferredSearch = value; } });
})();
