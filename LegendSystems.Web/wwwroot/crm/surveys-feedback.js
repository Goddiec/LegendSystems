(() => {
    const surveys = [
        { id: 1, name: "Post-purchase experience", type: "Post-purchase", channel: "Email", responses: 428, rate: 38, avg: 4.7, last: "Today, 10:42", status: "Active", audience: "Recent purchasers", endDate: "2026-12-15", description: "Understand the buying and delivery experience after a customer completes a purchase." },
        { id: 2, name: "Store service satisfaction", type: "Customer satisfaction", channel: "WhatsApp", responses: 316, rate: 52, avg: 4.5, last: "Today, 09:18", status: "Active", audience: "All customers", endDate: "2026-11-30", description: "Measure customer satisfaction with in-store service and staff support." },
        { id: 3, name: "New product feedback", type: "Product feedback", channel: "Website", responses: 184, rate: 24, avg: 4.2, last: "Yesterday", status: "Active", audience: "Recent purchasers", endDate: "2026-12-05", description: "Collect feedback on recently introduced products." },
        { id: 4, name: "Customer recommendation score", type: "Net promoter score", channel: "SMS", responses: 592, rate: 41, avg: 4.4, last: "12 Nov 2026", status: "Completed", audience: "All customers", endDate: "2026-11-12", description: "Measure likelihood to recommend the business." },
        { id: 5, name: "Installation service review", type: "Service evaluation", channel: "Email", responses: 0, rate: 0, avg: 0, last: "Not distributed", status: "Draft", audience: "Selected customers", endDate: "", description: "Evaluate the quality of installation services." },
        { id: 6, name: "Customer loyalty pulse", type: "Customer satisfaction", channel: "WhatsApp", responses: 76, rate: 19, avg: 3.9, last: "10 Nov 2026", status: "Paused", audience: "All customers", endDate: "2026-11-20", description: "Understand loyalty drivers and areas for improvement." }
    ];
    const feedback = [
        { name: "Thandi Mokoena", initials: "TM", date: "Today, 10:42", rating: 5, channel: "WhatsApp", survey: "Store service satisfaction", comment: "The team was very helpful and made the whole process easy. Excellent service.", sentiment: "Positive" },
        { name: "Michael Dube", initials: "MD", date: "Today, 09:18", rating: 2, channel: "Email", survey: "Post-purchase experience", comment: "Delivery took longer than expected and I did not receive an update.", sentiment: "Negative" },
        { name: "Sarah Naidoo", initials: "SN", date: "Yesterday", rating: 4, channel: "Website", survey: "New product feedback", comment: "Good quality overall. I would like to see more size options.", sentiment: "Positive" },
        { name: "Peter Ndlovu", initials: "PN", date: "Yesterday", rating: 3, channel: "SMS", survey: "Customer loyalty pulse", comment: "The experience was average. There is room to improve communication.", sentiment: "Neutral" }
    ];
    let nextId = 7;
    const $ = id => document.getElementById(id);
    const esc = value => String(value ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
    const statusClass = s => "status-" + s.toLowerCase();
    function render() {
        const total = surveys.reduce((n, s) => n + s.responses, 0);
        const rated = surveys.filter(s => s.avg > 0);
        const avg = rated.length ? rated.reduce((n, s) => n + s.avg, 0) / rated.length : 0;
        $("kpiResponses").textContent = total.toLocaleString();
        $("kpiSatisfaction").innerHTML = avg.toFixed(1) + ' <em>/ 5</em>';
        $("kpiRate").textContent = "37%";
        $("kpiOpen").textContent = feedback.filter(f => f.sentiment === "Negative").length;
        $("averageRating").textContent = avg.toFixed(1);
        $("activeSurveys").textContent = surveys.filter(s => s.status === "Active").length;
        $("draftSurveys").textContent = surveys.filter(s => s.status === "Draft").length;
        renderRating(); renderChannels(); renderTable(); renderFeedback(); renderAttention();
    }
    function renderRating() {
        const dist = [{ star: 5, pct: 68 }, { star: 4, pct: 21 }, { star: 3, pct: 7 }, { star: 2, pct: 3 }, { star: 1, pct: 1 }];
        $("ratingBars").innerHTML = dist.map(x => `<div class="rating-row"><span>${x.star}</span><div class="bar-track"><div class="bar-fill" style="width:${x.pct}%"></div></div><span>${x.pct}%</span></div>`).join("");
    }
    function renderChannels() {
        const channels = [{ name: "Email", pct: 42 }, { name: "WhatsApp", pct: 34 }, { name: "Website", pct: 15 }, { name: "SMS", pct: 9 }];
        $("channelBreakdown").innerHTML = channels.map(x => `<div class="channel-row"><span>${x.name}</span><div class="bar-track"><div class="bar-fill" style="width:${x.pct}%"></div></div><b>${x.pct}%</b></div>`).join("");
    }
    function renderTable() {
        const q = $("searchInput").value.toLowerCase(), status = $("statusFilter").value, type = $("typeFilter").value;
        const rows = surveys.filter(s => (!q || (s.name + " " + s.type + " " + s.channel).toLowerCase().includes(q)) && (!status || s.status === status) && (!type || s.type === type));
        $("surveyTableBody").innerHTML = rows.length ? rows.map(s => `<tr>
      <td><div class="survey-name">${esc(s.name)}</div><div class="survey-sub">${esc(s.channel)} · ${esc(s.audience)}</div></td>
      <td class="type-label">${esc(s.type)}</td><td>${s.responses.toLocaleString()}</td><td>${s.rate}%</td>
      <td class="rating-cell">${s.avg ? s.avg.toFixed(1) + " ★" : "—"}</td><td>${esc(s.last)}</td>
      <td><span class="status ${statusClass(s.status)}">${s.status}</span></td>
      <td><button class="row-action" data-view="${s.id}">View</button></td></tr>`).join("") : '<tr><td colspan="8"><div class="empty-state">No surveys match your filters.</div></td></tr>';
        $("tableCount").textContent = `Showing ${rows.length} of ${surveys.length} surveys`;
    }
    function renderFeedback() {
        $("feedbackList").innerHTML = feedback.slice(0, 4).map(f => `<div class="feedback-item"><div class="avatar">${f.initials}</div><div class="feedback-main"><div class="feedback-meta"><strong>${esc(f.name)}</strong><time>${esc(f.date)}</time></div><p>${esc(f.comment)}</p><div class="feedback-foot"><span class="feedback-rating">${"★".repeat(f.rating)}${"☆".repeat(5 - f.rating)}</span><span>${esc(f.channel)}</span><span>${esc(f.survey)}</span></div></div></div>`).join("");
    }
    function renderAttention() {
        const items = feedback.filter(f => f.sentiment === "Negative");
        $("attentionCount").textContent = items.length;
        $("attentionList").innerHTML = items.length ? items.map(f => `<div class="attention-item"><span class="attention-dot"></span><div><strong>${esc(f.name)} · ${f.rating}/5 rating</strong><p>${esc(f.comment)}</p></div><button data-feedback="${esc(f.name)}">Review</button></div>`).join("") : '<div class="empty-state">No feedback currently requires attention.</div>';
    }
    function showToast(msg) { const t = $("toast"); t.textContent = msg; t.classList.add("show"); setTimeout(() => t.classList.remove("show"), 2400); }
    function openModal(id) { $(id).classList.add("open"); $(id).setAttribute("aria-hidden", "false"); }
    function closeModal(id) { $(id).classList.remove("open"); $(id).setAttribute("aria-hidden", "true"); }
    function showDetails(id) {
        const s = surveys.find(x => x.id === Number(id)); if (!s) return;
        $("detailTitle").textContent = s.name; $("detailSubtitle").textContent = s.type + " · " + s.channel;
        $("detailContent").innerHTML = `<div class="detail-stats"><div class="detail-stat"><small>Responses</small><strong>${s.responses.toLocaleString()}</strong></div><div class="detail-stat"><small>Response rate</small><strong>${s.rate}%</strong></div><div class="detail-stat"><small>Average rating</small><strong>${s.avg ? s.avg.toFixed(1) + "/5" : "—"}</strong></div></div><p class="detail-description">${esc(s.description || "No description provided.")}</p><p class="detail-description"><b>Audience:</b> ${esc(s.audience)}<br><b>End date:</b> ${esc(s.endDate || "Not set")}<br><b>Status:</b> ${esc(s.status)}<br><b>Last activity:</b> ${esc(s.last)}</p>`;
        openModal("detailModal");
    }
    $("createSurveyBtn").addEventListener("click", () => openModal("surveyModal"));
    $("closeModal").addEventListener("click", () => closeModal("surveyModal"));
    $("cancelModal").addEventListener("click", () => closeModal("surveyModal"));
    $("closeDetail").addEventListener("click", () => closeModal("detailModal"));
    $("closeDetailFooter").addEventListener("click", () => closeModal("detailModal"));
    ["surveyModal", "detailModal"].forEach(id => $(id).addEventListener("click", e => { if (e.target.id === id) closeModal(id) }));
    $("surveyForm").addEventListener("submit", e => {
        e.preventDefault(); const data = Object.fromEntries(new FormData(e.currentTarget).entries());
        surveys.unshift({ id: nextId++, name: data.name, type: data.type, channel: data.channel, responses: 0, rate: 0, avg: 0, last: "Not distributed", status: "Draft", audience: data.audience, endDate: data.endDate, description: data.description });
        e.currentTarget.reset(); closeModal("surveyModal"); render(); showToast("Survey saved as draft.");
    });
    ["searchInput", "statusFilter", "typeFilter"].forEach(id => $(id).addEventListener(id === "searchInput" ? "input" : "change", renderTable));
    $("surveyTableBody").addEventListener("click", e => { const b = e.target.closest("[data-view]"); if (b) showDetails(b.dataset.view) });
    $("attentionList").addEventListener("click", e => { const b = e.target.closest("[data-feedback]"); if (b) showToast("Feedback opened for review: " + b.dataset.feedback) });
    $("viewAllFeedback").addEventListener("click", () => showToast("Showing the latest customer feedback."));
    $("exportBtn").addEventListener("click", () => {
        const headers = ["Survey", "Type", "Channel", "Responses", "Response rate", "Average rating", "Status", "Audience", "End date"];
        const lines = [headers, ...surveys.map(s => [s.name, s.type, s.channel, s.responses, s.rate, s.avg, s.status, s.audience, s.endDate])];
        const csv = lines.map(r => r.map(v => '"' + String(v ?? "").replace(/"/g, '""') + '"').join(",")).join("\r\n");
        const blob = new Blob([csv], { type: "text/csv;charset=utf-8;" }), url = URL.createObjectURL(blob), a = document.createElement("a"); a.href = url; a.download = "crm-surveys.csv"; a.click(); URL.revokeObjectURL(url);
        showToast("Survey register exported.");
    });
    render();
})();