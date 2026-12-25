(function () {
    'use strict';
    const feedback = document.getElementById('feedback');
    const login = document.getElementById('central-login');
    const forgot = document.getElementById('central-forgot');
    const reset = document.getElementById('central-reset');
    const logout = document.getElementById('central-logout');
    const rememberKey = 'legend_systems_central_remember_email';
    const recoveryKey = 'legend_systems_central_recovery_email';

    function show(message, failed = false) {
        feedback.textContent = message;
        feedback.dataset.error = String(failed);
        feedback.hidden = false;
    }

    async function request(route, data, method = 'POST') {
        const url = new URL(window.apiUrl('api/central-auth/' + route));
        if (url.protocol !== 'https:') throw new Error('Central Web sign-in requires an HTTPS API.');
        const headers = { Accept: 'application/json', 'X-BackOffice-Central': '1' };
        if (method === 'POST') headers['Content-Type'] = 'application/json';
        let response;
        try {
            response = await fetch(url, {
                method, headers, credentials: 'include',
                redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(15000),
                body: method === 'POST' ? JSON.stringify(data || {}) : undefined
            });
        } catch {
            throw new Error('Could not contact Legend Systems. Check your connection and try again.');
        }
        const result = response.status === 204 ? {} : await response.json().catch(() => ({}));
        if (!response.ok) {
            const error = new Error(response.status === 429 ? 'Too many requests. Please wait and try again.' :
                result.message || 'The request could not be completed.');
            error.http = response.status;
            error.status = result.status;
            throw error;
        }
        return result;
    }

    function handle(form, label, operation) {
        if (!form) return;
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const button = form.querySelector('[type=submit]');
            if (button.disabled) return;
            const labelBefore = button.textContent;
            button.disabled = true;
            button.textContent = label;
            feedback.hidden = true;
            try { await operation(Object.fromEntries(new FormData(form))); }
            catch (error) { show(error.message, true); }
            finally {
                button.disabled = false;
                button.textContent = labelBefore;
            }
        });
    }

    document.querySelector('[data-show-password]')?.addEventListener('change', event => {
        document.querySelectorAll('input[name=password], input[name=confirmPassword]')
            .forEach(input => { input.type = event.target.checked ? 'text' : 'password'; });
    });

    if (login) {
        const remembered = localStorage.getItem(rememberKey);
        const remember = document.getElementById('remember-email');
        remember.checked = Boolean(remembered);
        login.elements.email.value = remembered || '';
        if (sessionStorage.getItem('legend_systems_central_pending_approval') === 'true') {
            sessionStorage.removeItem('legend_systems_central_pending_approval');
            show('Email verified. Your account is awaiting management approval.');
        } else if (sessionStorage.getItem('legend_systems_central_password_changed') === 'true') {
            sessionStorage.removeItem('legend_systems_central_password_changed');
            show('Password changed. Sign in with your new password.');
        }
        const verificationLink = document.getElementById('verification-link');
        handle(login, 'Signing in…', async data => {
            verificationLink.hidden = true;
            try {
                const result = await request('login', data);
                if (result.status !== 'Success') throw new Error('The sign-in response was unexpected.');
                if (remember.checked) localStorage.setItem(rememberKey, data.email.trim());
                else localStorage.removeItem(rememberKey);
                window.BackOfficeWorkspace?.clear();
                window.location.replace('central-account.html');
            }
            catch (error) {
                if (error.status === 'VerificationRequired') {
                    sessionStorage.setItem('legend_systems_central_pending_email', data.email.trim());
                    verificationLink.hidden = false;
                }
                throw error;
            } finally { login.elements.password.value = ''; }

        });
    }

    handle(forgot, 'Requesting code…', async data => {
        const result = await request('forgot-password', data);
        sessionStorage.setItem(recoveryKey, data.email.trim());
        show(result.message);
    });
    if (reset) {
        reset.elements.email.value = sessionStorage.getItem(recoveryKey) || '';
        handle(reset, 'Resetting password…', async data => {
            if (data.password !== data.confirmPassword) throw new Error('The passwords do not match.');
            data.code = data.code.trim();
            await request('reset-password', data);
            sessionStorage.removeItem(recoveryKey);
            sessionStorage.setItem('legend_systems_central_password_changed', 'true');
            window.location.replace('central-login.html');
        });
    }

    async function profile() {
        try { return await request('me', undefined, 'GET'); }
        catch (error) { if (error.http !== 401) throw error; }
        const refresh = async () => {
            // Another tab may already have rotated the shared cookie.
            try { return await request('me', undefined, 'GET'); }
            catch (error) { if (error.http !== 401) throw error; }
            await request('refresh');
            return request('me', undefined, 'GET');
        };
        return navigator.locks ? navigator.locks.request('backoffice-central-refresh', refresh) : refresh();
    }

    if (logout) {
        const status = document.getElementById('account-status');
        handle(logout, 'Signing out…', async () => {
            await request('logout');
            window.BackOfficeWorkspace?.clear();
            window.location.replace('central-login.html');
        });
        handle(document.getElementById('central-change-password'), 'Changing password…', async data => {
            if (data.password !== data.confirmPassword) throw new Error('The passwords do not match.');
            await request('change-password', data);
            sessionStorage.setItem('legend_systems_central_password_changed', 'true');
            window.location.replace('central-login.html');
        });
        profile().then(account => {
            const name = [account.firstName, account.lastName].filter(Boolean).join(' ');
            status.textContent = `Signed in as ${name}.`;
            void window.BackOfficeWorkspace?.choose();
            logout.hidden = false;
            document.getElementById('central-password-panel').hidden = false;
        }).catch(error => {
            status.textContent = error.http === 401 ? 'Your session expired. Sign in again.' : error.message;
            document.getElementById('return-to-login').hidden = false;
        });
    }
})();
