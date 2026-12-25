(function () {
    'use strict';
    const byId = id => document.getElementById(id);
    const element = (tag, value) => {
        const node = document.createElement(tag);
        if (value !== undefined) node.textContent = String(value);
        return node;
    };
    function notice(message, failed = false) {
        const box = byId('admin-feedback');
        box.textContent = message;
        box.dataset.error = String(failed);
        box.hidden = false;
    }
    async function request(path, payload) {
        const url = new URL(window.apiUrl('api/central-admin/' + path));
        if (url.protocol !== 'https:') throw new Error('Platform administration requires an HTTPS API.');
        const options = {
            credentials: 'include', redirect: 'error', cache: 'no-store',
            headers: { 'X-BackOffice-Central': '1', Accept: 'application/json' }
        };
        if (payload !== undefined) {
            options.method = 'POST';
            options.headers['Content-Type'] = 'application/json';
            options.body = JSON.stringify(payload);
        }
        options.signal = AbortSignal.timeout(path.startsWith('email-settings/') || ['login', 'resend-code'].includes(path) ? 65000 : 15000);
        const response = await fetch(url, options);
        const body = response.status === 204 ? {} : await response.json().catch(() => ({}));
        if (!response.ok) {
            const error = new Error(body.message || (response.status === 429
                ? 'Too many requests. Please wait and try again.' : 'The request was not accepted.'));
            error.status = response.status;
            error.code = body.status;
            error.retryAfter = body.retryAfter;
            throw error;
        }
        return body;
    }

    const login = byId('platform-login');
    if (login) {
        let step = 'login';
        const loginButton = login.querySelector('button[type=submit]');
        let loginRetryAt = 0, loginRetryTimer, loginBusy = false;
        function updateLoginRetry() {
            const seconds = Math.max(0, Math.ceil((loginRetryAt - Date.now()) / 1000));
            loginButton.disabled = loginBusy || seconds > 0;
            loginButton.textContent = seconds > 0 ? `Continue (${seconds}s)` : 'Continue';
            if (seconds > 0) {
                notice(`You can request another code in ${seconds} second${seconds === 1 ? '' : 's'}.`);
            } else {
                clearInterval(loginRetryTimer);
                loginRetryAt = 0;
                notice('You can now request another verification code.');
            }
        }
        function startLoginRetry(seconds) {
            clearInterval(loginRetryTimer);
            loginRetryAt = Date.now() + seconds * 1000;
            updateLoginRetry();
            loginRetryTimer = setInterval(updateLoginRetry, 250);
        }
        const emailForm = byId('platform-email');
        const resend = byId('email-resend');
        const verify = emailForm.querySelector('button[type=submit]');
        const codeInput = emailForm.elements.code;
        const cells = [...emailForm.querySelectorAll('.otp-cells span')];
        function paintCode() {
            cells.forEach((cell, i) => {
                cell.textContent = codeInput.value[i] || '';
                cell.classList.toggle('current', i === Math.min(codeInput.value.length, 5));
            });
        }
        let attempt, expires, resendAt, timer;
        let busy = false;
        function countdown() {
            const remaining = Math.max(0, Math.ceil((expires - Date.now()) / 1000));
            const wait = Math.max(0, Math.ceil((resendAt - Date.now()) / 1000));
            const minutes = Math.floor(remaining / 60);
            const seconds = String(remaining % 60).padStart(2, '0');
            byId('email-expiry').textContent = remaining ? `Code expires in ${minutes}:${seconds}.` : 'This code has expired.';
            resend.textContent = wait && Number.isFinite(wait) ? `Resend code in ${wait}s` : 'Resend verification code';
            resend.disabled = busy || wait > 0;
            verify.disabled = busy || remaining === 0 || !/^[0-9]{6}$/.test(codeInput.value);
        }
        function showEmail(result) {
            attempt = result.attempt;
            expires = Date.now() + result.expiresIn * 1000;
            resendAt = Date.now() + result.resendAfter * 1000;
            byId('email-delivery').textContent = result.delivery === 'LocalMailbox'
                ? 'Your verification code is available in the encrypted local mailbox for'
                : 'Enter the six-digit verification code sent to your registered email address.';
            byId('email-destination').textContent = result.destination;
            byId('admin-feedback').hidden = true;
            login.hidden = true;
            emailForm.hidden = false;
            emailForm.reset();
            paintCode();
            clearInterval(timer);
            timer = setInterval(countdown, 1000);
            countdown();
            emailForm.elements.code.focus();
        }
        async function submitCode(isResend) {
            if (busy || (isResend ? resend.disabled : verify.disabled)) return;
            busy = true;
            codeInput.readOnly = true;
            countdown();
            emailForm.setAttribute('aria-busy', 'true');
            notice(isResend ? 'Requesting a new code…' : 'Verifying code…');
            try {
                const result = await request(isResend ? 'resend-code' : 'verify-code', {
                    email: login.elements.email.value, password: login.elements.password.value,
                    attempt, code: isResend ? null : emailForm.elements.code.value
                });
                if (isResend) {
                    showEmail(result);
                    notice(result.delivery === 'LocalMailbox'
                        ? 'A new code is available in the encrypted local mailbox.'
                        : 'The mail server accepted the new code. Use the most recent email.');
                } else if (result.status === 'Success') {
                    login.reset();
                    emailForm.reset();
                    location.replace('central-admin.html');
                }
            } catch (error) {
                if (error.code === 'EmailSendLimited' || error.code === 'EmailDeliveryFailed')
                    resendAt = Date.now() + error.retryAfter * 1000;
                if (error.code === 'EmailDeliveryFailed') expires = 0;
                if (['MfaLocked', 'EmailAttemptExpired'].includes(error.code)) {
                    expires = 0;
                    resendAt = Infinity;
                }
                notice(error.message, true);
            } finally {
                busy = false;
                codeInput.readOnly = false;
                emailForm.removeAttribute('aria-busy');
                countdown();
            }
        }
        function updateCode() {
            codeInput.value = codeInput.value.replace(/[^0-9]/g, '').slice(0, 6);
            paintCode();
            countdown();
            if (!verify.disabled) submitCode(false);
        }
        codeInput.addEventListener('input', updateCode);
        codeInput.addEventListener('paste', event => {
            if (busy) return;
            event.preventDefault();
            codeInput.value = event.clipboardData.getData('text').replace(/[^0-9]/g, '').slice(0, 6);
            updateCode();
        });
        emailForm.addEventListener('submit', event => {
            event.preventDefault();
            submitCode(false);
        });
        resend.addEventListener('click', () => submitCode(true));
        if (sessionStorage.getItem('legend_systems_platform_password_changed') === 'true') {
            sessionStorage.removeItem('legend_systems_platform_password_changed');
            notice('Password changed. Sign in again with your authenticator.');
        }
        login.addEventListener('submit', async event => {
            event.preventDefault();
            if (loginBusy || Date.now() < loginRetryAt) return;
            const button = loginButton;
            const factor = byId('factor-field');
            const instructions = byId('setup-info');
            loginBusy = true;
            button.disabled = true;
            try {
                const result = await request(step, Object.fromEntries(new FormData(login)));
                login.elements.code.value = '';
                if (result.status === 'Success') {
                    login.reset();
                    location.replace('central-admin.html');
                } else if (result.status === 'EmailCodeRequired') {
                    showEmail(result);
                } else if (result.status === 'EnrollmentRequired') {
                    step = 'enroll';
                    factor.firstChild.textContent = 'Enrollment code ';
                    factor.hidden = false;
                    instructions.hidden = false;
                    instructions.textContent = 'Retrieve the one-time enrollment code privately from your approved delivery channel.';
                } else if (result.status === 'ConfirmEnrollment') {
                    step = 'confirm';
                    factor.firstChild.textContent = 'Authenticator code ';
                    instructions.textContent = 'Add a time-based account to your authenticator with this key: ' +
                        result.secret + '. Use 6 digits and a 30-second period.';
                } else if (result.status === 'Enrolled') {
                    login.reset();
                    login.hidden = true;
                    const recovery = byId('recovery-codes');
                    recovery.textContent = result.recovery.join('\n');
                    recovery.hidden = false;
                    byId('enrollment-return').hidden = false;
                    notice('Save these single-use recovery codes privately. Then sign in with a new authenticator code.');
                } else if (result.status === 'MfaRequired') {
                    factor.hidden = false;
                    instructions.textContent = 'Enter a current authenticator code or one of your recovery codes.';
                    instructions.hidden = false;
                }
            } catch (error) {
                const seconds = Number(error.retryAfter);
                if (error.code === 'EmailSendLimited' && Number.isFinite(seconds) && seconds > 0) {
                    startLoginRetry(seconds);
                } else {
                    notice(error.message, true);
                }
            } finally {
                loginBusy = false;
                button.disabled = Date.now() < loginRetryAt;
            }
        });
        return;
    }

    const shell = byId('admin-shell');
    if (!shell) return;
    const results = byId('admin-results');
    let account;
    let view = 'dashboard';
    let page = 1;
    let filters = {};
    let generation = 0;
    const titles = {
        dashboard: 'Overview', users: 'Users', pending: 'Pending approvals', companies: 'Companies', licences: 'Licences & Subscriptions', packages: 'Subscription Packages', modules: 'Module Management',
        admins: 'Platform administrators', sessions: 'Sessions', audit: 'Audit log', email: 'Email Configuration', otp: 'OTP Configuration'
    };
    const users = {
        id: 'ID', firstName: 'First name', lastName: 'Last name', email: 'Email', phoneNumber: 'Phone',
        emailVerified: 'Verified', status: 'Status', registeredAt: 'Registered', approvedAt: 'Approved',
        approvedBy: 'Approved by', lastLoginAt: 'Last login', assignedCount: 'Companies'
    };
    const columns = {
        users, pending: {
            firstName: 'First name', lastName: 'Last name', email: 'Email',
            emailVerified: 'Verified', status: 'Status', registeredAt: 'Registered'
        },
        admins: { ...users, platformOwner: 'Owner', platformAdmin: 'Admin' },
        companies: { companyCode: 'Code', companyName: 'Company', databaseIdentifier: 'Database', status: 'Status', assignedCount: 'Assigned users' },
        sessions: { id: 'Session', email: 'User', createdAt: 'Created', lastActivity: 'Last activity', expiresAt: 'Expires', status: 'Status' },
        audit: { occurredAt: 'Time', actorEmail: 'Actor', subjectEmail: 'Affected user', action: 'Action', outcome: 'Outcome', reason: 'Reason' }
    };
    const reasons = {
        SecurityReview: 'Security review', PolicyViolation: 'Policy violation',
        NotEligible: 'Registration not eligible', UserRequest: 'User request'
    };
    const labels = {
        approve: 'Approve', reject: 'Reject', suspend: 'Suspend', reactivate: 'Reactivate', revoke: 'Revoke sessions',
        recover: 'Send password recovery', 'grant-admin': 'Grant PlatformAdmin', 'remove-admin': 'Remove PlatformAdmin', 'reset-mfa': 'Reset MFA'
    };
    const actionButton = (label, callback) => {
        const button = element('button', label);
        button.type = 'button';
        button.addEventListener('click', callback);
        return button;
    };
    function value(key, input) {
        if (input === null || input === undefined) return '—';
        if (typeof input === 'boolean' || ['emailVerified', 'platformOwner', 'platformAdmin'].includes(key)) return input ? 'Yes' : 'No';
        if (key === 'status' && input === 'PendingApproval') return 'Pending approval';
        if (key === 'status' && input === 'PendingVerification') return 'Pending verification';
        if (key === 'action' && typeof input === 'string' && input.startsWith('Platform:')) return labels[input.slice(9)] || input;
        if (typeof input === 'string' && /^\d{4}-\d\d-\d\dT/.test(input)) {
            const utc = /(?:Z|[+-]\d\d:\d\d)$/.test(input) ? input : input + 'Z';
            return new Date(utc).toLocaleString();
        }
        return input;
    }
    function table(rows, fields, action) {
        if (!rows.length) return element('p', 'No matching records.');
        const wrap = element('div');
        wrap.className = 'admin-table-wrap';
        const grid = element('table');
        grid.className = 'admin-table';
        const titles = grid.createTHead().insertRow();
        for (const text of Object.values(fields)) {
            const th = element('th', text);
            th.scope = 'col';
            titles.append(th);
        }
        if (action) titles.append(element('th', 'Actions'));
        const body = grid.createTBody();
        for (const item of rows) {
            const row = body.insertRow();
            for (const key of Object.keys(fields)) row.insertCell().textContent = value(key, item[key]);
            if (action) {
                const control = action(item);
                if (control) row.insertCell().append(control);
                else row.insertCell().textContent = '—';
            }
        }
        wrap.append(grid);
        return wrap;
    }
    function select(name, items, selected) {
        const control = element('select');
        control.name = name;
        for (const [key, label] of Object.entries(items)) control.add(new Option(label, key, false, key === selected));
        return control;
    }
    function field(form, name, control) {
        const label = element('label', name);
        label.append(control);
        form.append(label);
    }
    function filterForm() {
        const form = element('form');
        form.className = 'admin-form';
        const search = element('input');
        search.name = 'search';
        search.type = 'search';
        search.maxLength = 100;
        search.value = filters.search || '';
        field(form, 'Search', search);
        if (['users', 'pending', 'admins'].includes(view)) {
            field(form, 'Sort', select('sort', { '': 'Newest', oldest: 'Oldest', name: 'Last name', email: 'Email' }, filters.sort));
            if (view === 'users') field(form, 'Status', select('status', {
                '': 'All', PendingVerification: 'Pending verification',
                PendingApproval: 'Pending approval', Active: 'Active', Suspended: 'Suspended', Rejected: 'Rejected', Disabled: 'Disabled'
            }, filters.status));
            field(form, 'Verification', select('verified', { '': 'All', true: 'Verified', false: 'Unverified' }, filters.verified));
            field(form, 'Company', select('assigned', { '': 'All', true: 'Assigned', false: 'Unassigned' }, filters.assigned));
            const date = element('input');
            date.type = 'date'; date.name = 'after'; date.value = filters.after || '';
            field(form, 'Registered since', date);
        }
        const apply = element('button', 'Apply filters');
        apply.type = 'submit';
        form.append(apply);
        form.addEventListener('submit', event => {
            event.preventDefault();
            filters = Object.fromEntries(new FormData(form));
            page = 1;
            void load();
        });
        return form;
    }
    async function command(userId, action, sessionId) {
        const dialog = byId('admin-dialog');
        byId('dialog-title').textContent = labels[action];
        const body = byId('dialog-body');
        body.replaceChildren(element('p', 'Confirm this action for user ' + userId + '.'));
        const reasonRequired = action === 'reject' || action === 'suspend';
        const reason = select('reason', { '': 'Choose a reason', ...reasons });
        reason.required = reasonRequired;
        if (reasonRequired) field(body, 'Reason', reason);
        const confirm = byId('dialog-confirm');
        confirm.hidden = false;
        dialog.returnValue = 'cancel';
        dialog.showModal();
        dialog.querySelector('[value=cancel]').formNoValidate = true;
        await new Promise(resolve => dialog.addEventListener('close', resolve, { once: true }));
        if (dialog.returnValue !== 'confirm') return;
        try {
            const result = await request('users/' + userId + '/change', {
                action, reason: reason.value || null, sessionId: sessionId || null
            });
            await load();
            notice(result.message);
        } catch (error) { notice(error.message, true); }
    }
    const assignmentColumns = {
        company: 'Company', localUserId: 'ERP user ID', erpUser: 'Mapped ERP user',
        role: 'ERP permission group', accessStatus: 'Access status'
    };
    async function assignCompanies(user) {
        const path = 'users/' + user.id + '/assignments';
        const dialog = byId('admin-dialog');
        const body = byId('dialog-body');
        const content = element('div');
        content.className = 'assignment-editor';
        byId('dialog-title').textContent = 'Assign Companies · ' + user.email;
        byId('dialog-confirm').hidden = true;
        body.replaceChildren(content);
        dialog.showModal();
        async function render(selectCompany = '') {
            const data = await request(path);
            const message = element('p');
            message.setAttribute('role', 'status');
            const company = element('select');
            const placeholder = element('option', 'Select an active company');
            placeholder.value = '';
            company.append(placeholder);
            for (const item of data.companies) {
                const option = element('option', item.name);
                option.value = item.id;
                company.append(option);
            }
            company.value = selectCompany;
            const picker = element('div');
            let lookupGeneration = 0;
            const edit = item => {
                company.value = String(item.companyId);
                void loadUsers('', 1);
            };
            async function change(companyId, payload) {
                const controls = [...content.querySelectorAll('button, select, input')].filter(item => !item.disabled);
                controls.forEach(item => item.disabled = true);
                try {
                    const response = await request(path + '/' + companyId, payload);
                    await render(String(companyId));
                    notice(response.message);
                } catch (error) { message.textContent = error.message; }
                finally { controls.forEach(item => item.disabled = false); }
            }
            async function loadUsers(search, page) {
                const ticket = ++lookupGeneration;
                const companyId = company.value;
                picker.replaceChildren();
                if (!companyId || !data.subjectActive) return;
                const query = new URLSearchParams({ search, page });
                const filters = element('form');
                filters.className = 'admin-form';
                const input = element('input');
                input.type = 'search';
                input.maxLength = 100;
                input.value = search;
                field(filters, 'Search ERP users', input);
                const submit = element('button', 'Search');
                submit.type = 'submit';
                filters.append(submit);
                filters.addEventListener('submit', event => { event.preventDefault(); void loadUsers(input.value, 1); });
                picker.append(filters, element('p', 'Loading ERP users…'));
                try {
                    const result = await request(path + '/' + companyId + '/erp-users?' + query);
                    if (ticket !== lookupGeneration) return;
                    const users = element('select');
                    const prompt = element('option', 'Select an ERP user and permission group');
                    prompt.value = '';
                    users.append(prompt);
                    for (const item of result.users) {
                        const option = element('option', (item.username || item.description || item.id) +
                            ' · ' + (item.role || 'No valid permission group'));
                        option.value = item.id;
                        option.disabled = !item.eligible;
                        users.append(option);
                    }
                    const mapping = element('div');
                    field(mapping, 'Mapped ERP user', users);
                    const actions = element('div');
                    actions.className = 'header-actions';
                    const save = actionButton('Save active assignment', () =>
                        void change(companyId, { localUserId: Number(users.value), active: true }));
                    save.className = 'admin-primary';
                    save.disabled = true;
                    users.addEventListener('change', () => { save.disabled = !users.value; });
                    const prev = actionButton('Previous ERP users', () => void loadUsers(search, page - 1));
                    const next = actionButton('Next ERP users', () => void loadUsers(search, page + 1));
                    prev.disabled = page === 1;
                    next.disabled = !result.hasMore;
                    actions.append(save, prev, next);
                    picker.replaceChildren(filters, mapping, actions);
                } catch (error) {
                    if (ticket === lookupGeneration) picker.replaceChildren(filters, element('p', error.message));
                }
            }
            company.addEventListener('change', () => void loadUsers('', 1));
            const choice = element('div');
            if (data.subjectActive) field(choice, 'Company', company);
            else choice.append(element('p', 'This central account must be active before you can add or reactivate assignments.'));
            const existing = table(data.assignments, assignmentColumns, item => {
                const controls = element('div');
                controls.className = 'company-row-actions';
                if (data.subjectActive && data.companies.some(option => option.id === item.companyId))
                    controls.append(actionButton(item.active ? 'Change mapping' : 'Reactivate or remap', () => edit(item)));
                if (item.active) controls.append(actionButton('Deactivate', () => {
                    if (window.confirm('Deactivate this assignment?')) void change(item.companyId, { active: false });
                }));
                return controls;
            });
            content.replaceChildren(existing, choice, picker, message);
            if (company.value) await loadUsers('', 1);
        }
        try { await render(); }
        catch (error) { content.replaceChildren(element('p', error.message)); }
    }

    async function details(id) {
        try {
            const detail = await request('users/' + id);
            const dialog = byId('admin-dialog');
            byId('dialog-title').textContent = 'User details';
            const dl = element('dl');
            dl.className = 'detail-list';
            for (const [key, label] of Object.entries(users)) {
                if (detail.profile[key] !== undefined) dl.append(element('dt', label), element('dd', value(key, detail.profile[key])));
            }
            const assignments = element('section');
            assignments.append(element('h3', 'Company assignments'));
            void request('users/' + id + '/assignments')
                .then(result => assignments.append(table(result.assignments, assignmentColumns)))
                .catch(() => assignments.append(element('p', 'Company assignment details are unavailable.')));
            byId('dialog-body').replaceChildren(dl, assignments, element('h3', 'Recent activity'),
                table(detail.activity, { occurredAt: 'Time', action: 'Action', outcome: 'Outcome', reason: 'Reason' }));
            byId('dialog-confirm').hidden = true;
            dialog.showModal();
        } catch (error) { notice(error.message, true); }
    }
    function userActions(user) {
        const box = element('div');
        box.append(actionButton('Details', () => void details(user.id)));
        if (view === 'users' && (account.owner || (!user.platformOwner && !user.platformAdmin)))
            box.append(actionButton('Assign Companies', () => void assignCompanies(user)));
        if (user.platformOwner || (user.platformAdmin && !account.owner)) return box;
        const actions = { '': 'Choose action' };
        if (user.status === 'PendingApproval' && user.emailVerified) actions.approve = labels.approve;
        if (['PendingApproval', 'PendingVerification'].includes(user.status)) actions.reject = labels.reject;
        if (user.status === 'Active') Object.assign(actions, { suspend: labels.suspend, recover: labels.recover, revoke: labels.revoke });
        if (user.status === 'Suspended' && user.emailVerified) actions.reactivate = labels.reactivate;
        if (account.owner && user.status === 'Active' && user.emailVerified && !user.platformAdmin) actions['grant-admin'] = labels['grant-admin'];
        if (account.owner && user.platformAdmin) {
            actions['remove-admin'] = labels['remove-admin'];
            actions['reset-mfa'] = labels['reset-mfa'];
        }
        if (Object.keys(actions).length > 1) {
            const choices = select('action', actions);
            choices.setAttribute('aria-label', 'Action for ' + user.email);
            choices.addEventListener('change', () => {
                const selected = choices.value;
                choices.value = '';
                if (selected) void command(user.id, selected);
            });
            box.append(choices);
        }
        return box;
    }
    function otpSettings(settings, production = false) {
        const form = element('form');
        form.className = 'email-settings';
        for (const [name, label, max] of [
            ['expiryMinutes', 'Code expiry in minutes', 15], ['cooldownSeconds', 'Resend cooldown in seconds', 300],
            ['sendsPerHour', 'Maximum sends per hour', 30], ['verificationAttempts', 'Maximum verification attempts', 10]
        ]) {
            const input = element('input');
            input.type = 'number';
            input.name = name;
            input.value = settings[name];
            input.min = production ? ({ cooldownSeconds: 60, sendsPerHour: 2, verificationAttempts: 2 }[name] ?? 1) : 1;
            input.max = production && name !== 'cooldownSeconds' ? 5 : max;
            input.required = true;
            field(form, label, input);
        }
        for (const [name, label] of (production ? [] : [['limitHourlySends', 'Apply the hourly send limit'], ['enforceCooldown', 'Apply the resend cooldown']])) {
            const input = element('input');
            input.type = 'checkbox';
            input.name = name;
            input.checked = settings[name];
            field(form, label, input);
        }
        const button = element('button', 'Save OTP settings');
        button.type = 'submit';
        button.className = 'admin-primary';
        form.append(button);
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const data = Object.fromEntries([...form.elements].filter(control => control.name).map(control =>
                [control.name, control.type === 'checkbox' ? control.checked : Number(control.value)]));
            button.disabled = true;
            if (production) Object.assign(data, { limitHourlySends: true, enforceCooldown: true });
            try { notice((await request('otp-settings', data)).message); }
            catch (error) { notice(error.message, true); }
            finally { button.disabled = false; }
        });
        results.replaceChildren(element('p', 'These settings apply to administrator email OTP. Request throttling and account lockout remain active.'), form);
    }
    function emailSettings(response) {
        if (response.managedByInstallation) {
            const details = element('dl');
            for (const [label, value] of Object.entries({
                Status: response.configured ? 'Configured (delivery unverified)' : 'Configuration invalid',
                Host: response.host, Port: response.port, Sender: response.from,
                'Display name': response.displayName, Username: response.username,
                Security: 'STARTTLS', 'Timeout (seconds)': response.timeoutSeconds
            })) details.append(element('dt', label), element('dd', value || '—'));
            results.replaceChildren(element('p', 'Production SMTP is managed through the secured IIS installation settings.'), details);
            return;
        }
        const form = element('form');
        form.className = 'email-settings';
        form.addEventListener('submit', event => event.preventDefault());
        const summary = element('p', 'STARTTLS is required. A successful test email and its confirmation code are required to save.');
        const fields = [
            ['host', 'SMTP server', 'text'], ['port', 'SMTP port', 'number'],
            ['from', 'Sender email', 'email'], ['displayName', 'Sender display name', 'text'],
            ['username', 'SMTP username', 'text'], ['password', 'SMTP password or app password', 'password'],
            ['timeoutSeconds', 'Timeout in seconds', 'number']
        ];
        for (const [name, label, type] of fields) {
            const input = element('input');
            input.name = name;
            input.type = type;
            input.required = !['displayName', 'password'].includes(name);
            input.maxLength = 254;
            if (name === 'password') {
                input.autocomplete = 'new-password';
                input.placeholder = 'Leave blank to keep the current password';
            } else {
                input.value = response[name] ?? '';
            }
            if (type === 'number') { input.min = 1; input.max = name === 'port' ? 65535 : 60; }
            field(form, label, input);
        }
        const actions = element('div');
        actions.className = 'header-actions';
        const confirmation = element('div');
        confirmation.className = 'email-settings-confirmation';
        confirmation.hidden = true;
        const code = element('input');
        code.inputMode = 'numeric';
        code.autocomplete = 'one-time-code';
        code.maxLength = 6;
        field(confirmation, 'Confirmation code from your test email', code);
        const save = actionButton('Save Settings', () => void run('save'));
        confirmation.append(save);
        const connection = actionButton('Test Connection', () => void run('test-connection'));
        const send = actionButton('Send Test Email', () => void run('send-test'));
        actions.append(connection, send);
        form.append(actions, confirmation);
        const history = element('div');
        const historyColumns = { at: 'Time', purpose: 'Purpose', result: 'Result' };
        const renderHistory = rows => history.replaceChildren(table(rows.map(item =>
            ({ ...item, at: new Date(item.at).toLocaleString() })), historyColumns));
        renderHistory(response.history);
        const refresh = actionButton('Refresh history', async () => {
            try { renderHistory((await request('email-settings')).history); }
            catch (error) { notice(error.message, true); }
        });
        form.addEventListener('input', event => {
            if (event.target === code) return;
            confirmation.hidden = true;
            code.value = '';
        });
        async function run(action) {
            if (action === 'save' && !/^[0-9]{6}$/.test(code.value)) {
                notice('Enter the six-digit confirmation code.', true);
                return;
            }
            if (action !== 'save' && !form.reportValidity()) return;
            const payload = action === 'save' ? { code: code.value } : Object.fromEntries(new FormData(form));
            if (action !== 'save') {
                payload.port = Number(payload.port);
                payload.timeoutSeconds = Number(payload.timeoutSeconds);
            }
            const buttons = [connection, send, save];
            const inputs = [...form.querySelectorAll('input')];
            for (const control of [...buttons, ...inputs]) control.disabled = true;
            form.setAttribute('aria-busy', 'true');
            notice(action === 'save' ? 'Saving settings…' : 'Testing SMTP…');
            try {
                const result = await request('email-settings/' + action, payload);
                if (action === 'save') {
                    await load();
                    notice(result.message);
                    return;
                }
                if (action === 'send-test') {
                    confirmation.hidden = false;
                    code.value = '';
                }
                notice(result.message);
                renderHistory((await request('email-settings')).history);
            } catch (error) {
                if (action === 'send-test') confirmation.hidden = true;
                notice(error.message, true);
            } finally {
                for (const control of [...buttons, ...inputs]) control.disabled = false;
                form.removeAttribute('aria-busy');
                if (action === 'send-test' && !confirmation.hidden) code.focus();
            }
        }
        results.replaceChildren(summary, element('p', 'Approved endpoints: ' + response.approvedEndpoints.join(', ')),
            form, element('h2', 'Email Delivery History'), refresh, history);
    }
    const companyDetails = {
        code: 'Company code', name: 'Company name', tradingName: 'Trading name',
        registrationNumber: 'Registration number', taxNumber: 'Tax or VAT number', contactEmail: 'Contact email',
        contactTelephone: 'Telephone', physicalAddress: 'Physical address', server: 'Database server',
        port: 'Database port', database: 'Database name', username: 'Database username'
    };
    const companyColumns = {
        code: 'Code', name: 'Company', status: 'Status',
        connectionStatus: 'Connection', lastConnectionSuccessAt: 'Last successful test'
    };
    let companyDefaults;
    async function companyRequest(path, payload, success) {
        try {
            const response = await request(path, payload);
            await load();
            notice(success || response.message);
        } catch (error) { notice(error.message, true); }
    }
    async function downloadCompanyBackup(company, restoreArchive = false) {
        if (typeof window.showSaveFilePicker !== 'function') {
            notice('Use a supported desktop browser to save a company backup without loading the archive into memory.', true);
            return;
        }
        try {
            const destination = await window.showSaveFilePicker({
                suggestedName: 'company-' + company.id + '-' + new Date().toISOString().slice(0, 10) + (restoreArchive ? '.bor' : '.sql.gz')
            });
            const url = new URL(window.apiUrl('api/central-admin/companies/' + company.id + (restoreArchive ? '/restore-archive' : '/backup')));
            if (url.protocol !== 'https:') throw new Error('Company backups require an HTTPS API.');
            notice('Preparing backup for ' + company.name + '…');
            const response = await fetch(url, {
                method: 'POST', credentials: 'include', redirect: 'error', cache: 'no-store',
                headers: { 'X-BackOffice-Central': '1' }, signal: AbortSignal.timeout(65 * 60 * 1000)
            });
            if (!response.ok) {
                const detail = await response.json().catch(() => ({}));
                throw new Error(detail.message || 'The company backup could not be downloaded.');
            }
            if (!response.body) throw new Error('The browser could not open the backup stream.');
            notice('Saving backup for ' + company.name + '…');
            const total = Number(response.headers.get('Content-Length'));
            let received = 0;
            let nextUpdate = 0;
            const progress = new TransformStream({
                transform(chunk, controller) {
                    received += chunk.byteLength;
                    if (total > 0 && performance.now() >= nextUpdate) {
                        notice('Saving backup for ' + company.name + '… ' + Math.min(100, Math.floor(received * 100 / total)) + '%');
                        nextUpdate = performance.now() + 500;
                    }
                    controller.enqueue(chunk);
                }
            });
            await response.body.pipeThrough(progress).pipeTo(await destination.createWritable());
            const checksum = response.headers.get('X-Backup-SHA256');
            notice('Backup saved.' + (checksum ? ' SHA-256: ' + checksum : ''));
        } catch (error) {
            if (error.name !== 'AbortError') notice(error.message, true);
        }
    }
    async function restoreCompanyData(company) {
        if (typeof window.showOpenFilePicker !== 'function') {
            notice('Use a supported desktop browser to select a signed company restore archive.', true);
            return;
        }
        let timer;
        try {
            const [selection] = await window.showOpenFilePicker({
                multiple: false,
                types: [{ description: 'BackOffice restore archive', accept: { 'application/octet-stream': ['.bor'] } }]
            });
            const file = await selection.getFile();
            if (file.size > 32 * 1024 * 1024) throw new Error('The restore archive exceeds 32 MiB.');
            const expected = 'RESTORE ' + company.database;
            const confirmation = window.prompt('This replaces existing company data. Type ' + expected + ' to confirm.');
            if (confirmation === null) return;
            if (confirmation !== expected) throw new Error('The destination confirmation did not match.');
            const path = 'companies/' + company.id;
            const url = new URL(window.apiUrl('api/central-admin/' + path + '/restore'));
            if (url.protocol !== 'https:') throw new Error('Restore requires an HTTPS API.');
            notice('Uploading restore archive…');
            const stages = {
                Receiving: 'Receiving archive', Validating: 'Validating and staging data',
                WaitingForExclusiveAccess: 'Waiting for exclusive access', WritingCheckpoint: 'Saving recovery checkpoint',
                Applying: 'Applying restored data', Committing: 'Committing restore'
            };
            let active = true;
            timer = setInterval(async () => {
                try {
                    const status = await request(path + '/restore-status');
                    if (active && stages[status.stage]) notice(stages[status.stage] + '…');
                } catch { /* The restore response remains authoritative. */ }
            }, 2500);
            try {
                const response = await fetch(url, {
                    method: 'POST', credentials: 'include', redirect: 'error', cache: 'no-store',
                    headers: { 'Content-Type': 'application/octet-stream', 'X-BackOffice-Central': '1',
                        'X-BackOffice-Restore-Confirm': confirmation },
                    body: file, signal: AbortSignal.timeout(16 * 60 * 1000)
                });
                const result = await response.json().catch(() => ({}));
                if (!response.ok) throw new Error(result.message || 'Company restore failed.');
                notice('Company data restored. Recovery checkpoint: ' + result.checkpoint);
            } finally { active = false; }
        } catch (error) {
            if (error.name !== 'AbortError') notice(error.message, true);
        } finally { clearInterval(timer); }
    }
    async function inspectCompanyRestore(company) {
        try {
            const path = 'companies/' + company.id;
            const status = await request(path + '/restore-status');
            notice((status.message || status.stage) + (status.checkpoint ? ' Checkpoint: ' + status.checkpoint : ''));
            if (status.stage !== 'CommitUnknown') return;
            const expected = 'ACKNOWLEDGE ' + company.database;
            const confirmation = window.prompt('Verify the destination database and recovery checkpoint before resuming writes. Type ' + expected + ' only after verification.');
            if (confirmation === null) return;
            if (confirmation !== expected) throw new Error('The destination confirmation did not match.');
            const url = new URL(window.apiUrl('api/central-admin/' + path + '/restore-acknowledge'));
            if (url.protocol !== 'https:') throw new Error('Restore acknowledgement requires an HTTPS API.');
            const response = await fetch(url, {
                method: 'POST', credentials: 'include', redirect: 'error', cache: 'no-store',
                headers: { 'X-BackOffice-Central': '1', 'X-BackOffice-Restore-Confirm': confirmation }
            });
            const result = await response.json().catch(() => ({}));
            if (!response.ok) throw new Error(result.message || 'The acknowledgement was refused.');
            notice(result.message);
        } catch (error) { notice(error.message, true); }
    }
    async function companyDetailsView(id) {
        try {
            const company = await request('companies/' + id);
            if (view !== 'companies') return;
            const detail = element('dl');
            detail.className = 'company-detail';
            for (const [name, label] of Object.entries({
                ...companyDetails, status: 'Status',
                connectionStatus: 'Connection', lastConnectionSuccessAt: 'Last successful test',
                createdAt: 'Created', createdBy: 'Created by (user ID)', modifiedAt: 'Modified', modifiedBy: 'Modified by (user ID)'
            })) {
                detail.append(element('dt', label), element('dd', value(name, company[name])));
            }
            results.replaceChildren(actionButton('Back to companies', () => void load()), element('h2', company.name), detail);
            if (company.status === 'Inactive')
                results.append(actionButton('Initialize missing administrator', () => repairCompanyAdministrator(company)),
                    actionButton('Preview missing defaults', () => void previewCompanyDefaults(company)));
        } catch (error) { notice(error.message, true); }
    }
    async function previewCompanyDefaults(company) {
        const endpoint = 'companies/' + encodeURIComponent(company.id) + '/default-data';
        try {
            const preview = await request(endpoint);
            if (view !== 'companies') return;
            const missing = Object.entries(preview.missing);
            const counts = element('ul');
            for (const [table, count] of missing) counts.append(element('li', table + ' · ' + count));
            const back = actionButton('Back to company', () => void companyDetailsView(company.id));
            results.replaceChildren(element('h2', 'Default data for ' + company.name),
                element('p', missing.length ? 'Missing records in ' + preview.database : 'All default keys are present.'),
                counts, back);
            if (!preview.administratorMapped)
                results.append(element('p', 'The original administrator has no active mapping. Review the administrator setup separately.'));
            if (!missing.length) return;
            const confirm = actionButton('Back up and add missing defaults', async () => {
                const expected = 'REPAIR ' + preview.database;
                if (window.prompt('The API will retain a backup before adding records. Type ' + expected + ' to confirm.') !== expected) return;
                confirm.disabled = true;
                back.disabled = true;
                try {
                    const applied = await request(endpoint, { confirmation: expected });
                    notice(applied.message);
                    if (applied.backup)
                        results.replaceChildren(element('h2', 'Default data repaired'),
                            element('p', applied.backup), element('p', 'SHA-256 ' + applied.sha256), back);
                    else await previewCompanyDefaults(company);
                } catch (error) { notice(error.message, true); }
                finally { confirm.disabled = false; back.disabled = false; }
            });
            results.append(confirm);
        } catch (error) { notice(error.message, true); }
    }
    async function migrationCredentials(id) {
        const path = 'companies/' + id + '/migration-credentials';
        try {
            const status = await request(path);
            if (view !== 'companies') return;
            const form = element('form');
            form.className = 'company-form';
            form.addEventListener('submit', e => e.preventDefault());
            const section = element('fieldset');
            section.append(element('legend', 'Migration credentials'));
            const info = element('p', status.configured ? 'Protected credential configured (connection not verified).' : 'Migration credential missing or invalid.');
            const user = element('input'); user.required = true; user.maxLength = 32;
            const password = element('input'); password.type = 'password'; password.required = true; password.autocomplete = 'new-password';
            section.append(info, element('p', 'Use a separate, non-root MySQL account with migration permissions for this database only.'));
            field(section, 'Migration username', user);
            field(section, 'Migration password', password);
            const actions = element('div'); actions.className = 'header-actions';
            async function submit(save) {
                if (!form.reportValidity()) return;
                const controls = [...form.querySelectorAll('input,button')];
                controls.forEach(c => c.disabled = true);
                try {
                    const response = await request(path, { username: user.value, password: password.value, save });
                    info.textContent = response.message;
                    if (save) password.value = '';
                } catch (error) { info.textContent = error.message; }
                finally { controls.forEach(c => c.disabled = false); }
            }
            actions.append(actionButton('Test connection', () => void submit(false)), actionButton('Save migration credentials', () => void submit(true)), actionButton('Back', () => void load()));
            form.append(section, actions);
            results.replaceChildren(element('h2', 'Company migration credentials'), form);
        } catch (error) { notice(error.message, true); }
    }
    async function companyForm(id) {
        let existing;
        try { existing = id ? await request('companies/' + id) : companyDefaults; }
        catch (error) { notice(error.message, true); return; }
        if (view !== 'companies') return;
        const form = element('form');
        form.className = 'company-form';
        form.addEventListener('submit', event => event.preventDefault());
        const identity = element('fieldset');
        const connection = element('fieldset');
        identity.append(element('legend', 'Company details'));
        connection.append(element('legend', 'Database connection'));
        const identityFields = element('div');
        const connectionFields = element('div');
        identityFields.className = connectionFields.className = 'company-fields';
        identity.append(identityFields);
        connection.append(connectionFields);
        const required = ['code', 'name', 'server', 'port', 'database', 'username'];
        for (const [name, label] of Object.entries({ ...companyDetails, password: 'Database password' })) {
            const input = name === 'physicalAddress' ? element('textarea') : element('input');
            input.name = name;
            input.required = required.includes(name);
            if (name !== 'physicalAddress') input.type = ({ port: 'number', password: 'password', contactEmail: 'email' })[name] || 'text';
            input.maxLength = ({
                code: 64, name: 200, tradingName: 200, registrationNumber: 64, taxNumber: 64,
                contactTelephone: 40, physicalAddress: 500, database: 64, username: 96
            })[name] || 254;
            if (name === 'port') { input.min = 1; input.max = 65535; }
            if (name === 'password') {
                input.autocomplete = 'new-password';
                input.placeholder = 'Leave blank to keep the saved credential';
            } else input.value = existing[name] ?? '';
            const group = ['server', 'port', 'database', 'username', 'password'].includes(name) ? connectionFields : identityFields;
            field(group, label, input);
        }
        form.append(identity, connection);
        const configureLicence = element('input');
        configureLicence.type = 'checkbox';
        if (!id) field(form, 'Configure licence after registration', configureLicence);
        const actions = element('div');
        actions.className = 'header-actions';
        const test = actionButton('Test Database Connection', () => void submit(false));
        const save = actionButton(id ? 'Save Changes' : 'Register Company', () => void submit(true));
        save.className = 'admin-primary';
        const cancel = actionButton('Cancel', () => void load());
        actions.append(test, save, cancel);
        form.append(actions);
        async function submit(isSave) {
            if (!form.reportValidity()) return;
            const body = Object.fromEntries(new FormData(form));
            body.port = Number(body.port);
            const path = id ? 'companies/' + id + (isSave ? '/update' : '/test-edit') :
                'companies/' + (isSave ? 'register' : 'test');
            const controls = form.querySelectorAll('button, input, textarea');
            controls.forEach(input => input.disabled = true);
            notice('Checking the database connection…');
            try {
                const response = await request(path, body);
                if (isSave) form.elements.password.value = '';
                if (isSave && !id && configureLicence.checked) {
                    window.BackOfficeLicensing.search(body.code);
                    byId('licences-nav').click();
                } else if (isSave) await load();
                notice(response.message);
            } catch (error) { form.elements.password.value = ''; notice(error.message, true); }
            finally { controls.forEach(input => input.disabled = false); }
        }
        results.replaceChildren(element('h2', id ? 'Edit Company' : 'Register Existing Company'),
            element('p', 'Company management uses the approved local endpoint. Registration starts inactive and grants no company access.'), form);
    }
    function administratorPasswordFields(container) {
        for (const [name, label] of [['administratorPassword', 'Administrator password'],
            ['administratorConfirmation', 'Confirm administrator password']]) {
            const input = element('input');
            input.type = 'password';
            input.name = name;
            input.autocomplete = 'new-password';
            input.minLength = 12;
            input.maxLength = 128;
            input.required = true;
            field(container, label, input);
        }
    }

    function readAdministratorPasswords(form) {
        const password = form.elements.administratorPassword.value;
        const confirmPassword = form.elements.administratorConfirmation.value;
        if (password !== confirmPassword || password !== password.trim()) {
            notice('Enter matching administrator passwords without leading or trailing whitespace.', true);
            return null;
        }
        return { password, confirmPassword };
    }

    function repairCompanyAdministrator(company) {
        const form = element('form');
        form.className = 'company-form';
        const fields = element('div');
        fields.className = 'company-fields';
        const username = element('input');
        username.type = 'text';
        username.autocomplete = 'off';
        username.maxLength = 100;
        username.value = 'admin';
        username.required = true;
        field(fields, 'Local administrator username', username);
        administratorPasswordFields(fields);
        const submit = element('button', 'Initialize Administrator');
        submit.type = 'submit';
        form.append(element('h3', 'Initialize missing administrator'),
            element('p', 'Uses the verified central user recorded on the original provisioning job. Existing accounts and permissions are preserved.'),
            fields, submit, actionButton('Cancel', () => void load()));
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const credentials = readAdministratorPasswords(form);
            if (!credentials) return;
            submit.disabled = true;
            try {
                const response = await request('companies/' + encodeURIComponent(company.id) + '/initialize-administrator',
                    { username: username.value, ...credentials });
                form.reset();
                await load();
                notice(response.message);
            } catch (error) { notice(error.message, true); }
            finally { submit.disabled = false; }
        });
        results.replaceChildren(form);
    }

    async function provisioningWizard(job, approved) {
        const endpoint = 'companies/provisioning';
        if (!job && !approved) {
            try { approved = await request(endpoint + '/options'); }
            catch (error) { notice(error.message, true); return; }
        }
        if (view !== 'companies') return;
        const wizard = element('div');
        wizard.className = 'company-wizard';
        results.replaceChildren(wizard);
        const values = { ...approved };
        let pageNumber = 0;
        let logo = null;
        const headings = ['Company Information', 'Database Configuration', 'Company Setup', 'Provisioning Progress'];
        let administratorPassword = '';
        let administratorConfirmation = '';
        const definitions = [
            [['code', 'Company code', 'text'], ['name', 'Company name', 'text'], ['tradingName', 'Trading name', 'text', false],
            ['registrationNumber', 'Registration number', 'text', false], ['taxNumber', 'Tax or VAT number', 'text', false],
            ['contactEmail', 'Contact email', 'email', false], ['contactTelephone', 'Telephone', 'tel', false],
            ['physicalAddress', 'Physical address', 'text', false], ['country', 'Country code', 'text'], ['currency', 'Currency code', 'text']],
            [['server', 'Approved server', 'text'], ['port', 'Port', 'number'], ['database', 'Approved database name', 'text'],
            ['credentialReference', 'Provisioning credential reference', 'text']],
            [['financialStart', 'Financial year start', 'date'], ['periodCount', 'Number of accounting periods', 'number'],
            ['currentPeriod', 'Current accounting period', 'number'], ['administratorEmail', 'Verified central administrator email', 'email'],
                ...(approved?.configuredAccount ? [['administratorUsername', 'Local administrator username', 'text']] : [])]
        ];
        if (job) { await showProgress(job); return; }
        render();
        function collectFields(form) {
            const fields = new FormData(form);
            fields.delete('administratorPassword');
            fields.delete('administratorConfirmation');
            Object.assign(values, Object.fromEntries(fields));
        }
        function render() {
            const form = element('form');
            form.className = 'company-form';
            const title = element('h2', headings[pageNumber]);
            const step = element('p', 'Step ' + (pageNumber + 1) + ' of 4');
            const fields = element('div');
            fields.className = 'company-fields';
            for (const [name, label, type, required = true] of definitions[pageNumber]) {
                const input = element('input');
                input.name = name;
                input.type = type;
                input.required = required;
                input.readOnly = pageNumber === 1 && !(approved?.configuredAccount && name === 'database');
                if (name === 'administratorUsername') { input.maxLength = 100; input.pattern = '[A-Za-z0-9_.\\-]{1,100}'; }
                if (name === 'database' && approved?.configuredAccount) {
                    input.maxLength = 64;
                    input.pattern = '[A-Za-z0-9_]{1,64}';
                }
                input.value = values[name] ?? (name === 'periodCount' ? '12' : name === 'currentPeriod' ? '1' : name === 'administratorUsername' ? 'admin' : '');
                if (type === 'number') { input.min = 1; input.max = name === 'port' ? 65535 : 13; }
                const cap = {
                    code: 64, name: 200, tradingName: 200, registrationNumber: 64, taxNumber: 64,
                    contactEmail: 254, contactTelephone: 40, physicalAddress: 500, country: 2, currency: 3
                };
                if (cap[name]) input.maxLength = cap[name];
                if (name === 'country' || name === 'currency') {
                    input.pattern = name === 'country' ? '[A-Za-z]{2}' : '[A-Za-z]{3}';
                    input.placeholder = name === 'country' ? 'ZA' : 'ZAR';
                }
                field(fields, label, input);
            }
            if (!pageNumber) {
                const file = element('input');
                file.type = 'file';
                file.accept = 'image/png,image/jpeg';
                file.addEventListener('change', async () => {
                    const image = file.files[0];
                    if (!image) { logo = null; return; }
                    if (image.size > 48000 || !['image/png', 'image/jpeg'].includes(image.type)) {
                        file.value = '';
                        logo = null;
                        notice('Choose a PNG or JPEG no larger than 48 KB.', true);
                        return;
                    }
                    const reader = new FileReader();
                    reader.addEventListener('load', () => { logo = String(reader.result).split(',')[1]; });
                    reader.readAsDataURL(image);
                });
                field(fields, logo ? 'Company logo selected' : 'Company logo (optional)', file);
            }
            const actions = element('div');
            actions.className = 'header-actions';
            const previous = actionButton(pageNumber ? 'Back' : 'Cancel', () => {
                collectFields(form);
                if (pageNumber) { pageNumber--; render(); } else void load();
            });
            const next = element('button', pageNumber === 2 ? 'Review and Confirm' : 'Continue');
            next.type = 'submit';
            next.className = 'admin-primary';
            actions.append(previous, next);
            if (pageNumber === 1) actions.prepend(actionButton('Test Database and Check Name', () => void check()));
            if (pageNumber === 2) {
                if (approved.configuredAccount) {
                    form.append(element('h3', 'Administrator Account'));
                    administratorPasswordFields(fields);
                }
                form.append(element('p', approved.configuredAccount
                    ? 'Choose an active, verified central user. The local ADMINISTRATOR account is linked before the new company is registered inactive.'
                    : 'Choose an active, verified central user for the provisioning request.'));
            }
            form.append(fields, actions);
            form.addEventListener('submit', async event => {
                event.preventDefault();
                collectFields(form);
                if (pageNumber === 1 && !await check()) return;
                if (pageNumber < 2) { pageNumber++; render(); return; }
                if (Number(values.currentPeriod) > Number(values.periodCount)) {
                    notice('Current period must be within the selected number of periods.', true);
                    return;
                }
                if (approved.configuredAccount) {
                    const credentials = readAdministratorPasswords(form);
                    if (!credentials) return;
                    administratorPassword = credentials.password;
                    administratorConfirmation = credentials.confirmPassword;
                }
                review();
            });
            wizard.replaceChildren(step, title, form);
            async function check() {
                values.database = form.elements.database.value.trim();
                if (!form.elements.database.reportValidity()) return false;
                for (const button of actions.querySelectorAll('button')) button.disabled = true;
                try {
                    const reply = await request(endpoint + '/check', { database: values.database });
                    notice(reply.message);
                    return true;
                } catch (error) { notice(error.message, true); return false; }
                finally { for (const button of actions.querySelectorAll('button')) button.disabled = false; }
            }
        }
        function review() {
            const summary = element('dl');
            summary.className = 'company-detail';
            for (const [key, label] of Object.entries({
                code: 'Company code', name: 'Company name',
                server: 'Server', database: 'Database', financialStart: 'Financial start',
                currentPeriod: 'Current period', administratorEmail: 'Intended central administrator',
                ...(approved.configuredAccount ? { administratorUsername: 'Local administrator username' } : {})
            }))
                summary.append(element('dt', label), element('dd', values[key]));
            const back = actionButton('Back to setup', () => {
                administratorPassword = administratorConfirmation = '';
                render();
            });
            const submit = actionButton('Create New Company', async () => {
                submit.disabled = back.disabled = true;
                try {
                    const company = Object.fromEntries(Object.keys(companyDetails).map(key => [key, values[key] || null]));
                    company.port = Number(company.port);
                    const reply = await request(endpoint, {
                        company, country: values.country.toUpperCase(),
                        currency: values.currency.toUpperCase(), financialStart: values.financialStart, periodCount: Number(values.periodCount),
                        currentPeriod: Number(values.currentPeriod), administratorEmail: values.administratorEmail, logo,
                        administrator: approved.configuredAccount ? { username: values.administratorUsername,
                            password: administratorPassword, confirmPassword: administratorConfirmation } : null
                    });
                    administratorPassword = administratorConfirmation = '';
                    sessionStorage.setItem('legend_systems_company_provisioning_job', reply.job);
                    await showProgress(reply.job);
                } catch (error) { notice(error.message, true); submit.disabled = back.disabled = false; }
            });
            submit.className = 'admin-primary';
            const reviewActions = element('div');
            reviewActions.className = 'header-actions';
            reviewActions.append(back, submit);
            wizard.replaceChildren(element('h2', 'Review new company'), summary,
                element('p', 'This creates a new company database and registers it inactive. Activation is a separate action.'), reviewActions);
        }
        async function showProgress(id) {
            const meter = element('progress');
            meter.max = 100;
            meter.value = 0;
            meter.setAttribute('aria-label', 'Company provisioning progress');
            const status = element('p', 'Preparing company provisioning…');
            status.setAttribute('role', 'status');
            const info = element('div');
            wizard.replaceChildren(element('p', 'Step 4 of 4'), element('h2', headings[3]), meter, status, info,
                actionButton('Back to companies', () => void load()));
            async function poll() {
                if (!wizard.isConnected) return;
                try {
                    const state = await request(endpoint + '/' + encodeURIComponent(id));
                    if (!wizard.isConnected) return;
                    meter.value = state.percent;
                    status.textContent = state.status + ' · ' + state.percent + '%';
                    const completed = element('ul');
                    for (const operation of state.completed) completed.append(element('li', operation));
                    info.replaceChildren(element('h3', 'Completed operations'), completed);
                    if (state.currentOperation) {
                        const progress = state.schemaStatementsTotal
                            ? ' · ' + state.schemaStatementsProcessed + ' of ' + state.schemaStatementsTotal + ' statements processed'
                            : '';
                        info.append(element('p', state.currentOperation + progress));
                    }
                    if (state.failedOperation) {
                        const administratorFailure = {
                            AdministratorCredentialsRequired: 'The job had no protected administrator password. Start a new company request.',
                            AdministratorCredentialsExpired: 'The protected administrator password expired or could not be opened. Start a new company request.',
                            AdministratorProtectionUnavailable: 'Check the installation password protection settings.',
                            AdministratorGroupConflict: 'The administrator group conflicts with existing records.',
                            AdministratorUserConflict: 'The administrator username or code conflicts with an existing account.',
                            AdministratorMappingConflict: 'The administrator mapping conflicts with an existing assignment.',
                            DefaultDataVerificationFailed: 'The default store, cash customer, ledger or store assignment could not be verified.'
                        };
                        info.append(element('p', 'Failed operation: ' + state.failedOperation),
                            element('p', administratorFailure[state.failure] ??
                                ('Reference: ' + state.failure + '. Have the installation administrator review before retrying.')));
                    }
                    if (state.status === 'Succeeded') info.append(element('p', 'The company is registered and inactive.'));
                    if (state.status === 'Pending' || state.status === 'Running') setTimeout(poll, 1500);
                } catch (error) {
                    notice(error.message, true);
                    info.replaceChildren(actionButton('Retry status check', () => void poll()));
                }
            }
            await poll();
        }
    }
    function companyList(response) {
        companyDefaults = response.connectionDefaults;
        const cards = element('dl');
        cards.className = 'admin-cards company-counts';
        for (const [key, label] of Object.entries({ total: 'Total companies', active: 'Active', inactive: 'Inactive' })) {
            const card = element('div');
            card.className = 'admin-card';
            card.append(element('dt', label), element('dd', response[key]));
            cards.append(card);
        }
        const filtersForm = element('form');
        filtersForm.className = 'admin-filters';
        const search = element('input');
        search.type = 'search';
        search.maxLength = 120;
        search.value = filters.search || '';
        field(filtersForm, 'Company name or code', search);
        const status = element('select');
        for (const [setting, label] of [['', 'All statuses'], ['Active', 'Active'], ['Inactive', 'Inactive']]) {
            const option = element('option', label);
            option.value = setting;
            status.append(option);
        }
        status.value = filters.status || '';
        field(filtersForm, 'Status', status);
        const find = element('button', 'Search');
        find.type = 'submit';
        filtersForm.append(find, actionButton('Refresh', () => void load()));
        filtersForm.addEventListener('submit', event => {
            event.preventDefault();
            filters = { search: search.value, status: status.value };
            page = 1;
            void load();
        });
        const actions = item => {
            const group = element('div');
            group.className = 'company-row-actions';
            const check = actionButton('Test connection', async () => {
                check.disabled = true;
                try { await companyRequest('companies/' + item.id + '/test', {}); }
                finally { check.disabled = false; }
            });
            const change = actionButton(item.status === 'Active' ? 'Deactivate' : 'Activate', async () => {
                if (!window.confirm(item.status === 'Active' ? 'Deactivate this company?' : 'Activate this company?')) return;
                change.disabled = true;
                try { await companyRequest('companies/' + item.id + '/status', { active: item.status !== 'Active' }); }
                finally { change.disabled = false; }
            });
            group.append(actionButton('View details', () => void companyDetailsView(item.id)),
                actionButton('Edit', () => void companyForm(item.id)), actionButton('Migration credentials', () => void migrationCredentials(item.id)), check, change);
            if (item.status === 'Active')
                group.append(actionButton('Download backup', () => void downloadCompanyBackup(item)),
                    actionButton('Download restore archive', () => void downloadCompanyBackup(item, true)),
                    actionButton('Restore data', () => void restoreCompanyData(item)),
                    actionButton('Restore status', () => void inspectCompanyRestore(item)));
            return group;
        };
        const navigation = element('div');
        navigation.className = 'admin-pagination';
        const previous = actionButton('Previous', () => { page--; void load(); });
        const next = actionButton('Next', () => { page++; void load(); });
        previous.disabled = page <= 1;
        next.disabled = !response.hasMore;
        navigation.append(previous, element('span', 'Page ' + page), next);
        const top = element('div');
        top.className = 'company-list-tools';
        const register = actionButton('Register Existing Company', () => void companyForm());
        register.className = 'admin-primary';
        const create = actionButton('Create New Company', async () => {
            try {
                const options = await request('companies/provisioning/options');
                if (options.configuredAccount) await provisioningWizard(null, options);
                else window.location.href = 'create_company.html';
            } catch (error) {
                if (error.code === 'LegacyProvisioningUnavailable') window.location.href = 'create_company.html';
                else notice(error.message, true);
            }
        });
        const latestJob = sessionStorage.getItem('legend_systems_company_provisioning_job');
        top.append(filtersForm, register, create);
        if (latestJob) top.append(actionButton('View provisioning progress', () => void provisioningWizard(latestJob)));
        results.replaceChildren(cards, top, table(response.rows, companyColumns, actions), navigation);
    }
    async function load() {
        const current = ++generation;
        results.replaceChildren(element('p', 'Loading…'));
        byId('view-title').textContent = titles[view];
        byId('admin-feedback').hidden = true;
        try {
            if (view === 'dashboard') {
                const response = await request('dashboard');
                if (current !== generation) return;
                const cards = element('dl');
                cards.className = 'admin-cards';
                for (const [key, title] of Object.entries({
                    total: 'Registered users', verified: 'Verified', unverified: 'Unverified',
                    pending: 'Pending approvals', active: 'Active', suspended: 'Suspended', rejected: 'Rejected',
                    companies: 'Companies', sessions: 'Active sessions'
                })) {
                    const card = element('div');
                    card.className = 'admin-card';
                    card.append(element('dt', title), element('dd', response.totals[key]));
                    cards.append(card);
                }
                results.replaceChildren(cards, element('h2', 'Recent registrations'),
                    table(response.recent, { firstName: 'First name', lastName: 'Last name', email: 'Email', status: 'Status', registeredAt: 'Registered' }),
                    element('h2', 'Recent administration activity'), table(response.activity.data, columns.audit));
                return;
            }
            if (view === 'otp') {
                const response = await request('otp-settings');
                if (current === generation) {
                    if (response.production) {
                        otpSettings(response.policy, true);
                        results.prepend(
                            element('p', response.emailOtpEnabled
                                ? 'Email OTP is enabled for individually authorized accounts.'
                                : 'Email OTP is disabled. An authenticator is required.'),
                            element('p', 'Authenticator and recovery codes remain supported. MFA is required.'));
                    } else otpSettings(response);
                }
                return;
            }
            if (view === 'email') {
                const response = await request('email-settings');
                if (current === generation) emailSettings(response);
                return;
            }
            const query = new URLSearchParams({ page });
            for (const [name, setting] of Object.entries(filters)) if (setting) query.set(name, setting);
            if (view === 'modules' && account.owner) { await window.BackOfficeLicensing.renderModules(results, request, notice); return; }
            if (view === 'packages' && account.owner) {
                await window.BackOfficeLicensing.renderPackages(results, request, notice);
                return;
            }
            if (view === 'licences' && account.owner) {
                await window.BackOfficeLicensing.render(results, request, notice);
                return;
            }
            if (view === 'companies' && account.owner) {
                const response = await request('companies?' + query);
                if (current === generation) companyList(response);
                return;
            }
            const response = await request('directory/' + view + '?' + query);
            if (current !== generation) return;
            const actions = ['users', 'pending', 'admins'].includes(view) ? userActions : view === 'sessions'
                ? item => item.status === 'Active' ? actionButton('Revoke', () => void command(item.userId, 'revoke', item.id)) : null
                : null;
            const navigation = element('div');
            navigation.className = 'admin-pagination';
            const previous = actionButton('Previous', () => { page--; void load(); });
            const next = actionButton('Next', () => { page++; void load(); });
            previous.disabled = page <= 1;
            next.disabled = !response.hasMore;
            navigation.append(previous, element('span', 'Page ' + page), next);
            results.replaceChildren(filterForm(), table(response.data, columns[view], actions), navigation);
            if (view === 'admins' && account.owner) {
                const toolbar = element('div');
                toolbar.className = 'admin-pagination';
                toolbar.append(element('span', 'Grant access to an existing active, verified central user.'),
                    actionButton('Add Platform Administrator', () => byId('admin-nav').querySelector('[data-view="users"]')?.click()));
                results.prepend(toolbar);
            }
        } catch (error) {
            if (current !== generation) return;
            if (error.status === 401) location.replace('central-admin-login.html');
            else { results.replaceChildren(); notice(error.message, true); }
        }
    }
    byId('admin-nav').addEventListener('click', event => {
        if (!event.target.dataset.view) return;
        byId('admin-nav').querySelector('[aria-current]')?.removeAttribute('aria-current');
        event.target.setAttribute('aria-current', 'page');
        view = event.target.dataset.view;
        page = 1;
        filters = {};
        void load();
    });
    byId('toggle-theme').addEventListener('click', () => window.BackOfficeTheme.toggle());
    byId('admin-change-password').addEventListener('click', async () => {
        const dialog = byId('admin-dialog');
        const fields = element('div');
        fields.className = 'password-fields';
        for (const [name, label] of Object.entries({
            currentPassword: 'Current password',
            password: 'New password', confirmPassword: 'Confirm password'
        })) {
            const input = element('input');
            input.type = 'password';
            input.name = name;
            input.required = true;
            input.maxLength = 128;
            input.autocomplete = name === 'currentPassword' ? 'current-password' : 'new-password';
            field(fields, label, input);
        }
        byId('dialog-title').textContent = 'Change platform password';
        byId('dialog-body').replaceChildren(element('p', 'Use a recent authenticator sign-in. This will sign out all your sessions.'), fields);
        byId('dialog-confirm').hidden = false;
        dialog.querySelector('[value=cancel]').formNoValidate = true;
        dialog.returnValue = 'cancel';
        dialog.showModal();
        await new Promise(resolve => dialog.addEventListener('close', resolve, { once: true }));
        let data;
        if (dialog.returnValue === 'confirm')
            data = Object.fromEntries(new FormData(byId('admin-dialog-form')));
        fields.remove();
        if (!data) return;
        try {
            if (data.password !== data.confirmPassword) throw new Error('The passwords do not match.');
            await request('change-password', data);
            sessionStorage.setItem('legend_systems_platform_password_changed', 'true');
            location.replace('central-admin-login.html');
        } catch (error) { notice(error.message, true); }
    });
    byId('admin-logout').addEventListener('click', async () => {
        try { await request('logout', {}); location.replace('central-admin-login.html'); }
        catch (error) { notice(error.message, true); }
    });
    request('me').then(result => {
        account = result;
        byId('admin-name').textContent = account.name;
        byId('admin-role').textContent = account.owner ? 'Platform owner' : 'Platform administrator';
        byId('owner-nav').hidden = !account.owner;
        byId('licences-nav').hidden = !account.owner;
        byId('packages-nav').hidden = !account.owner;
        byId('modules-nav').hidden = !account.owner;
        byId('admin-settings-nav').hidden = !account.owner;
        byId('admin-loading').hidden = true;
        shell.hidden = false;
        void load();
    }).catch(error => {
        if (error.status === 401 || error.status === 403) location.replace('central-admin-login.html');
        else byId('admin-loading').textContent = error.message;
    });
})();
