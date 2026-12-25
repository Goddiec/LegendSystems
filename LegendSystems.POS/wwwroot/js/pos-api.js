(function () {
    'use strict';

    const defaultUrl = 'https://localhost:7361';
    const connectionKey = 'legend_systems_pos_api';
    const setupErrorKey = 'pos_startup_error';

    function connection(settings = {}) {
        const companyDatabase = String(settings.companyDatabase || '').trim();
        if (!/^[A-Za-z0-9_]{1,64}$/.test(companyDatabase)) {
            throw new Error('Enter a company database name using letters, numbers or underscores.');
        }

        const base = new URL(String(settings.apiUrl || defaultUrl).trim());
        if (!['http:', 'https:'].includes(base.protocol) || base.username || base.password || base.search || base.hash) {
            throw new Error('Enter an HTTP or HTTPS API base URL without credentials, a query or a fragment.');
        }
        const seconds = Number(settings.timeout) || 8;
        return {
            companyDatabase,
            apiUrl: base.href.replace(/\/+$/, ''),
            timeoutMs: Math.min(60, Math.max(3, seconds)) * 1000
        };
    }

    async function request(config, path, options = {}) {
        const response = await fetch(config.apiUrl + path, {
            ...options,
            headers: {
                ...options.headers,
                Accept: 'application/json',
                'X-Company': config.companyDatabase
            },
            cache: 'no-store',
            redirect: 'error',
            signal: AbortSignal.timeout(config.timeoutMs)
        });
        const result = await response.json().catch(() => null);
        return { response, result };
    }

    async function checkCompany(config) {
        const { response, result } = await request(config, '/api/pos/auth/test-company-connection');
        if (!response.ok || result?.success !== true || String(result.database || "").toLowerCase() !== config.companyDatabase.toLowerCase()) {
            throw new Error(result?.message || `The API could not verify the selected company (HTTP ${response.status}).`);
        }
        return result;
    }

    function clearSession() {
        for (const key of ['legend_systems_pos_token','legend_systems_pos_user','legend_systems_pos_permissions','legend_systems_pos_company','legend_systems_pos_store','legend_systems_pos_till','legend_systems_pos_api','legend_systems_pos_binding','legend_systems_pos_username','access_token','accessToken','jwtToken','token','jwt','authToken','posToken','legend_systems_pos_auth','auth','user','loginData','currentUser']) {
            sessionStorage.removeItem(key);
            localStorage.removeItem(key);
        }
    }
    function terminal(settings) {
        const config = connection(settings);
        const storeNumber = String(settings.storeNumber || '').trim();
        const tillNumber = String(settings.tillNumber || '').trim();
        if (!storeNumber || !tillNumber) throw new Error('Configure the store and till numbers in Till Settings.');
        return {...config, storeNumber, tillNumber};
    }
    function binding(config) {
        return JSON.stringify(["pos-v2", config.apiUrl, config.companyDatabase, config.storeNumber, config.tillNumber]);
    }
    function sessionMatches(config) {
        return !!sessionStorage.getItem('legend_systems_pos_token') &&
            sessionStorage.getItem('legend_systems_pos_binding') === binding(config) &&
            sessionStorage.getItem('legend_systems_pos_company') === config.companyDatabase &&
            sessionStorage.getItem('legend_systems_pos_store') === config.storeNumber &&
            sessionStorage.getItem('legend_systems_pos_till') === config.tillNumber &&
            sessionStorage.getItem(connectionKey) === config.apiUrl;
    }
    function openSettings(message) {
        clearSession();
        sessionStorage.setItem(setupErrorKey, message);
        window.location.replace('till_settings.html');
    }

    function takeSetupError() {
        const message = sessionStorage.getItem(setupErrorKey);
        sessionStorage.removeItem(setupErrorKey);
        return message;
    }

    window.POSApi = {
        connection, terminal, binding, sessionMatches, clearSession, request, checkCompany, openSettings, takeSetupError, defaultUrl,
        rememberBaseUrl(config) { sessionStorage.setItem(connectionKey, config.apiUrl); },
        get baseUrl() { return sessionStorage.getItem(connectionKey) || defaultUrl; }
    };
})();
