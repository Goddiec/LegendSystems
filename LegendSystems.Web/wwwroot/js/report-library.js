(() => {
    "use strict";

    const state = document.getElementById("libraryState");
    const grid = document.getElementById("reportGrid");
    const search = document.getElementById("reportSearch");
    const close = document.getElementById("closeLibrary");
    let reports = [];

    function setState(message, isError) {
        state.hidden = false;
        state.textContent = message;
        state.classList.toggle("error", !!isError);
    }

    function closeLibrary() {
        try {
            if (window.parent && window.parent !== window) {
                window.parent.history.back();
                return;
            }
        } catch (_) { }
        window.location.href = "index.html";
    }

    function render(items) {
        grid.replaceChildren();

        if (!items.length) {
            setState(reports.length
                ? "No reports match your search."
                : "No report layouts have been published yet. Create a report in LegendSystems.Reports.Design, save its REPX layout, and build the project to publish it.", false);
            return;
        }

        state.hidden = true;

        items.forEach(report => {
            const card = document.createElement("article");
            card.className = "report-card";

            const title = document.createElement("h2");
            title.textContent = report.name || report.id;

            const description = document.createElement("p");
            description.textContent = "Report layout published from LegendSystems.Reports.Design.";

            const button = document.createElement("button");
            button.type = "button";
            button.className = "open-report";
            button.textContent = "Open report";
            button.addEventListener("click", () => {
                window.location.href = "reports.html?report=" + encodeURIComponent(report.id);
            });

            card.append(title, description, button);
            grid.appendChild(card);
        });
    }

    async function loadReports() {
        if (!window.apiUrl || !window.getApiHeaders) {
            setState("The BackOffice API configuration did not load. Check js/api-config.js.", true);
            return;
        }

        let headers;
        try {
            headers = window.getApiHeaders();
        } catch (error) {
            setState(error.message || "Your BackOffice session is unavailable. Sign in again.", true);
            return;
        }

        try {
            const response = await window.backOfficeFetch(window.apiUrl("api/reports/catalog"), {
                method: "GET",
                headers,
                cache: "no-store"
            });

            const payload = await response.json().catch(() => null);

            if (!response.ok) {
                throw new Error(
                    payload && payload.message
                        ? payload.message
                        : "The API could not load the report catalogue (HTTP " + response.status + ")."
                );
            }

            reports = payload && Array.isArray(payload.data) ? payload.data : [];
            render(reports);
        } catch (error) {
            setState(error.message || "Could not load the report catalogue.", true);
            console.error("[REPORT LIBRARY]", error);
        }
    }

    if (close) close.addEventListener("click", closeLibrary);
    if (search) {
        search.addEventListener("input", () => {
            const term = search.value.trim().toLowerCase();
            render(reports.filter(item =>
                String(item.name || item.id).toLowerCase().includes(term)));
        });
    }

    loadReports();
})();
