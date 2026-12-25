(function () {
    'use strict';
    const emailKey = 'legend_systems_central_pending_email';
    const cooldownKey = 'legend_systems_central_resend_after';
    const noticeKey = 'legend_systems_central_pending_approval';
    const notice = document.getElementById('central-approval-notice');
    if (notice) {
        notice.hidden = sessionStorage.getItem(noticeKey) !== 'true';
        sessionStorage.removeItem(noticeKey);
    }

    const registration = document.getElementById('registration');
    const verification = document.getElementById('verification');
    if (!registration && !verification) return;

    const feedback = document.getElementById('feedback');
    function report(message, error = false) {
        feedback.textContent = message;
        feedback.dataset.error = String(error);
        feedback.hidden = false;
    }

    async function post(action, data) {
        const url = new URL(window.apiUrl('api/central-auth/' + action));
        if (url.protocol !== 'https:') throw new Error('Web account registration requires an HTTPS API address.');
        let response;
        try {
            response = await fetch(url, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
                credentials: 'omit',
                redirect: 'error',
                signal: AbortSignal.timeout(15000),
                body: JSON.stringify(data)
            });
        } catch {
            throw new Error('Could not contact Legend Systems. Check your connection and try again.');
        }
        const result = await response.json().catch(() => ({}));
        if (response.status === 429) throw new Error('Too many requests. Please wait and try again.');
        if (!response.ok) throw new Error(result.message || 'The request could not be completed.');
        return result;
    }

    let busy = false;
    async function run(button, operation) {
        if (busy) return;
        busy = button.disabled = true;
        feedback.hidden = true;
        try { await operation(); }
        catch (error) { report(error.message, true); }
        finally { busy = button.disabled = false; }
    }

    function beginCooldown() {
        sessionStorage.setItem(cooldownKey, String(Date.now() + 60_000));
    }

    if (registration) {
        document.getElementById('show-password').addEventListener('change', event => {
            const type = event.target.checked ? 'text' : 'password';
            registration.elements.password.type = registration.elements.confirmPassword.type = type;
        });
        registration.addEventListener('submit', event => {
            event.preventDefault();
            const data = Object.fromEntries(new FormData(registration));
            if (data.password !== data.confirmPassword) {
                report('The passwords do not match.', true);
                return;
            }
            void run(event.submitter || registration.querySelector('[type=submit]'), async () => {
                await post('register', data);
                sessionStorage.setItem(emailKey, data.email.trim());
                beginCooldown();
                window.location.replace('verify-email.html');
            });
        });
        return;
    }

    verification.elements.email.value = sessionStorage.getItem(emailKey) || '';
    const resend = document.getElementById('resend');
    function countdown() {
        const seconds = Math.max(0, Math.ceil((Number(sessionStorage.getItem(cooldownKey)) - Date.now()) / 1000));
        resend.disabled = busy || seconds > 0;
        resend.textContent = seconds > 0 ? 'Resend code in ' + seconds + 's' : 'Resend code';
    }
    countdown();
    window.setInterval(countdown, 1000);
    resend.addEventListener('click', async () => {
        if (!verification.elements.email.reportValidity()) return;
        await run(resend, async () => {
            const email = verification.elements.email.value.trim();
            const response = await post('resend-otp', { email });
            sessionStorage.setItem(emailKey, email);
            beginCooldown();
            report(response.message || 'Check your inbox for a new verification code.');
        });
        countdown();
    });
    verification.addEventListener('submit', event => {
        event.preventDefault();
        void run(event.submitter || verification.querySelector('[type=submit]'), async () => {
            await post('verify-email', Object.fromEntries(new FormData(verification)));
            sessionStorage.removeItem(emailKey);
            sessionStorage.removeItem(cooldownKey);
            sessionStorage.setItem(noticeKey, 'true');
            window.location.replace('login.html');
        });
    });
})();
