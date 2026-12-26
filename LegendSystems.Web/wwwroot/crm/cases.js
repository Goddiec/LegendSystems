const today = new Date(); today.setHours(0, 0, 0, 0);
const iso = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
const offset = n => { const d = new Date(today); d.setDate(d.getDate() + n); return iso(d); };
let cases = [
    { id: 1001, subject: "Incorrect items received", customer: "Cape Retail Group", category: "Delivery", priority: "High", assignee: "Thandi M.", createdDate: offset(-3), dueDate: offset(0), status: "In Progress", email: "accounts@caperetail.example", phone: "+27 11 555 0100", description: "Customer reports that two items on the delivery note were incorrect.", notes: "Warehouse checking dispatch records." },
    { id: 1002, subject: "Invoice balance query", customer: "Mason Trading", category: "Billing", priority: "Medium", assignee: "James K.", createdDate: offset(-2), dueDate: offset(2), status: "Waiting on Customer", email: "finance@mason.example", phone: "", description: "Customer queried the outstanding balance on the latest invoice.", notes: "Requested remittance advice." },
    { id: 1003, subject: "Unable to access customer portal", customer: "Greenline Stores", category: "Technical", priority: "Critical", assignee: "Peter N.", createdDate: offset(-4), dueDate: offset(-1), status: "Open", email: "it@greenline.example", phone: "+27 21 555 0120", description: "User receives an authentication error when signing in.", notes: "Escalated for technical investigation." },
    { id: 1004, subject: "Product specification request", customer: "Urban Supply Co.", category: "Product", priority: "Low", assignee: "Thandi M.", createdDate: offset(-1), dueDate: offset(4), status: "New", email: "buying@urban.example", phone: "", description: "Customer requires updated technical specifications.", notes: "" },
    { id: 1005, subject: "Update account contact details", customer: "Northstar Retail", category: "Account", priority: "Medium", assignee: "", createdDate: offset(-5), dueDate: offset(-2), status: "New", email: "admin@northstar.example", phone: "", description: "Request to update the primary account contact.", notes: "Awaiting assignment." },
    { id: 1006, subject: "Damaged packaging report", customer: "Bluewave Distribution", category: "Delivery", priority: "High", assignee: "James K.", createdDate: offset(-7), dueDate: offset(-3), status: "Resolved", email: "ops@bluewave.example", phone: "+27 31 555 0140", description: "Customer reported damaged outer packaging.", notes: "Replacement packaging arranged." },
    { id: 1007, subject: "Product availability enquiry", customer: "Metro Wholesale", category: "Product", priority: "Low", assignee: "Peter N.", createdDate: offset(-10), dueDate: offset(-6), status: "Closed", email: "sales@metro.example", phone: "", description: "Customer asked about product availability.", notes: "Information supplied to customer." }
];
const $ = id => document.getElementById(id);
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const date = s => new Date(s + "T00:00:00").toLocaleDateString("en-ZA", { day: "2-digit", month: "short", year: "numeric" });
const openStatuses = ["New", "Open", "In Progress", "Waiting on Customer"];
function updateDashboard() {
    const open = cases.filter(c => openStatuses.includes(c.status));
    $("openCases").textContent = open.length;
    $("unassignedCases").textContent = open.filter(c => !c.assignee).length;
    $("overdueCases").textContent = open.filter(c => c.dueDate < iso(today)).length;
    $("resolvedCases").textContent = cases.filter(c => ["Resolved", "Closed"].includes(c.status) && c.createdDate.slice(0, 7) === iso(today).slice(0, 7)).length;
    const statuses = ["New", "Open", "In Progress", "Waiting on Customer", "Resolved", "Closed"], classes = ["s-new", "s-open", "s-progress", "s-waiting", "s-resolved", "s-closed"], total = cases.length || 1;
    const counts = statuses.map(s => cases.filter(c => c.status === s).length);
    $("statusBar").innerHTML = counts.map((n, i) => `<span class="${classes[i]}" style="width:${n / total * 100}%"></span>`).join("");
    $("statusLegend").innerHTML = statuses.map((s, i) => `<div class="legend-item"><i class="${classes[i]}"></i>${s}<b>${counts[i]}</b></div>`).join("");
    const priorities = ["Critical", "High", "Medium", "Low"], pclasses = ["p-critical", "p-high", "p-medium", "p-low"], pc = priorities.map(p => open.filter(c => c.priority === p).length), max = Math.max(1, ...pc);
    $("priorityList").innerHTML = priorities.map((p, i) => `<div class="priority-row"><span>${p}</span><div class="priority-track"><span class="${pclasses[i]}" style="width:${pc[i] / max * 100}%"></span></div><b>${pc[i]}</b></div>`).join("");
    const attention = open.filter(c => c.dueDate < iso(today) || c.priority === "Critical").sort((a, b) => (a.dueDate).localeCompare(b.dueDate)).slice(0, 4);
    $("attentionList").innerHTML = attention.length ? attention.map(c => `<div class="attention-item"><i class="attention-mark"></i><div><strong>#${c.id} · ${esc(c.subject)}</strong><small>${esc(c.customer)} · ${c.dueDate < iso(today) ? "Overdue" : "Critical priority"}</small></div><span class="priority ${c.priority}">${c.priority}</span></div>`).join("") : '<div class="empty-state">No cases currently need special attention.</div>';
    const recent = [...cases].sort((a, b) => b.createdDate.localeCompare(a.createdDate)).slice(0, 4);
    $("recentList").innerHTML = recent.map(c => `<div class="recent-item"><span class="recent-mark">↻</span><div><strong>${esc(c.subject)}</strong><small>#${c.id} · ${esc(c.customer)} · ${date(c.createdDate)} · ${esc(c.status)}</small></div></div>`).join("");
}
function renderRows() {
    const q = $("searchInput").value.toLowerCase(), status = $("statusFilter").value, priority = $("priorityFilter").value, category = $("categoryFilter").value;
    const rows = cases.filter(c => (!q || [c.id, c.subject, c.customer, c.assignee, c.description].join(" ").toLowerCase().includes(q)) && (!status || c.status === status) && (!priority || c.priority === priority) && (!category || c.category === category));
    $("caseRows").innerHTML = rows.map(c => `<tr><td><div class="case-id">CASE-${c.id}</div><div class="case-title">${esc(c.subject)}</div></td><td>${esc(c.customer)}</td><td>${esc(c.category)}</td><td><span class="priority ${c.priority}">${c.priority}</span></td><td>${esc(c.assignee || "Unassigned")}</td><td>${date(c.createdDate)}</td><td>${date(c.dueDate)}</td><td><span class="status ${c.status.replaceAll(" ", "-")}">${esc(c.status)}</span></td><td><button class="row-action" data-status="${c.id}" title="Update case status" aria-label="Update case status">⋯</button></td></tr>`).join("");
    $("emptyState").hidden = rows.length > 0; $("rowCount").textContent = `${rows.length} case${rows.length === 1 ? "" : "s"}`;
    document.querySelectorAll("[data-status]").forEach(btn => btn.addEventListener("click", () => { const c = cases.find(x => x.id === Number(btn.dataset.status)); if (!c) return; const options = ["New", "Open", "In Progress", "Waiting on Customer", "Resolved", "Closed"]; const next = prompt("Update case status:\n" + options.join(" / "), c.status); if (next && options.includes(next)) { c.status = next; updateDashboard(); renderRows(); } }));
}
function refresh() { updateDashboard(); renderRows(); }
function openModal() { $("caseModal").hidden = false; $("caseForm").elements.createdDate.value = iso(new Date()); $("caseForm").elements.dueDate.value = offset(3); }
function closeModal() { $("caseModal").hidden = true; }
$("newCaseBtn").addEventListener("click", openModal); $("closeModal").addEventListener("click", closeModal); $("cancelModal").addEventListener("click", closeModal);
$("caseModal").addEventListener("click", e => { if (e.target === $("caseModal")) closeModal(); });
["searchInput", "statusFilter", "priorityFilter", "categoryFilter"].forEach(id => $(id).addEventListener(id === "searchInput" ? "input" : "change", renderRows));
$("caseForm").addEventListener("submit", e => { e.preventDefault(); const f = new FormData(e.currentTarget); if (f.get("dueDate") < f.get("createdDate")) { alert("Resolve-by date cannot be earlier than the created date."); return; } cases.unshift({ id: Math.max(1000, ...cases.map(c => c.id)) + 1, subject: f.get("subject").trim(), customer: f.get("customer").trim(), category: f.get("category"), priority: f.get("priority"), assignee: f.get("assignee").trim(), status: f.get("status"), createdDate: f.get("createdDate"), dueDate: f.get("dueDate"), email: f.get("email").trim(), phone: f.get("phone").trim(), description: f.get("description").trim(), notes: f.get("notes").trim() }); e.currentTarget.reset(); closeModal(); refresh(); });
$("exportBtn").addEventListener("click", () => { const cols = ["id", "subject", "customer", "category", "priority", "assignee", "createdDate", "dueDate", "status", "email", "phone", "description", "notes"]; const csv = [cols.join(","), ...cases.map(c => cols.map(k => `"${String(c[k] ?? "").replaceAll('"', '""')}"`).join(","))].join("\r\n"); const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8;" })); const a = document.createElement("a"); a.href = url; a.download = "crm-cases-support.csv"; a.click(); URL.revokeObjectURL(url); });
refresh();