const $ = (selector, root = document) => root.querySelector(selector);

function showToast(message) {
    const toast = $("#toast");
    $("#toastText").textContent = message;
    toast.classList.add("show");
    clearTimeout(showToast.timer);
    showToast.timer = setTimeout(() => toast.classList.remove("show"), 2600);
}
function openContactModal() { $("#contactModal").classList.add("open"); }
function closeContactModal() { $("#contactModal").classList.remove("open"); }

$("#addContactBtn").addEventListener("click", openContactModal);
$("#closeContactModal").addEventListener("click", closeContactModal);
$("#cancelContactModal").addEventListener("click", closeContactModal);
$("#contactModal").addEventListener("click", event => {
    if (event.target === $("#contactModal")) closeContactModal();
});

function applyContactFilters() {
    const query = $("#contactSearch").value.trim().toLowerCase();
    const status = $("#statusFilter").value;
    const store = $("#storeFilter").value;
    const owner = $("#ownerFilter").value;
    const account = $("#accountFilter").value;
    let visible = 0;
    document.querySelectorAll("#contactsTableBody tr").forEach(row => {
        const matches = row.innerText.toLowerCase().includes(query)
            && (status === "all" || row.dataset.status === status)
            && (store === "all" || row.dataset.store === store)
            && (owner === "all" || row.dataset.owner === owner)
            && (account === "all" || row.dataset.account === account);
        row.hidden = !matches;
        if (matches) visible++;
    });
    $("#contactCount").textContent = `Showing ${visible} sample contact${visible === 1 ? "" : "s"}`;
}
["contactSearch", "statusFilter", "storeFilter", "ownerFilter", "accountFilter"].forEach(id => {
    $("#" + id).addEventListener(id === "contactSearch" ? "input" : "change", applyContactFilters);
});
$("#resetFiltersBtn").addEventListener("click", () => {
    $("#contactSearch").value = "";
    ["statusFilter", "storeFilter", "ownerFilter", "accountFilter"].forEach(id => $("#" + id).value = "all");
    applyContactFilters();
});

function escapeHtml(value) {
    return String(value ?? "").replace(/[&<>"']/g, char => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    }[char]));
}

$("#contactForm").addEventListener("submit", event => {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const firstName = String(data.get("firstName") || "").trim();
    const lastName = String(data.get("lastName") || "").trim();
    if (!firstName || !lastName) return;
    const name = `${firstName} ${lastName}`;
    const initials = `${firstName[0]}${lastName[0]}`.toUpperCase();
    const id = `CON-${String(Date.now()).slice(-6)}`;
    const account = String(data.get("account") || "");
    const store = String(data.get("store") || "");
    const owner = String(data.get("owner") || "");
    const row = document.createElement("tr");
    row.dataset.status = "Active";
    row.dataset.store = store;
    row.dataset.owner = owner;
    row.dataset.account = account;
    const cells = [
        `<div class="contact-person"><span class="avatar avatar-blue">${escapeHtml(initials)}</span><div><strong>${escapeHtml(name)}</strong><small>${id}</small></div></div>`,
        escapeHtml(account || "—"),
        `<strong>${escapeHtml(data.get("jobTitle") || "—")}</strong><small>${escapeHtml(data.get("role") || "")}</small>`,
        escapeHtml(data.get("email") || "—"),
        escapeHtml(data.get("phone") || "—"),
        escapeHtml(store),
        escapeHtml(owner),
        `<span class="status status-active">Active</span>`,
        `<button class="row-more" aria-label="Contact actions"><i data-lucide="more-horizontal"></i></button>`
    ];
    cells.forEach(value => {
        const td = document.createElement("td");
        td.innerHTML = value;
        row.appendChild(td);
    });
    $("#contactsTableBody").prepend(row);
    $("#totalContacts").textContent = (Number($("#totalContacts").textContent.replace(/,/g, "")) + 1).toLocaleString("en-ZA");
    $("#activeContacts").textContent = (Number($("#activeContacts").textContent.replace(/,/g, "")) + 1).toLocaleString("en-ZA");
    event.currentTarget.reset();
    closeContactModal();
    applyContactFilters();
    if (window.lucide) window.lucide.createIcons();
    showToast(`${name} added to the contact register (demo only)`);
});

$("#exportContactsBtn").addEventListener("click", () => {
    const rows = [...document.querySelectorAll("#contactsTableBody tr:not([hidden])")];
    const csvRows = [["Contact", "Account", "Job title", "Role", "Email", "Phone", "Store", "Owner", "Status"]];
    rows.forEach(row => {
        const cells = row.querySelectorAll("td");
        csvRows.push([
            cells[0].innerText.replace(/\n/g, " "), cells[1].innerText,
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
    link.download = "crm-contacts.csv";
    link.click();
    URL.revokeObjectURL(url);
    showToast("Contact register exported");
});

document.querySelectorAll(".row-more").forEach(button => {
    button.addEventListener("click", () => showToast("Contact actions selected"));
});
if (window.lucide) window.lucide.createIcons();
