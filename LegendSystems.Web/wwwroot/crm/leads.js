const $ = (selector, root = document) => root.querySelector(selector);

function showToast(message) {
    const toast = $("#toast");
    $("#toastText").textContent = message;
    toast.classList.add("show");
    clearTimeout(showToast.timer);
    showToast.timer = setTimeout(() => toast.classList.remove("show"), 2600);
}

function openLeadModal() { $("#leadModal").classList.add("open"); }
function closeLeadModal() { $("#leadModal").classList.remove("open"); }

$("#addLeadBtn").addEventListener("click", openLeadModal);
$("#closeLeadModal").addEventListener("click", closeLeadModal);
$("#cancelLeadModal").addEventListener("click", closeLeadModal);
$("#leadModal").addEventListener("click", event => {
    if (event.target === $("#leadModal")) closeLeadModal();
});

function applyLeadFilters() {
    const query = $("#leadSearch").value.trim().toLowerCase();
    const status = $("#statusFilter").value;
    const store = $("#storeFilter").value;
    const owner = $("#ownerFilter").value;
    let visible = 0;
    document.querySelectorAll("#leadsTableBody tr").forEach(row => {
        const text = row.innerText.toLowerCase();
        const matches = text.includes(query)
            && (status === "all" || row.dataset.status === status)
            && (store === "all" || row.dataset.store === store)
            && (owner === "all" || row.dataset.owner === owner);
        row.hidden = !matches;
        if (matches) visible++;
    });
    $("#leadCount").textContent = `Showing ${visible} sample lead${visible === 1 ? "" : "s"}`;
}

["leadSearch", "statusFilter", "storeFilter", "ownerFilter", "periodFilter"].forEach(id => {
    $("#" + id).addEventListener(id === "leadSearch" ? "input" : "change", applyLeadFilters);
});

$("#resetFiltersBtn").addEventListener("click", () => {
    $("#leadSearch").value = "";
    ["statusFilter", "storeFilter", "ownerFilter", "periodFilter"].forEach(id => $("#" + id).value = "all");
    applyLeadFilters();
});

$("#leadForm").addEventListener("submit", event => {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const name = String(data.get("name") || "").trim();
    if (!name) return;
    const initials = name.split(/\s+/).slice(0, 2).map(part => part[0]).join("").toUpperCase();
    const id = `LD-${String(Date.now()).slice(-6)}`;
    const status = String(data.get("status") || "New");
    const row = document.createElement("tr");
    row.dataset.status = status;
    row.dataset.store = String(data.get("store") || "");
    row.dataset.owner = String(data.get("owner") || "");
    const values = [
        `<div class="lead-person"><span class="avatar avatar-blue">${escapeHtml(initials)}</span><div><strong>${escapeHtml(name)}</strong><small>${id}</small></div></div>`,
        escapeHtml(data.get("company") || "—"),
        `<strong>${escapeHtml(data.get("email") || "—")}</strong><small>${escapeHtml(data.get("phone") || "—")}</small>`,
        escapeHtml(data.get("source") || ""),
        escapeHtml(data.get("store") || ""),
        escapeHtml(data.get("owner") || ""),
        `<span class="status status-${status.toLowerCase()}">${escapeHtml(status)}</span>`,
        new Date().toLocaleDateString("en-ZA", { day: "2-digit", month: "short", year: "numeric" }),
        `<button class="row-more" aria-label="Lead actions"><i data-lucide="more-horizontal"></i></button>`
    ];
    values.forEach(value => {
        const td = document.createElement("td");
        td.innerHTML = value;
        row.appendChild(td);
    });
    $("#leadsTableBody").prepend(row);
    $("#totalLeads").textContent = Number($("#totalLeads").textContent.replace(/,/g, "")) + 1;
    $("#newLeads").textContent = Number($("#newLeads").textContent.replace(/,/g, "")) + (status === "New" ? 1 : 0);
    event.currentTarget.reset();
    closeLeadModal();
    applyLeadFilters();
    if (window.lucide) window.lucide.createIcons();
    showToast(`${name} added to the lead register (demo only)`);
});

function escapeHtml(value) {
    return String(value ?? "").replace(/[&<>"']/g, char => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    }[char]));
}

$("#exportLeadsBtn").addEventListener("click", () => {
    const rows = [...document.querySelectorAll("#leadsTableBody tr:not([hidden])")];
    const csvRows = [["Lead", "Company", "Email", "Phone", "Source", "Store", "Owner", "Status", "Date added"]];
    rows.forEach(row => {
        const cells = row.querySelectorAll("td");
        csvRows.push([
            cells[0].innerText.replace(/\n/g, " "),
            cells[1].innerText,
            cells[2].querySelector("strong")?.innerText || "",
            cells[2].querySelector("small")?.innerText || "",
            cells[3].innerText, cells[4].innerText, cells[5].innerText,
            cells[6].innerText, cells[7].innerText
        ]);
    });
    const csv = csvRows.map(row => row.map(value => `"${String(value).replace(/"/g, '""')}"`).join(",")).join("\n");
    const blob = new Blob([csv], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = "crm-leads.csv";
    link.click();
    URL.revokeObjectURL(url);
    showToast("Lead register exported");
});

$("#viewActivityBtn").addEventListener("click", event => {
    event.preventDefault();
    showToast("Lead activity view selected");
});

document.querySelectorAll(".row-more").forEach(button => {
    button.addEventListener("click", () => showToast("Lead actions selected"));
});

if (window.lucide) window.lucide.createIcons();
