(() => {
    const header = document.querySelector(".header, .heading, .card-heading");
    const cancel = document.querySelector("button.cancel, #cancelButton, #cancel");
    if (header && cancel && !header.querySelector(".close, .close-dialog, .close-button, [aria-label='Close']")) {
        const close = document.createElement("button");
        close.type = "button";
        close.className = "report-selector-close";
        close.textContent = "×";
        close.setAttribute("aria-label", "Close");
        close.addEventListener("click", () => cancel.click());
        header.append(close);
    }
    if (window.parent === window) return;
    let previousHeight = 0;
    let pending = false;
    function measure() {
        pending = false;
        const height = Math.ceil(document.body.getBoundingClientRect().height);
        if (!height || height === previousHeight) return;
        previousHeight = height;
        window.parent.postMessage({
            type: "BACKOFFICE_REPORT_SELECTOR_SIZE",
            path: location.pathname,
            width: document.documentElement.dataset.reportSelector || "standard",
            height
        }, location.origin);
    }
    function schedule() {
        if (pending) return;
        pending = true;
        requestAnimationFrame(measure);
    }
    new ResizeObserver(schedule).observe(document.body);
    schedule();
})();
