const $ = (selector) => document.querySelector(selector);

function showToast(message) {
    const toast = $("#toast");
    $("#toastText").textContent = message;
    toast.classList.add("show");
    window.clearTimeout(showToast.timer);
    showToast.timer = window.setTimeout(() => toast.classList.remove("show"), 2600);
}

function openCustomerModal() { $("#customerModal").classList.add("open"); }
function closeCustomerModal() { $("#customerModal").classList.remove("open"); }

$("#addCustomerBtn").addEventListener("click", openCustomerModal);
$("#closeModal").addEventListener("click", closeCustomerModal);
$("#cancelModal").addEventListener("click", closeCustomerModal);
$("#customerModal").addEventListener("click", (event) => {
    if (event.target === $("#customerModal")) closeCustomerModal();
});

$("#customerForm").addEventListener("submit", (event) => {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const name = String(data.get("customerName") || "").trim();
    const stage = String(data.get("stage") || "Prospect");
    if (!name) return;
    showToast(`${name} added to ${stage} (demo only)`);
    event.currentTarget.reset();
    closeCustomerModal();
});

$("#stageSearch").addEventListener("input", (event) => {
    const query = event.target.value.toLowerCase().trim();
    document.querySelectorAll("#stageTableBody tr").forEach((row) => {
        row.hidden = !row.dataset.stage.toLowerCase().includes(query);
    });
});

$("#exportBtn").addEventListener("click", () => {
    const rows = [...document.querySelectorAll("#stageTableBody tr:not([hidden])")];
    const csv = [
        ["Stage", "Customers", "Share", "Average time in stage", "Monthly change", "Status"],
        ...rows.map((row) => {
            const cells = row.querySelectorAll("td");
            return [
                row.dataset.stage,
                cells[1].innerText.trim(),
                cells[2].innerText.trim(),
                cells[3].innerText.trim(),
                cells[4].innerText.trim(),
                cells[5].innerText.trim()
            ];
        })
    ].map((row) => row.map((value) => `"${String(value).replaceAll('"', '""')}"`).join(",")).join("\n");

    const blob = new Blob([csv], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = "customer-lifecycle-stages.csv";
    link.click();
    URL.revokeObjectURL(url);
    showToast("Lifecycle stage report exported");
});

$("#manageStagesBtn").addEventListener("click", () => showToast("Lifecycle stage configuration will open here"));
$("#viewStagesLink").addEventListener("click", (event) => { event.preventDefault(); showToast("Lifecycle stage configuration selected"); });
$("#allCustomersLink").addEventListener("click", (event) => { event.preventDefault(); showToast("Customer register selected"); });
document.querySelectorAll(".small-action").forEach((button) => button.addEventListener("click", () => {
    showToast(`Follow-up task prepared for ${button.closest(".attention-row").querySelector(".attention-person strong").textContent}`);
}));
document.querySelectorAll(".row-more").forEach((button) => button.addEventListener("click", () => showToast("Stage actions selected")));
document.querySelectorAll(".nav-item").forEach((item) => item.addEventListener("click", (event) => {
    if (item.getAttribute("href") === "#") {
        event.preventDefault();
        if (!item.classList.contains("active")) showToast(`${item.innerText.trim()} module selected`);
    }
}));

if (window.lucide) window.lucide.createIcons();
