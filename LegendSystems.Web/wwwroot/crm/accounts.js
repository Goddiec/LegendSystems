const $ = (selector, root = document) => root.querySelector(selector);

function showToast(message) {
    const toast = $("#toast");
    $("#toastText").textContent = message;
    toast.classList.add("show");
    clearTimeout(showToast.timer);
    showToast.timer = setTimeout(() => toast.classList.remove("show"), 2600);
}
function openAccountModal() { $("#accountModal").classList.add("open"); }
function closeAccountModal() { $("#accountModal").classList.remove("open"); }

$("#addAccountBtn").addEventListener("click", openAccountModal);
$("#closeAccountModal").addEventListener("click", closeAccountModal);
$("#cancelAccountModal").addEventListener("click", closeAccountModal);
$("#accountModal").addEventListener("click", event => {
    if (event.target === $("#accountModal")) closeAccountModal();
});

function applyAccountFilters() {
    const query = $("#accountSearch").value.trim().toLowerCase();
    const status = $("#statusFilter").value;
    const store = $("#storeFilter").value;
    const owner = $("#ownerFilter").value;
    const type = $("#typeFilter").value;
    let visible = 0;
    document.querySelectorAll("#accountsTableBody tr").forEach(row => {
        const matches = row.innerText.toLowerCase().includes(query)
            && (status === "all" || row.dataset.status === status)
            && (store === "all" || row.dataset.store === store)
            && (owner === "all" || row.dataset.owner === owner)
            && (type === "all" || row.dataset.type === type);
        row.hidden = !matches;
        if (matches) visible++;
    });
    $("#accountCount").textContent = `Showing ${visible} sample account${visible === 1 ? "" : "s"}`;
}
["accountSearch", "statusFilter", "storeFilter", "ownerFilter", "typeFilter"].forEach(id => {
    $("#" + id).addEventListener(id === "accountSearch" ? "input" : "change", applyAccountFilters);
});
$("#resetFiltersBtn").addEventListener("click", () => {
    $("#accountSearch").value = "";
    ["statusFilter", "storeFilter", "ownerFilter", "typeFilter"].forEach(id => $("#" + id).value = "all");
    applyAccountFilters();
});

function escapeHtml(value) {
    return String(value ?? "").replace(/[&<>"']/g, char => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    }[char]));
}

$("#accountForm").addEventListener("submit", event => {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const name = String(data.get("accountName") || "").trim();
    if (!name) return;
    const initials = name.split(/\s+/).slice(0, 2).map(part => part[0]).join("").toUpperCase();
    const id = `ACC-${String(Date.now()).slice(-6)}`;
    const type = String(data.get("type") || "Customer");
    const status = type === "Prospect" ? "Prospect" : "Active";
    const email = String(data.get("email") || "—");
    const row = document.createElement("tr");
    row.dataset.status = status;
    row.dataset.store = String(data.get("store") || "");
    row.dataset.owner = String(data.get("owner") || "");
    row.dataset.type = type;
    const cells = [
        `<div class="account-person"><span class="avatar avatar-blue">${escapeHtml(initials)}</span><div><strong>${escapeHtml(name)}</strong><small>New account</small></div></div>`,
        id,
        escapeHtml(data.get("industry") || "—"),
        escapeHtml(type),
        escapeHtml(data.get("store") || ""),
        escapeHtml(data.get("owner") || ""),
        `<strong>${escapeHtml(data.get("phone") || "—")}</strong><small>${escapeHtml(email)}</small>`,
        `<span class="status ${status === "Active" ? "status-active" : "status-prospect"}">${status}</span>`,
        `<button class="row-more" aria-label="Account actions"><i data-lucide="more-horizontal"></i></button>`
    ];
    cells.forEach(value => {
        const td = document.createElement("td");
        td.innerHTML = value;
        row.appendChild(td);
    });
    $("#accountsTableBody").prepend(row);
    $("#totalAccounts").textContent = (Number($("#totalAccounts").textContent.replace(/,/g, "")) + 1).toLocaleString("en-ZA");
    if (status === "Active") $("#activeAccounts").textContent = (Number($("#activeAccounts").textContent.replace(/,/g, "")) + 1).toLocaleString("en-ZA");
    $("#newAccounts").textContent = Number($("#newAccounts").textContent.replace(/,/g, "")) + 1;
    event.currentTarget.reset();
    closeAccountModal();
    applyAccountFilters();
    if (window.lucide) window.lucide.createIcons();
    showToast(`${name} added to the account register (demo only)`);
});

$("#exportAccountsBtn").addEventListener("click", () => {
    const rows = [...document.querySelectorAll("#accountsTableBody tr:not([hidden])")];
    const csvRows = [["Account", "Account code", "Industry", "Type", "Store", "Owner", "Contact", "Email", "Status"]];
    rows.forEach(row => {
        const cells = row.querySelectorAll("td");
        csvRows.push([
            cells[0].innerText.replace(/\n/g, " "), cells[1].innerText, cells[2].innerText,
            cells[3].innerText, cells[4].innerText, cells[5].innerText,
            cells[6].querySelector("strong")?.innerText || "",
            cells[6].querySelector("small")?.innerText || "", cells[7].innerText
        ]);
    });
    const csv = csvRows.map(row => row.map(value => `"${String(value).replace(/"/g, '""')}"`).join(",")).join("\n");
    const blob = new Blob([csv], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = "crm-accounts.csv";
    link.click();
    URL.revokeObjectURL(url);
    showToast("Account register exported");
});

$("#viewAtRiskBtn").addEventListener("click", event => {
    event.preventDefault();
    $("#statusFilter").value = "At Risk";
    applyAccountFilters();
});
document.querySelectorAll(".small-action").forEach(button => {
    button.addEventListener("click", () => showToast(`Follow-up prepared for ${button.closest(".attention-row").querySelector(".attention-person strong").textContent}`));
});
document.querySelectorAll(".row-more").forEach(button => {
    button.addEventListener("click", () => showToast("Account actions selected"));
});
if (window.lucide) window.lucide.createIcons();
