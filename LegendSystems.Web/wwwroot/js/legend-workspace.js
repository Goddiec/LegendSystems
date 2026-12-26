/* Presentation-only enhancement. Navigation, permissions and auth remain in app.js. */
(() => {
    'use strict';
    const sidebar = document.getElementById('sidebar');
    const toggle = document.getElementById('sidebarToggle');
    const current = document.getElementById('legendBreadcrumbCurrent');
    if (!sidebar || !toggle || !current) return;
    const desktop = window.matchMedia('(min-width: 761px)');
    // Existing app.js toggles mobile-open. Desktop uses that same state to collapse.
    function syncNavigation() {
        const open = sidebar.classList.contains('mobile-open');
        toggle.setAttribute('aria-expanded', String(desktop.matches ? !open : open));
    }
    function syncBreadcrumb() {
        const parts = document.title.split(' | ');
        const page = parts.length > 1 ? parts.slice(1).join(' | ').trim() : '';
        current.textContent = page || 'Overview';
    }
    new MutationObserver(syncNavigation).observe(sidebar, { attributes: true, attributeFilter: ['class'] });
    new MutationObserver(syncBreadcrumb).observe(document.querySelector('title'), { childList: true, characterData: true, subtree: true });
    desktop.addEventListener('change', syncNavigation);
    syncNavigation();
    syncBreadcrumb();
})();
