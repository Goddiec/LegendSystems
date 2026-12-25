/* BackOffice ERP global appearance preference.
   Stored per browser so every ERP page on this origin uses the same mode. */
(function (window, document) {
    'use strict';

    const STORAGE_KEY = 'legend_systems_theme';
    const DEFAULT_MODE = 'dark';

    let activeMode = DEFAULT_MODE;

    function normaliseMode(mode) {
        return String(mode || '').toLowerCase() === 'light' ? 'light' : 'dark';
    }

    function readMode() {
        try {
            return normaliseMode(window.localStorage.getItem(STORAGE_KEY) || DEFAULT_MODE);
        } catch (_) {
            return activeMode;
        }
    }

    function applyMode(mode, persist) {
        const selectedMode = normaliseMode(mode);
        activeMode = selectedMode;
        document.documentElement.setAttribute('data-theme', selectedMode);
        document.documentElement.style.colorScheme = selectedMode;

        if (persist !== false) {
            try {
                window.localStorage.setItem(STORAGE_KEY, selectedMode);
            } catch (_) {
                // The selected mode still applies for this page if storage is unavailable.
            }
        }

        syncControls(selectedMode);
        try {
            window.dispatchEvent(new CustomEvent('backoffice:themechange', {
                detail: { mode: selectedMode }
            }));
        } catch (_) { /* Older embedded browser compatibility. */ }

        return selectedMode;
    }

    function syncControls(mode) {
        const toggle = document.getElementById('erpLightModeToggle');
        const label = document.getElementById('erpThemeModeLabel');
        if (toggle) toggle.checked = mode === 'light';
        if (label) label.textContent = mode === 'light' ? 'White mode is active' : 'Dark mode is active';
    }

    // Apply before the page body is parsed to avoid a flash of the wrong theme.
    applyMode(readMode(), false);

    window.BackOfficeTheme = Object.freeze({
        getMode: function () { return activeMode; },
        setMode: function (mode) { return applyMode(mode, true); },
        setLightMode: function (enabled) { return applyMode(enabled ? 'light' : 'dark', true); },
        toggle: function () { return applyMode(activeMode === 'dark' ? 'light' : 'dark', true); }
    });

    document.addEventListener('DOMContentLoaded', function () {
        syncControls(activeMode);
        const toggle = document.getElementById('erpLightModeToggle');
        if (toggle && !toggle.dataset.erpThemeBound) {
            toggle.dataset.erpThemeBound = 'true';
            toggle.addEventListener('change', function () {
                applyMode(toggle.checked ? 'light' : 'dark', true);
            });
        }
    });

    // Keep separately opened ERP tabs/windows in sync when the preference changes.
    window.addEventListener('storage', function (event) {
        if (event.storageArea === window.localStorage && (event.key === STORAGE_KEY || event.key === null)) {
            applyMode(readMode(), false);
        }
    });
    window.addEventListener('pageshow', function (event) {
        if (event.persisted) applyMode(readMode(), false);
    });
})(window, document);
