(function (window) {
    'use strict';
    if (window.__backOfficeApiConfigLoaded) return;
    window.__backOfficeApiConfigLoaded = true;

    const DEFAULT_API_URL = 'https://localhost:7261';
    const PRODUCTION_API_URL = 'https://api.iqora.co.za';
    const PRODUCTION_HOSTS = new Set([
        'erp.iqora.co.za', 'admin.iqora.co.za', 'pos.iqora.co.za',
        'app.iqora.co.za', 'demo.iqora.co.za', 'receipts.iqora.co.za'
    ]);
    const COMPANY_DATABASE_KEY = 'backoffice_company_database';
    function workspaceWindow() {
        let host = window;
        while (true) {
            if (host.BackOfficeWorkspace?.enabled) return host;
            if (host.parent === host) return null;
            // Access through a foreign frame must fail before legacy credentials are read.
            host = host.parent;
        }
    }
    if (PRODUCTION_HOSTS.has(window.location.hostname.toLowerCase())) {
        Object.defineProperty(window, 'API_BASE_URL', { value: PRODUCTION_API_URL, writable: false, configurable: false });
    } else {
        let savedUrl = '';
        try {
            savedUrl = window.localStorage.getItem('backoffice_api_url') || '';
        } catch (error) {
            console.warn('[BACKOFFICE] Could not read the saved API URL:', error);
        }
        const configuredUrl = workspaceWindow()?.API_BASE_URL || window.API_BASE_URL || savedUrl || DEFAULT_API_URL;
        window.API_BASE_URL = String(configuredUrl).trim().replace(/\/+$/, '');
    }

    // Build API URLs consistently across all BackOffice pages.
    window.apiUrl = function (endpoint) {
        const path = String(endpoint || '').replace(/^\/+/, '');
        return path ? window.API_BASE_URL + '/' + path : window.API_BASE_URL;
    };

    // The login page stores the selected MySQL database name under this key.
    // Prefer sessionStorage so the active session always takes precedence.
    window.getSelectedCompanyDb = function () {
        const host = workspaceWindow();
        if (host) return host.BackOfficeAuth?.companyDatabase || '';
        try {
            const database =
                window.sessionStorage.getItem(COMPANY_DATABASE_KEY) ||
                window.localStorage.getItem(COMPANY_DATABASE_KEY) ||
                '';

            return String(database).trim();
        } catch (error) {
            console.error('[BACKOFFICE] Could not read the selected company database:', error);
            return '';
        }
    };

    // Call this when a company is selected or switched.
    // The login flow currently supplies the database name as a string.
    window.setSelectedCompany = function (company) {
        let database = '';

        if (typeof company === 'string' || typeof company === 'number') {
            database = String(company).trim();
        } else if (company && typeof company === 'object') {
            database = String(
                company.db_name ||
                company.dbName ||
                company.database ||
                company.databaseName ||
                ''
            ).trim();
        }

        if (!database || !/^[A-Za-z0-9_]+$/.test(database)) {
            console.error('[BACKOFFICE] A valid company database name is required.');
            return false;
        }

        try {
            window.sessionStorage.setItem(COMPANY_DATABASE_KEY, database);
            window.localStorage.setItem(COMPANY_DATABASE_KEY, database);
            window.BackOfficeAuth = window.BackOfficeAuth || {};
            window.BackOfficeAuth.companyDatabase = database;
            return true;
        } catch (error) {
            console.error('[BACKOFFICE] Could not save the selected company database:', error);
            return false;
        }
    };

    window.apiFetch = function (url, options = {}) {
        const central = workspaceWindow()?.BackOfficeWorkspace;
        if (central) return central.request(url, options);
        return window.fetch(url, { ...options, headers: window.getApiHeaders(options.headers) });
    };

    // Shared headers for API calls from the main page and same-origin iframes.
    // Pass extra headers when a request also needs Content-Type or other values.
    window.getApiHeaders = function (extraHeaders = {}) {
        const central = workspaceWindow()?.BackOfficeWorkspace;
        if (central) return central.headers(extraHeaders);
        const auth = window.BackOfficeAuth || {};
        const token = auth.token ||
            window.sessionStorage.getItem('backoffice_token') ||
            window.localStorage.getItem('backoffice_token') ||
            '';
        const companyDatabase = window.getSelectedCompanyDb();

        if (!token) {
            throw new Error('Authentication token not found. Please sign in again.');
        }

        if (!companyDatabase || !/^[A-Za-z0-9_]+$/.test(companyDatabase)) {
            throw new Error('Selected company database not found. Please select a company and sign in again.');
        }

        return {
            Accept: 'application/json',
            ...extraHeaders,
            Authorization: `Bearer ${token}`,
            'X-Company': companyDatabase
        };
    };

    // Compatibility for operational pages while their individual API wrappers are migrated.
    // Tokens are never persisted by this bridge; the workspace owns rotation and cancellation.
    window.getBackOfficeApiHost = function () {
        return workspaceWindow() || window;
    };
    window.getBackOfficeSessionToken = function () {
        const host = workspaceWindow();
        if (host) {
            try { return new Headers(host.BackOfficeWorkspace.headers()).get('Authorization')?.replace(/^Bearer\s+/i, '') || ''; }
            catch { return ''; }
        }
        return window.BackOfficeAuth?.token || window.sessionStorage.getItem('backoffice_token') || window.localStorage.getItem('backoffice_token') || '';
    };
    window.backOfficeFetch = function (input, options = {}) {
        const host = workspaceWindow();
        if (!host) return window.fetch(input, options);
        const raw = input instanceof Request ? input.url : String(input);
        const target = new URL(raw, window.location.href);
        const apiOrigin = new URL(host.API_BASE_URL).origin;
        if (target.pathname.startsWith('/api/')) {
            if (target.origin === window.location.origin && /^\/?api\//.test(raw)) {
                target.protocol = new URL(host.API_BASE_URL).protocol;
                target.host = new URL(host.API_BASE_URL).host;
            }
            if (target.origin !== apiOrigin) throw new Error('Operational API origin does not match the selected workspace.');
            if (/^\/api\/(central-auth|central-admin)(\/|$)/i.test(target.pathname))
                throw new Error('Central account operations must use the central account page.');
            if (input instanceof Request) throw new Error('Use an API URL and explicit request options for operational requests.');
            return host.BackOfficeWorkspace.request(target.href, options);
        }
        // Do not send operational credentials to non-API resources.
        const headers = new Headers(options.headers || (input instanceof Request ? input.headers : undefined));
        if (headers.has('Authorization') || headers.has('X-Company')) {
            throw new Error('Authenticated request is outside the operational API.');
        }
        return window.fetch(input, options);
    };
})(window);
