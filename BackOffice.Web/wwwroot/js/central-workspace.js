(function () {
    'use strict';
    const storageKey = 'legend_systems_central_workspace';
    const feedback = () => document.getElementById('workspace-status');
    const el = (name, value) => {
        const node = document.createElement(name);
        if (value !== undefined) node.textContent = value;
        return node;
    };
    let active;
    let currentRequests = new AbortController();
    let busy = false;
    let refresh;
    let renewal;
    let renewalRequest;
    const saved = () => {
        try { return JSON.parse(sessionStorage.getItem(storageKey)) || {}; }
        catch { return {}; }
    };
    const save = value => sessionStorage.setItem(storageKey, JSON.stringify(value));
    const clear = () => sessionStorage.removeItem(storageKey);
    function message(text) {
        if (feedback()) feedback().textContent = text;
    }
    async function central(path, body, retry = true) {
        const headers = { Accept: 'application/json', 'X-BackOffice-Central': '1' };
        if (body !== undefined) headers['Content-Type'] = 'application/json';
        const response = await fetch(window.apiUrl('api/central-auth/' + path), {
            method: body === undefined ? 'GET' : 'POST', credentials: 'include', headers,
            cache: 'no-store', redirect: 'error', signal: AbortSignal.timeout(15000),
            body: body === undefined ? undefined : JSON.stringify(body)
        });
        if (response.status === 401 && retry && path !== 'logout') {
            const rotate = async () => {
                try { await central('me', undefined, false); }
                catch (error) {
                    if (error.status !== 401) throw error;
                    await central('refresh', {}, false);
                }
            };
            refresh ??= (navigator.locks ? navigator.locks.request('backoffice-central-refresh', rotate) : rotate())
                .finally(() => { refresh = null; });
            await refresh;
            return central(path, body, false);
        }
        const result = response.status === 204 ? {} : await response.json().catch(() => ({}));
        if (!response.ok) {
            const error = new Error(result.message || 'Could not verify company access. Try again.');
            error.status = response.status;
            throw error;
        }
        return result;
    }
    async function operational(scope, path, signal) {
        const response = await fetch(window.apiUrl(path), {
            method: 'GET', headers: { Authorization: 'Bearer ' + scope.token, 'X-Company': scope.company },
            cache: 'no-store', redirect: 'error', signal
        });
        if (!response.ok) {
            const result = await response.json().catch(() => null);
            let text = 'The company session is unavailable. Reopen the company to continue.';
            if (response.status === 503 && typeof result?.message === 'string') {
                text = result.message;
            } else if (response.status === 503) {
                text = 'The company database or workspace settings are temporarily unavailable.';
            } else if (response.status >= 500) {
                text = 'The API could not initialize the workspace. Check the API log before retrying.';
            }
            const error = new Error(text);
            error.status = response.status;
            throw error;
        }
        return response.json();
    }
    async function signOut() {
        try { await central('logout', {}, false); }
        catch (error) { if (error.status !== 401) { message(error.message); return false; } }
        currentRequests.abort();
        clearTimeout(renewal);
        active = null;
        clear();
        location.replace('central-login.html');
        return true;
    }

    // A browser preference only; company access is still validated by the API.
    async function preferenceKey() {
        try {
            const profile = await central('me');
            const id = profile.id ?? profile.Id;
            return id == null ? null : 'legend_systems_last_company:' + String(id);
        } catch { return null; }
    }
    function readLastCompany(key) {
        try { return key ? localStorage.getItem(key) : null; }
        catch { return null; }
    }
    async function rememberCompany(companyId) {
        const key = await preferenceKey();
        try { if (key) localStorage.setItem(key, String(companyId)); }
        catch { /* Storage may be disabled. */ }
    }

    function licenceLabel(licence) {
        if (!licence) return '';
        return licence.state + (licence.expiry ? ' · ' + new Date(licence.expiry).toLocaleDateString() : '');
    }

    function enter(companyId) {
        save({ companyId });
        location.replace('index.html?central=1');
    }

    async function choose() {
        const wrapper = document.getElementById('central-companies');
        if (!wrapper) return;
        const list = document.getElementById('company-options');
        const search = document.getElementById('company-search');
        const form = document.getElementById('company-picker');
        const submit = form.querySelector('button[type=submit]');
        try {
            const result = await central('companies');
            const companies = result.companies || [];
            if (companies.length === 1 && companies[0].licence?.selectable !== false && !result.unavailable && !new URLSearchParams(location.search).has('choose')) {
                enter(companies[0].id);
                return;
            }
            if (!companies.length) {
                message(result.unavailable ? 'Your assigned company is temporarily unavailable. Refresh to retry.' :
                    'Your account is awaiting a company assignment.');
                return;
            }
            wrapper.hidden = false;
            message(result.unavailable ? 'Some assigned companies are unavailable.' : 'Select your company to continue.');
            const lastCompany = readLastCompany(await preferenceKey());
            let selected = companies.find(company => String(company.id) === lastCompany && company.licence?.selectable !== false)?.id;
            function updateSubmit() {
                const checked = list.querySelector('input:checked');
                submit.disabled = !checked;
                const company = companies.find(item => item.id === selected);
                submit.textContent = checked && company ? `Continue to ${company.name}` : 'Select a company to continue';
            }
            function render() {
                const term = search.value.trim().toLowerCase();
                list.replaceChildren();
                let visible = 0;
                for (const company of companies) {
                    if (![company.code, company.name, company.tradingName, company.permissionGroup].join(' ').toLowerCase().includes(term)) continue;
                    visible++;
                    const label = el('label');
                    label.className = 'company-option';
                    const radio = el('input');
                    radio.type = 'radio';
                    radio.name = 'company';
                    radio.value = company.id;
                    radio.disabled = company.licence?.selectable === false;
                    radio.checked = !radio.disabled && selected === company.id;
                    radio.addEventListener('change', () => { selected = company.id; updateSubmit(); });
                    const details = el('span');
                    details.append(el('strong', company.name), el('small',
                        [company.code, company.tradingName, company.permissionGroup, licenceLabel(company.licence)].filter(Boolean).join(' · ')));
                    if (company.logo) {
                        const image = el('img');
                        image.src = company.logo;
                        image.alt = '';
                        details.prepend(image);
                    }
                    label.append(radio, details);
                    label.addEventListener('dblclick', () => {
                        if (radio.disabled) return;
                        selected = company.id;
                        radio.checked = true;
                        updateSubmit();
                        form.requestSubmit();
                    });
                    list.append(label);
                }
                if (!visible) list.append(el('p', 'No companies match your search.'));
                updateSubmit();
            }
            search.addEventListener('input', render);
            render();
            // Reveal the remembered company without scrolling the whole page.
            const selectedRow = list.querySelector('input:checked')?.closest('.company-option');
            if (selectedRow) list.scrollTop = selectedRow.offsetTop;
            form.addEventListener('submit', event => {
                event.preventDefault();
                if (selected && !submit.disabled) {
                    submit.disabled = true;
                    submit.textContent = 'Opening company…';
                    enter(selected);
                }
            });
        } catch (error) {
            message(error.message);
        }
    }

    function headers(extra = {}) {
        if (!active) throw new Error('The company session is unavailable.');
        const result = new Headers(extra);
        if (!result.has('Accept')) result.set('Accept', 'application/json');
        result.delete('Authorization');
        result.delete('X-Company');
        return { ...Object.fromEntries(result), Authorization: 'Bearer ' + active.token, 'X-Company': active.company };
    }

    async function request(url, options = {}) {
        const target = new URL(url, location.href);
        if (target.origin !== new URL(window.apiUrl('api/')).origin || !target.pathname.startsWith('/api/'))
            throw new Error('The request is outside the configured API.');
        const signals = [currentRequests.signal];
        if (options.signal) signals.push(options.signal);
        const signal = AbortSignal.any(signals);
        const companyId = active?.companyId;
        const method = (options.method || 'GET').toUpperCase();
        const send = () => {
            if (!active || active.companyId !== companyId || signal.aborted)
                throw new Error('The company session changed.');
            return fetch(target, {
                ...options, headers: headers(options.headers), credentials: 'omit',
                cache: 'no-store', redirect: 'error', signal
            });
        };

        if (renewalRequest) await renewalRequest;
        else if (active && Date.parse(active.expiresAt) <= Date.now() + 1000 && !busy)
            await renewCompany();
        const sentWith = active;
        const response = await send();
        if (response.ok && method === 'POST' && /^\/api\/usergroups\/(create|update|delete)\/?$/i.test(target.pathname)) {
            try { await refreshPermissions(); } catch (error) { console.error('Permission refresh failed:', error); }
        }

        // Rotation may revoke the old token while a read is in flight.
        // Mutation requests are never replayed.
        if (method !== 'GET' || ![401, 403].includes(response.status) || signal.aborted) return response;
        if (renewalRequest) await renewalRequest;
        return active && active !== sentWith && active.companyId === companyId ? send() : response;
    }

    async function refreshPermissions() {
        const response = await request(window.apiUrl('api/company-session/context'));
        if (!response.ok) throw new Error('Unable to verify current permissions.');
        const context = await response.json();
        if (!context.permissions || typeof context.permissions !== 'object' || Array.isArray(context.permissions))
            throw new Error('Invalid permission context.');
        window.dispatchEvent(new CustomEvent('backoffice-licence-changed', { detail: context.licence }));
        window.dispatchEvent(new CustomEvent('backoffice-permissions-changed', { detail: context.permissions }));
    }

    function renewCompany() {
        if (renewalRequest) return renewalRequest;
        if (!active || busy) return Promise.resolve();
        const { companyId, sessionId } = active;
        busy = true;
        renewalRequest = (async () => {
            try {
                const issued = await central('company-access', { companyId, previousSessionId: sessionId });
                if (active?.sessionId !== sessionId) return;
                active = { ...issued, companyId };
                save({ companyId, sessionId: issued.sessionId });
                scheduleRenewal();
                try {
                    const context = await operational(active, 'api/company-session/context', currentRequests.signal);
                    window.dispatchEvent(new CustomEvent('backoffice-licence-changed', { detail: context.licence }));
                    if (context.permissions && typeof context.permissions === 'object')
                        window.dispatchEvent(new CustomEvent('backoffice-permissions-changed', { detail: context.permissions }));
                } catch (error) { console.error('Permission refresh failed:', error); }
            } catch (error) {
                if (active?.sessionId !== sessionId) return;
                if (error.status === 401 || error.status === 403) {
                    currentRequests.abort();
                    active = null;
                    clear();
                    location.replace(error.status === 401 ? 'central-login.html' : 'central-account.html?choose=1');
                } else {
                    clearTimeout(renewal);
                    renewal = setTimeout(() => { if (active) void renewCompany(); }, 10000);
                }
            } finally {
                busy = false;
                renewalRequest = null;
            }
        })();
        return renewalRequest;
    }

    function scheduleRenewal() {
        clearTimeout(renewal);
        const delay = Math.max(1000, Date.parse(active.expiresAt) - Date.now() - 10000);
        renewal = setTimeout(() => {
            if (!active) return;
            if (busy) { scheduleRenewal(); return; }
            void renewCompany();
        }, delay);
    }

    function confirmCompanySwitch(from, to) {
        return new Promise(resolve => {
            const dialog = el('dialog');
            dialog.className = 'company-switch-dialog erp-modal erp-modal--compact';
            dialog.setAttribute('aria-labelledby', 'company-switch-title');
            dialog.innerHTML = `<div class="cs-head"><span class="cs-icon" aria-hidden="true"><svg viewBox="0 0 24 24" width="24" height="24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M3 21h18M5 21V5l8-2v18M13 9l6 2v10M8 8v2m0 3v2m0 3v3m8-8v2m0 3v3"/></svg></span><div><h2 id="company-switch-title">Switch Company</h2><p>Legend Systems ERP · Company Workspace</p></div></div>
                <div class="cs-companies"><div><small>Current company</small><strong data-from></strong></div><span aria-hidden="true">→</span><div><small>Switch to</small><strong data-to></strong></div></div>
                <div class="cs-warning"><span aria-hidden="true"><svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M10.3 4.5 2.5 18a2 2 0 0 0 1.7 3h15.6a2 2 0 0 0 1.7-3L13.7 4.5a2 2 0 0 0-3.4 0Z"/><path d="M12 9v4m0 4h.01"/></svg></span><div>Any unsaved changes in the current company will be lost. Your workspace will reload using the selected company's data and permissions.</div></div>
                <div class="cs-actions"><button type="button" data-cancel>Cancel</button><button type="button" data-confirm>Switch Company</button></div>`;
            dialog.querySelector('[data-from]').textContent = from;
            dialog.querySelector('[data-to]').textContent = to;
            dialog.querySelector('[data-cancel]').onclick = () => dialog.close('cancel');
            dialog.querySelector('[data-confirm]').onclick = () => dialog.close('confirm');
            dialog.addEventListener('close', () => {
                const confirmed = dialog.returnValue === 'confirm';
                dialog.remove();
                resolve(confirmed);
            }, { once: true });
            document.body.append(dialog);
            dialog.showModal();
            dialog.querySelector('[data-cancel]').focus();
        });
    }

    async function mount() {
        // Older module scripts may still read legacy storage directly.
        sessionStorage.removeItem('legend_systems_token');
        localStorage.removeItem('legend_systems_token');
        const picker = document.getElementById('workspace-company');
        const status = document.getElementById('workspace-status');
        const selection = saved();
        if (!selection.companyId) { location.replace('central-account.html'); return null; }
        message('Checking company access…');
        try {
            const { companies } = await central('companies');
            if (!companies.some(company => company.id === selection.companyId)) {
                clear();
                location.replace('central-account.html?choose=1');
                return null;
            }
            const issued = await central('company-access', {
                companyId: selection.companyId, previousSessionId: selection.sessionId
            });
            active = { ...issued, companyId: selection.companyId };
            save({ companyId: selection.companyId, sessionId: issued.sessionId });
            const context = await operational(active, 'api/company-session/context', currentRequests.signal);
            await rememberCompany(selection.companyId);
            for (const company of companies) {
                const option = el('option', company.name);
                option.title = licenceLabel(company.licence);
                option.disabled = company.licence?.selectable === false;
                option.value = company.id;
                picker.append(option);
            }
            picker.value = String(selection.companyId);
            picker.hidden = companies.length < 2;
            picker.addEventListener('change', async () => {
                const companyId = Number(picker.value);
                const old = active;
                if (!old || busy || companyId === old.companyId) {
                    if (old) picker.value = String(old.companyId);
                    return;
                }
                picker.value = String(old.companyId);
                picker.disabled = true;
                let switching = false;
                try {
                    const from = companies.find(c => c.id === old.companyId);
                    const to = companies.find(c => c.id === companyId);
                    if (!to || !await confirmCompanySwitch(from?.name || 'Current company', to.name)) return;
                    if (renewalRequest) await renewalRequest;
                    if (!active || active.companyId !== old.companyId) return;
                    busy = true;
                    switching = true;
                    message('Switching to ' + to.name + '…');
                    const issued = await central('company-access', { companyId, previousSessionId: active.sessionId });
                    save({ companyId, sessionId: issued.sessionId });
                    currentRequests.abort();
                    clearTimeout(renewal);
                    active = null;
                    location.replace('index.html?central=1');
                } catch (error) {
                    picker.value = String(old.companyId);
                    message(error.message);
                } finally {
                    if (switching) busy = false;
                    picker.disabled = false;
                }
            });
            scheduleRenewal();
            status.textContent = ''; // Licence status is displayed in the header, not the dashboard.
            return { ...context, database: active.company };
        } catch (error) {
            active = null;
            if (error.status === 401) { clear(); location.replace('central-login.html'); return null; }
            message(error.message);
            const link = el('a', 'Return to company selection');
            link.href = 'central-account.html?choose=1';
            status.after(link);
            return null;
        }
    }
    window.BackOfficeWorkspace = {
        mount, choose, clear, signOut, headers, request, refreshPermissions,
        enabled: new URLSearchParams(location.search).get('central') === '1'
    };
})();
