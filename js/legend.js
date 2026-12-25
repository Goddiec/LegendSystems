(function () {
    const KEY = "legend_systems_theme";
    const root = document.documentElement;

    function preferred() {
        const saved = localStorage.getItem(KEY);
        if (saved === "light" || saved === "dark") return saved;
        return window.matchMedia("(prefers-color-scheme: light)").matches ? "light" : "dark";
    }

    function apply(theme) {
        root.setAttribute("data-theme", theme);
        localStorage.setItem(KEY, theme);
        document.querySelectorAll("[data-theme-label]").forEach(el => {
            el.textContent = theme === "light" ? "Light" : "Dark";
        });
        window.dispatchEvent(new CustomEvent("legend:themechange", { detail: { theme } }));
    }

    apply(preferred());

    document.addEventListener("click", event => {
        const toggle = event.target.closest("[data-theme-toggle]");
        if (toggle) apply(root.getAttribute("data-theme") === "light" ? "dark" : "light");

        const menu = event.target.closest("[data-menu-toggle]");
        if (menu) document.querySelector(".mobile-sheet")?.classList.toggle("open");

        const nav = event.target.closest("[data-nav-toggle]");
        if (nav) document.querySelector(".app-shell")?.classList.toggle("nav-open");

        const collapse = event.target.closest("[data-collapse]");
        if (collapse) document.querySelector(".app-shell")?.classList.toggle("collapsed");

        const company = event.target.closest(".company-option");
        if (company) {
            document.querySelectorAll(".company-option").forEach(el => el.setAttribute("aria-selected", "false"));
            company.setAttribute("aria-selected", "true");
        }
    });

    const otp = document.querySelector("[data-otp]");
    if (otp) {
        const inputs = [...otp.querySelectorAll("input")];
        inputs.forEach((input, index) => {
            input.addEventListener("input", () => {
                input.value = input.value.replace(/\D/g, "").slice(0, 1);
                if (input.value && inputs[index + 1]) inputs[index + 1].focus();
            });
            input.addEventListener("keydown", event => {
                if (event.key === "Backspace" && !input.value && inputs[index - 1]) inputs[index - 1].focus();
            });
        });
        let remaining = 45;
        const countdown = document.querySelector("[data-otp-countdown]");
        const resend = document.querySelector("[data-otp-resend]");
        const tick = () => {
            if (!countdown || !resend) return;
            if (remaining <= 0) {
                countdown.textContent = "You can resend the code now.";
                resend.disabled = false;
                return;
            }
            countdown.textContent = "Resend available in " + remaining + "s";
            resend.disabled = true;
            remaining -= 1;
            setTimeout(tick, 1000);
        };
        tick();
        resend?.addEventListener("click", () => { remaining = 45; tick(); });
    }

    const tooltipHost = document.querySelector("[data-ageing-host]");
    const tooltip = document.querySelector("[data-ageing-tooltip]");
    if (tooltipHost && tooltip) {
        const place = () => {
            const rect = tooltipHost.getBoundingClientRect();
            tooltip.style.left = Math.min(rect.left, window.innerWidth - 300) + "px";
            tooltip.style.top = (rect.bottom + 8) + "px";
        };
        const show = () => { tooltip.hidden = false; place(); };
        const hide = () => { tooltip.hidden = true; };
        tooltipHost.addEventListener("mouseenter", show);
        tooltipHost.addEventListener("mouseleave", hide);
        tooltipHost.addEventListener("focus", show);
        tooltipHost.addEventListener("blur", hide);
        window.addEventListener("scroll", () => { if (!tooltip.hidden) place(); }, true);
        window.addEventListener("legend:themechange", () => { if (!tooltip.hidden) place(); });
    }
})();
