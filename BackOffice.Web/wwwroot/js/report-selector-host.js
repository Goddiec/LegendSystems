(() => {
    const sizes = new Set(["small", "standard", "financial", "large", "extra-large"]);
    function configure(frame) {
        if (!(frame instanceof HTMLIFrameElement)) return null;
        const dialog = frame.closest("dialog");
        if (!dialog) return null;
        const url = new URL(frame.getAttribute("src") || "about:blank", location.href);
        if (url.origin !== location.origin || !url.pathname.startsWith("/reportSelect/")) {
            delete dialog.dataset.reportSelectorHost;
            dialog.style.removeProperty("--erp-selector-width");
            dialog.style.removeProperty("--erp-selector-height");
            return null;
        }
        dialog.dataset.reportSelectorHost = "";
        dialog.classList.add("erp-modal");
        return { dialog, url };
    }
    const observer = new MutationObserver(records => {
        for (const record of records) configure(record.target);
    });
    observer.observe(document.body, { attributes: true, attributeFilter: ["src"], subtree: true });
    document.querySelectorAll("dialog iframe").forEach(configure);
    window.addEventListener("message", ({ origin, source, data }) => {
        if (origin !== location.origin || data?.type !== "BACKOFFICE_REPORT_SELECTOR_SIZE" ||
            !Number.isFinite(data.height) || data.height <= 0 || !sizes.has(data.width)) return;
        for (const frame of document.querySelectorAll("dialog iframe")) {
            if (frame.contentWindow !== source) continue;
            const host = configure(frame);
            if (!host || host.url.pathname !== data.path) return;
            host.dialog.style.setProperty("--erp-selector-width", `var(--erp-selector-${data.width})`);
            host.dialog.style.setProperty("--erp-selector-height", `${Math.ceil(data.height)}px`);
            return;
        }
    });
})();
