(function () {
    "use strict";

    const state = {
        lines: [],
        selectedIndex: -1
    };

    const byId = id => document.getElementById(id);

    function escapeHtml(value) {
        return String(value ?? "").replace(/[&<>"']/g, character => ({
            "&": "&amp;",
            "<": "&lt;",
            ">": "&gt;",
            '"': "&quot;",
            "'": "&#39;"
        }[character]));
    }

    function setSelectionStatus(message) {
        const status = byId("referralSelectionStatus");
        if (status) status.textContent = message;
    }

    function render() {
        const tbody = byId("referralRows");
        if (!tbody) return;

        if (state.lines.length === 0) {
            tbody.innerHTML = '<tr class="referral-empty-row"><td colspan="3">No referral items added.</td></tr>';
            state.selectedIndex = -1;
            setSelectionStatus("No referral line selected");
            return;
        }

        tbody.innerHTML = state.lines.map((line, index) => `
            <tr data-referral-index="${index}" class="${index === state.selectedIndex ? "referral-selected" : ""}">
                <td>${escapeHtml(line.itemCode)}</td>
                <td>${escapeHtml(line.description)}</td>
                <td style="text-align:center">
                    <button type="button" class="referral-row-delete" data-referral-delete="${index}" title="Delete line" aria-label="Delete line">×</button>
                </td>
            </tr>
        `).join("");

        setSelectionStatus(
            state.selectedIndex >= 0
                ? `Line ${state.selectedIndex + 1} selected`
                : `${state.lines.length} referral ${state.lines.length === 1 ? "line" : "lines"}`
        );
    }

    function addLine() {
        const codeInput = byId("referralItemCode");
        const descriptionInput = byId("referralDescription");
        const itemCode = codeInput?.value.trim() || "";
        const description = descriptionInput?.value.trim() || "";

        if (!itemCode) {
            codeInput?.focus();
            setSelectionStatus("Enter an item code before adding a line");
            return;
        }

        if (state.lines.some(line => line.itemCode.toLowerCase() === itemCode.toLowerCase())) {
            setSelectionStatus("This item code is already in the referral list");
            codeInput?.focus();
            return;
        }

        state.lines.push({ itemCode, description });
        state.selectedIndex = state.lines.length - 1;
        render();

        if (codeInput) codeInput.value = "";
        if (descriptionInput) descriptionInput.value = "";
        codeInput?.focus();

        // Local preparation only. API persistence will be added when endpoints are supplied.
        document.dispatchEvent(new CustomEvent("productReferralLinesChanged", {
            detail: { lines: state.lines.map(line => ({ ...line })) }
        }));
    }

    function deleteLine(index = state.selectedIndex) {
        if (index < 0 || index >= state.lines.length) {
            setSelectionStatus("Select a referral line to delete");
            return;
        }

        state.lines.splice(index, 1);
        if (state.lines.length === 0) {
            state.selectedIndex = -1;
        } else if (index >= state.lines.length) {
            state.selectedIndex = state.lines.length - 1;
        } else {
            state.selectedIndex = index;
        }

        render();

        document.dispatchEvent(new CustomEvent("productReferralLinesChanged", {
            detail: { lines: state.lines.map(line => ({ ...line })) }
        }));
    }

    function initialise() {
        byId("addReferralLine")?.addEventListener("click", addLine);
        byId("deleteReferralLine")?.addEventListener("click", () => deleteLine());

        document.addEventListener("click", event => {
            const addProductButton = event.target.closest('[data-action="add"]');
            if (!addProductButton) return;

            // The main Product Add action clears the form; keep this local grid in sync.
            state.lines = [];
            state.selectedIndex = -1;
            render();
        });

        byId("referralRows")?.addEventListener("click", event => {
            const deleteButton = event.target.closest("[data-referral-delete]");
            if (deleteButton) {
                event.stopPropagation();
                deleteLine(Number(deleteButton.dataset.referralDelete));
                return;
            }

            const row = event.target.closest("tr[data-referral-index]");
            if (!row) return;

            state.selectedIndex = Number(row.dataset.referralIndex);
            render();
        });

        [byId("referralItemCode"), byId("referralDescription")].forEach(input => {
            input?.addEventListener("keydown", event => {
                if (event.key === "Enter") {
                    event.preventDefault();
                    addLine();
                }
            });
        });

        // Keep the referral grid local and empty when navigating to another product.
        document.addEventListener("productLoaded", () => {
            state.lines = [];
            state.selectedIndex = -1;
            render();
            if (byId("referralMainItem")) byId("referralMainItem").checked = false;
            if (byId("referralItemCode")) byId("referralItemCode").value = "";
            if (byId("referralDescription")) byId("referralDescription").value = "";
        });

        render();
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initialise, { once: true });
    } else {
        initialise();
    }

    // Expose a small local interface for the later API integration.
    window.BackOfficeProductReferrals = {
        getLines: () => state.lines.map(line => ({ ...line })),
        setLines: lines => {
            state.lines = Array.isArray(lines)
                ? lines.map(line => ({
                    itemCode: String(line.itemCode ?? line.item_code ?? ""),
                    description: String(line.description ?? line.Description ?? "")
                }))
                : [];
            state.selectedIndex = -1;
            render();
        },
        clear: () => {
            state.lines = [];
            state.selectedIndex = -1;
            render();
        }
    };
})();