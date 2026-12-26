let campaigns = [
    { id: 1, name: "Spring Product Launch", channel: "Email", startDate: "2026-11-03", endDate: "2026-11-30", budget: 18000, spend: 12400, reach: 4200, conversions: 186, status: "Active", owner: "Thandi M.", audience: "Existing customers", description: "Promote the latest product range." },
    { id: 2, name: "WhatsApp Customer Re-engagement", channel: "WhatsApp", startDate: "2026-11-08", endDate: "2026-11-22", budget: 8500, spend: 5100, reach: 2600, conversions: 142, status: "Active", owner: "James K.", audience: "Inactive customers", description: "Reconnect with customers who have not purchased recently." },
    { id: 3, name: "November SMS Promotion", channel: "SMS", startDate: "2026-11-18", endDate: "2026-11-25", budget: 6000, spend: 0, reach: 5000, conversions: 0, status: "Scheduled", owner: "Peter N.", audience: "Retail customers", description: "Promotional SMS campaign." },
    { id: 4, name: "Trade Partner Newsletter", channel: "Email", startDate: "2026-10-01", endDate: "2026-10-31", budget: 12000, spend: 11600, reach: 3100, conversions: 205, status: "Completed", owner: "Thandi M.", audience: "Trade partners", description: "Monthly trade partner update." },
    { id: 5, name: "Social Media Awareness", channel: "Social Media", startDate: "2026-11-10", endDate: "2026-12-10", budget: 15000, spend: 4300, reach: 7800, conversions: 98, status: "Paused", owner: "James K.", audience: "New prospects", description: "Build awareness of the brand." }
];
const $ = id => document.getElementById(id);
const money = n => "R " + Number(n || 0).toLocaleString("en-ZA", { minimumFractionDigits: 0, maximumFractionDigits: 0 });
const compact = n => Number(n || 0).toLocaleString("en-ZA");
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
function fmtDate(s) { return new Date(s + "T00:00:00").toLocaleDateString("en-ZA", { day: "2-digit", month: "short", year: "numeric" }); }
function updateDashboard() {
    const active = campaigns.filter(c => c.status === "Active");
    const reach = campaigns.reduce((n, c) => n + Number(c.reach || 0), 0), conversions = campaigns.reduce((n, c) => n + Number(c.conversions || 0), 0);
    $("totalCampaigns").textContent = campaigns.length;
    $("activeCampaigns").textContent = active.length;
    $("totalReach").textContent = compact(reach);
    $("conversionRate").textContent = (reach ? conversions / reach * 100 : 0).toFixed(1) + "%";
    const channels = ["Email", "WhatsApp", "SMS", "Social Media", "Phone", "Multi-channel"];
    const counts = channels.map(ch => campaigns.filter(c => c.channel === ch).length), max = Math.max(1, ...counts);
    $("channelList").innerHTML = channels.filter((ch, i) => counts[i] > 0).map(ch => { const n = campaigns.filter(c => c.channel === ch).length; return `<div class="channel-row"><span>${ch}</span><div class="channel-track"><span style="width:${n / max * 100}%"></span></div><b>${n}</b></div>` }).join("") || '<div class="empty-state">No channel data yet.</div>';
    const top = [...campaigns].sort((a, b) => b.reach - a.reach).slice(0, 5), maxReach = Math.max(1, ...top.map(c => c.reach));
    $("performanceChart").innerHTML = top.map(c => `<div class="chart-group"><div class="chart-bar reach" style="height:${Math.max(3, c.reach / maxReach * 100)}%" title="Reach: ${compact(c.reach)}"></div><div class="chart-bar conversions" style="height:${Math.max(3, c.conversions / Math.max(1, maxReach) * 100 * 5)}%" title="Conversions: ${compact(c.conversions)}"></div><span class="chart-label">${esc(c.name.length > 13 ? c.name.slice(0, 12) + "…" : c.name)}</span></div>`).join("") || '<div class="empty-state">No campaign data yet.</div>';
    const budget = campaigns.reduce((n, c) => n + Number(c.budget || 0), 0), spend = campaigns.reduce((n, c) => n + Number(c.spend || 0), 0), pct = budget ? Math.min(100, spend / budget * 100) : 0;
    $("budgetSummary").innerHTML = `<div class="budget-metric"><span>Total budget</span><strong>${money(budget)}</strong></div><div class="budget-metric"><span>Total spend</span><strong>${money(spend)}</strong></div><div class="budget-metric" style="grid-column:1/-1"><div class="budget-track"><span style="width:${pct}%"></span></div><div class="budget-note">${pct.toFixed(1)}% of planned campaign budget used</div></div>`;
    const upcoming = campaigns.filter(c => c.status === "Scheduled").sort((a, b) => a.startDate.localeCompare(b.startDate));
    $("upcomingList").innerHTML = upcoming.length ? upcoming.map(c => { const d = new Date(c.startDate + "T00:00:00"); return `<div class="upcoming-item"><div><strong>${esc(c.name)}</strong><small>${esc(c.channel)} · ${esc(c.owner)}</small></div><span class="date-box">${d.toLocaleDateString("en-ZA", { day: "2-digit", month: "short" })}</span></div>` }).join("") : '<div class="empty-state">No scheduled campaigns.</div>';
}
function renderRows() {
    const q = $("searchInput").value.toLowerCase(), status = $("statusFilter").value, channel = $("channelFilter").value;
    const rows = campaigns.filter(c => (!q || [c.name, c.owner, c.audience, c.description].join(" ").toLowerCase().includes(q)) && (!status || c.status === status) && (!channel || c.channel === channel));
    $("campaignRows").innerHTML = rows.map(c => `<tr><td><div class="campaign-name">${esc(c.name)}</div><div class="campaign-sub">${esc(c.audience || "No audience specified")} · ${esc(c.owner)}</div></td><td><span class="channel-chip">${esc(c.channel)}</span></td><td>${fmtDate(c.startDate)}</td><td>${fmtDate(c.endDate)}</td><td>${money(c.budget)}</td><td>${compact(c.reach)}</td><td>${compact(c.conversions)}</td><td><span class="status ${esc(c.status)}">${esc(c.status)}</span></td><td><button class="row-action" data-toggle="${c.id}" title="Change campaign status" aria-label="Change campaign status">⋯</button></td></tr>`).join("");
    $("emptyState").hidden = rows.length > 0; $("rowCount").textContent = `${rows.length} campaign${rows.length === 1 ? "" : "s"}`;
    document.querySelectorAll("[data-toggle]").forEach(btn => btn.addEventListener("click", () => { const c = campaigns.find(x => x.id === Number(btn.dataset.toggle)); if (!c) return; const order = ["Draft", "Scheduled", "Active", "Paused", "Completed", "Cancelled"]; const next = prompt("Set campaign status:\n" + order.join(" / "), c.status); if (next && order.includes(next)) { c.status = next; refresh(); } }));
}
function refresh() { updateDashboard(); renderRows(); }
function openModal() { $("campaignModal").hidden = false; const now = new Date(); $("campaignForm").elements.startDate.value = now.toISOString().slice(0, 10); $("campaignForm").elements.endDate.value = now.toISOString().slice(0, 10); }
function closeModal() { $("campaignModal").hidden = true; }
$("newCampaignBtn").addEventListener("click", openModal); $("closeModal").addEventListener("click", closeModal); $("cancelModal").addEventListener("click", closeModal);
$("campaignModal").addEventListener("click", e => { if (e.target === $("campaignModal")) closeModal(); });
$("searchInput").addEventListener("input", renderRows); $("statusFilter").addEventListener("change", renderRows); $("channelFilter").addEventListener("change", renderRows);
$("campaignForm").addEventListener("submit", e => { e.preventDefault(); const f = new FormData(e.currentTarget); if (f.get("endDate") < f.get("startDate")) { alert("End date cannot be earlier than start date."); return; } campaigns.unshift({ id: Math.max(0, ...campaigns.map(c => c.id)) + 1, name: f.get("name").trim(), channel: f.get("channel"), status: f.get("status"), startDate: f.get("startDate"), endDate: f.get("endDate"), budget: Number(f.get("budget") || 0), spend: 0, reach: Number(f.get("reach") || 0), conversions: 0, owner: f.get("owner").trim(), audience: f.get("audience").trim(), description: f.get("description").trim() }); e.currentTarget.reset(); closeModal(); refresh(); });
$("exportBtn").addEventListener("click", () => { const cols = ["name", "channel", "status", "startDate", "endDate", "budget", "spend", "reach", "conversions", "owner", "audience", "description"]; const csv = [cols.join(","), ...campaigns.map(c => cols.map(k => `"${String(c[k] ?? "").replaceAll('"', '""')}"`).join(","))].join("\r\n"); const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8;" })); const a = document.createElement("a"); a.href = url; a.download = "crm-campaigns.csv"; a.click(); URL.revokeObjectURL(url); });
refresh();