const passwordInput = document.getElementById('password');
const togglePassword = document.getElementById('togglePassword');
const loginForm = document.getElementById('loginForm');
const loginMessage = document.getElementById('loginMessage');
const loginButton = loginForm.querySelector('.login-button');
let config;

async function initializeLogin() {
    try {
        const saved = await window.POSSettingsStorage.load();
        window.POSApi.clearSession();
        const candidate = window.POSApi.terminal(saved);
        await window.POSApi.checkCompany(candidate);
        window.POSApi.rememberBaseUrl(candidate);
        config = candidate;
        document.getElementById('startupStatus').hidden = true;
        loginForm.hidden = false;
        passwordInput.focus();
    } catch (error) {
        window.POSApi.openSettings(error.message || 'Unable to verify the saved till connection.');
    }
}

function showMessage(message, type = 'error') {
    loginMessage.textContent = message;
    loginMessage.className = `message ${type}`;
}

function setLoading(isLoading) {
    loginButton.disabled = isLoading;
    loginButton.querySelector('span:first-child').textContent = isLoading ? 'Signing In...' : 'Sign In';
    loginButton.querySelector('span:last-child').textContent = isLoading ? '' : '→';
}

togglePassword.addEventListener('click', () => {
    const showing = passwordInput.type === 'text';
    passwordInput.type = showing ? 'password' : 'text';
    togglePassword.textContent = showing ? 'Show' : 'Hide';
    togglePassword.setAttribute('aria-label', showing ? 'Show password' : 'Hide password');
});


loginForm.addEventListener('submit', async event => {
    event.preventDefault();
    if (!config || loginButton.disabled) return;

    const password = passwordInput.value;
    if (!password) {
        showMessage('Please enter your password.');
        return;
    }

    setLoading(true);
    showMessage('');
    sessionStorage.removeItem('legend_systems_pos_permissions');
    sessionStorage.removeItem('legend_systems_pos_user');
    sessionStorage.removeItem('legend_systems_pos_token');

    try {
        const latest = window.POSApi.terminal(await window.POSSettingsStorage.load());
        if (window.POSApi.binding(latest) !== window.POSApi.binding(config)) {
            window.location.replace('login.html');
            return;
        }
        let reply;
        try {
            reply = await window.POSApi.request(config, '/api/pos/auth/login', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ Password: password, StoreNumber: config.storeNumber, TillNumber: config.tillNumber })
            });
        } catch {
            window.POSApi.openSettings('The POS could not reach the API. Check the till connection and save the settings again.');
            return;
        }

        const { response, result } = reply;
        if (!response.ok || result?.success !== true) {
            if (response.status === 400 || response.status >= 500) {
                try {
                    await window.POSApi.checkCompany(config);
                } catch (error) {
                    window.POSApi.openSettings(error.message);
                    return;
                }
            }
            showMessage(result?.message || (
                response.status === 401 ? 'Invalid ERP password.' :
                    response.status === 403 ? 'Your account is blocked or access is denied.' :
                        `Login failed (HTTP ${response.status}).`
            ));
            return;
        }

        const token = result.token || result.Token || result.accessToken || result.access_token || result.jwt;
        if (!token) {
            showMessage('The API did not return an authentication token.');
            return;
        }

        sessionStorage.setItem('legend_systems_pos_store', config.storeNumber);
        sessionStorage.setItem('legend_systems_pos_till', config.tillNumber);
        sessionStorage.setItem('legend_systems_pos_company', config.companyDatabase);
        sessionStorage.setItem('legend_systems_pos_binding', window.POSApi.binding(config));
        sessionStorage.setItem('legend_systems_pos_token', token);
        sessionStorage.setItem('legend_systems_pos_user', JSON.stringify(result.user || result.User || {}));
        sessionStorage.setItem('legend_systems_pos_permissions', JSON.stringify(result.permissions || result.Permissions || {}));

        window.location.replace('index.html');
    } catch (error) {
        showMessage(error.message || "Unable to load terminal settings.");
    } finally {
        setLoading(false);
    }
});

document.getElementById('forgotPassword').addEventListener('click', event => {
    event.preventDefault();
    showMessage('Please contact your system administrator to reset your password.', 'info');
});

void initializeLogin();
