const today = new Date(); today.setHours(0, 0, 0, 0);
const dateISO = d => { const x = new Date(d); return `${x.getFullYear()}-${String(x.getMonth() + 1).padStart(2, '0')}-${String(x.getDate()).padStart(2, '0')}`; };
const plusDays = n => { const d = new Date(today); d.setDate(d.getDate() + n); return dateISO(d); };
let activities = [
    { id: 1, subject: "Confirm revised product quotation", relatedTo: "Cape Retail Group", type: "Call", dueDate: plusDays(0), dueTime: "09:30", priority: "High", owner: "Thandi M.", status: "Not started", description: "Confirm pricing and delivery dates." },
    { id: 2, subject: "Quarterly account review", relatedTo: "Mason Trading", type: "Meeting", dueDate: plusDays(0), dueTime: "11:00", priority: "Medium", owner: "James K.", status: "In progress", description: "Review account performance and open items." },
    { id: 3, subject: "Send product catalogue", relatedTo: "Greenline Stores", type: "Email", dueDate: plusDays(1), dueTime: "10:00", priority: "Low", owner: "Thandi M.", status: "Not started", description: "Send latest catalogue and price list." },
    { id: 4, subject: "Prepare proposal follow-up", relatedTo: "Urban Supply Co.", type: "Task", dueDate: plusDays(-2), dueTime: "", priority: "Urgent", owner: "Peter N.", status: "In progress", description: "Prepare updated proposal." },
    { id: 5, subject: "Check onboarding documents", relatedTo: "Northstar Retail", type: "Follow-up", dueDate: plusDays(2), dueTime: "14:00", priority: "Medium", owner: "James K.", status: "Not started", description: "Confirm outstanding onboarding documents." },
    { id: 6, subject: "Resolve delivery query", relatedTo: "Cape Retail Group", type: "Call", dueDate: plusDays(-1), dueTime: "15:30", priority: "High", owner: "Peter N.", status: "Completed", description: "Customer confirmed delivery received." },
    { id: 7, subject: "Update opportunity notes", relatedTo: "Metro Wholesale", type: "Task", dueDate: plusDays(3), dueTime: "", priority: "Low", owner: "Thandi M.", status: "Not started", description: "Update CRM opportunity notes." },
    { id: 8, subject: "Product demonstration", relatedTo: "Bluewave Distribution", type: "Meeting", dueDate: plusDays(4), dueTime: "10:30", priority: "High", owner: "James K.", status: "Not started", description: "Demonstrate new product range." }
];
const $ = id => document.getElementById(id);
const monthStart = new Date(today.getFullYear(), today.getMonth(), 1);
function fmtDate(s) { return new Date(s + "T00:00:00").toLocaleDateString("en-ZA", { day: "2-digit", month: "short", year: "numeric" }); }
function safe(s) { return String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c])); }
function updateDashboard() {
    const open = activities.filter(a => !["Completed", "Cancelled"].includes(a.status));
    $("openCount").textContent = open.length;
    $("dueTodayCount").textContent = open.filter(a => a.dueDate === dateISO(today)).length;
    $("overdueCount").textContent = open.filter(a => a.dueDate < dateISO(today)).length;
    $("completedCount").textContent = activities.filter(a => a.status === "Completed" && a.dueDate.slice(0, 7) === dateISO(today).slice(0, 7)).length;
    $("meetingCount").textContent = open.filter(a => a.type === "Meeting").length;
    $("callCount").textContent = open.filter(a => a.type === "Call").length;
    $("taskCount").textContent = open.filter(a => ["Task", "Follow-up"].includes(a.type)).length;
    const upcoming = open.filter(a => a.dueDate >= dateISO(today)).sort((a, b) => (a.dueDate + a.dueTime).localeCompare(b.dueDate + b.dueTime)).slice(0, 5);
    $("scheduleList").innerHTML = upcoming.length ? upcoming.map(a => `<div class="schedule-item"><div class="schedule-time">${a.dueDate === dateISO(today) ? "Today" : fmtDate(a.dueDate)}<br>${a.dueTime || "All day"}</div><div class="schedule-line ${safe(a.type)}"></div><div class="schedule-info"><strong>${safe(a.subject)}</strong><small>${safe(a.relatedTo || "No linked record")} · ${safe(a.owner)}</small></div><span class="schedule-tag">${safe(a.type)}</span></div>`).join("") : `<div class="empty-state">No upcoming activities.</div>`;
    const statuses = ["Not started", "In progress", "Completed", "Cancelled"], classes = ["seg-not", "seg-progress", "seg-complete", "seg-cancel"];
    const counts = statuses.map(s => activities.filter(a => a.status === s).length), total = activities.length || 1;
    $("statusChart").innerHTML = counts.map((n, i) => `<span class="${classes[i]}" style="width:${n / total * 100}%"></span>`).join("");
    $("statusLegend").innerHTML = statuses.map((s, i) => `<div class="legend-item"><i class="${classes[i]}"></i>${s}<b>${counts[i]}</b></div>`).join("");
    const done = activities.filter(a => a.status === "Completed").length, rate = Math.round(done / total * 100);
    $("completionRate").textContent = rate + "%"; $("completionBar").style.width = rate + "%";
}
function renderRows() {
    const q = $("searchInput").value.toLowerCase(), type = $("typeFilter").value, status = $("statusFilter").value, owner = $("ownerFilter").value;
    const rows = activities.filter(a => (!q || [a.subject, a.relatedTo, a.owner, a.description].join(" ").toLowerCase().includes(q)) && (!type || a.type === type) && (!status || a.status === status) && (!owner || a.owner === owner));
    $("activityRows").innerHTML = rows.map(a => `<tr><td><div class="activity-title">${safe(a.subject)}</div><div class="activity-sub">${safe(a.description || "")}</div></td><td>${safe(a.relatedTo || "—")}</td><td><span class="type-label ${safe(a.type)}">${safe(a.type)}</span></td><td>${fmtDate(a.dueDate)}${a.dueTime ? `<div class="activity-sub">${safe(a.dueTime)}</div>` : ""}</td><td><span class="priority ${safe(a.priority)}">${safe(a.priority)}</span></td><td>${safe(a.owner)}</td><td><span class="status ${a.status.toLowerCase().replaceAll(" ", "-")}">${safe(a.status)}</span></td><td><button class="row-action" data-complete="${a.id}" title="Mark completed" aria-label="Mark completed">✓</button></td></tr>`).join("");
    $("emptyState").hidden = rows.length > 0; $("rowCount").textContent = `${rows.length} activit${rows.length === 1 ? "y" : "ies"}`;
    document.querySelectorAll("[data-complete]").forEach(b => b.addEventListener("click", () => { const a = activities.find(x => x.id === Number(b.dataset.complete)); if (a) { a.status = "Completed"; refresh(); } }));
}
function refresh() { updateDashboard(); renderRows(); }
function openModal() { $("activityModal").hidden = false; $("activityForm").elements.dueDate.value = dateISO(today); }
function closeModal() { $("activityModal").hidden = true; }
$("addTaskBtn").addEventListener("click", openModal); $("closeModal").addEventListener("click", closeModal); $("cancelModal").addEventListener("click", closeModal);
$("activityModal").addEventListener("click", e => { if (e.target === $("activityModal")) closeModal(); });
["searchInput", "typeFilter", "statusFilter", "ownerFilter"].forEach(id => $(id).addEventListener(id === "searchInput" ? "input" : "change", renderRows));
$("activityForm").addEventListener("submit", e => {
    e.preventDefault(); const f = new FormData(e.currentTarget);
    activities.unshift({ id: Math.max(0, ...activities.map(a => a.id)) + 1, subject: f.get("subject").trim(), relatedTo: f.get("relatedTo").trim(), type: f.get("type"), dueDate: f.get("dueDate"), dueTime: f.get("dueTime"), owner: f.get("owner").trim(), priority: f.get("priority"), status: f.get("status"), description: f.get("description").trim() });
    const owners = [...new Set(activities.map(a => a.owner))].sort(); $("ownerFilter").innerHTML = '<option value="">All owners</option>' + owners.map(o => `<option>${safe(o)}</option>`).join("");
    e.currentTarget.reset(); closeModal(); refresh();
});
$("exportBtn").addEventListener("click", () => {
    const cols = ["subject", "relatedTo", "type", "dueDate", "dueTime", "priority", "owner", "status", "description"];
    const csv = [cols.join(","), ...activities.map(a => cols.map(k => `"${String(a[k] ?? "").replaceAll('"', '""')}"`).join(","))].join("\r\n");
    const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8;" })), link = document.createElement("a"); link.href = url; link.download = "crm-activities.csv"; link.click(); URL.revokeObjectURL(url);
});
$("todayLabel").textContent = today.toLocaleDateString("en-ZA", { weekday: "short", day: "numeric", month: "short" });
const owners = [...new Set(activities.map(a => a.owner))].sort(); $("ownerFilter").innerHTML += [...owners].map(o => `<option>${safe(o)}</option>`).join("");
refresh();