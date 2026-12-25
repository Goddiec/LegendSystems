(() => {
    'use strict';
    const key = 'legend_systems_pos_theme';
    const apply = theme => {
        const dark = theme !== 'light';
        document.documentElement.dataset.posTheme = dark ? 'dark' : 'light';
        document.body?.classList.toggle('light', !dark);
        document.body?.classList.toggle('dark', dark);
        const toggle = document.getElementById('darkModeToggle') || document.getElementById('darkMode');
        if (toggle) toggle.checked = dark;
    };
    const read = () => {
        try { return localStorage.getItem(key); }
        catch { return 'dark'; }
    };
    apply(read());
    document.addEventListener('DOMContentLoaded', () => apply(read()), { once: true });
    window.addEventListener('storage', event => {
        if (event.key === key || event.key === null) apply(read());
    });
    window.PosTheme = Object.freeze({
        setDark(dark) {
            const theme = dark ? 'dark' : 'light';
            apply(theme);
            try { localStorage.setItem(key, theme); } catch { /* The current screen still updates. */ }
        }
    });
})();
