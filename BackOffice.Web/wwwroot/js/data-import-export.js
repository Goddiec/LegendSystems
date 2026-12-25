(() => {
    "use strict";

    const $ = id => document.getElementById(id);
    // Column names are taken from the existing ExportImport WinForms SQL/export
    // and the corresponding import row["..."] mappings.
    const definitions = {
        inventory: {
            label: "Inventory Items",
            columns: [
                "Item Code", "Description 1", "Description 2", "Barcode",
                "Selling Incl 1", "Selling Incl 2", "Selling Incl 3", "Selling Incl 4",
                "Selling Incl 5", "Selling Incl 6", "Selling Incl 7", "Selling Incl 8",
                "Special Price", "Unit Size", "Physical Item", "Blocked", "Store Code",
                "Group Number", "Category", "Sub Category", "Sub Sub-Category",
                "Sales Tax", "Purchase Tax", "Allow Tax", "User Define 1", "User Define 2",
                "User Define 3", "User Define 4", "User Define 5", "Kitchen Item",
                "Bin Number", "Recipe Item", "Commodity Code", "Net Mass", "Row Number",
                "Shelf Number"
            ]
        },
        customers: {
            label: "Customers",
            columns: [
                "Number", "Description", "Category", "Delivery Address 1", "Delivery Address 2",
                "Delivery Address 3", "Delivery Address 4", "Delivery Address 5", "Delivery Address 6",
                "Delivery Address 7", "Delivery Address 8", "Physical Address 1", "Physical Address 2",
                "Physical Address 3", "Physical Address 4", "Physical Address 5", "Physical Address 6",
                "Physical Address 7", "Physical Address 8", "Tax Code", "Blocked", "Credit Limit",
                "Price List", "Cellphone", "Telephone", "Fax number", "Email Address", "User Defined 1",
                "User Defined 2", "User Defined 3", "User Defined 4", "User Defined 5", "User Defined 6",
                "Cash Customer", "Sales Rep", "VAT Number"
            ]
        },
        suppliers: {
            label: "Suppliers",
            columns: [
                "Number", "Description", "Tax Code", "Category", "Delivery Address 1", "Delivery Address 2",
                "Delivery Address 3", "Delivery Address 4", "Delivery Address 5", "Delivery Address 6",
                "Delivery Address 7", "Delivery Address 8", "Physical Address 1", "Physical Address 2",
                "Physical Address 3", "Physical Address 4", "Physical Address 5", "Physical Address 6",
                "Physical Address 7", "Physical Address 8", "Contact Person", "Email Address", "Telephone",
                "Cellphone", "Fax Number", "Tax Reference", "User Define 1", "User Define 2", "User Define 3",
                "User Define 4", "User Define 5", "Blocked", "Credit Limit"
            ]
        },
        "selling-prices": {
            label: "Selling Prices",
            columns: [
                "Item Code", "Description 1", "Barcode", "Selling Incl 1", "Selling Incl 2",
                "Selling Incl 3", "Selling Incl 4", "Selling Incl 5", "Selling Incl 6",
                "Selling Incl 7", "Selling Incl 8", "Selling Incl 9", "Selling Incl 10",
                "Special Price", "Store Code", "Sales Tax"
            ]
        },
        "otima-prices": {
            label: "Otima Selling Prices",
            columns: ["Number", "Description", "Code", "Price"]
        },
        ledgers: {
            label: "Ledger Accounts",
            columns: [
                "Number", "Description", "Category", "Blocked", "TaxType", "Default Tax", "Store",
                "Main Account Number", "BalanceThis01", "BalanceThis02", "BalanceThis03",
                "BalanceThis04", "BalanceThis05", "BalanceThis06", "BalanceThis07", "BalanceThis08",
                "BalanceThis09", "BalanceThis10", "BalanceThis11", "BalanceThis12", "BalanceThis13",
                "BalanceLast01", "BalanceLast02", "BalanceLast03", "BalanceLast04", "BalanceLast05",
                "BalanceLast06", "BalanceLast07", "BalanceLast08", "BalanceLast09", "BalanceLast10",
                "BalanceLast11", "BalanceLast12", "BalanceLast13"
            ]
        },
        "customer-category": {
            label: "Customer Category",
            columns: ["Number", "Description"]
        },
        "supplier-category": {
            label: "Supplier Category",
            columns: ["Number", "Description"]
        },
        "inventory-category": {
            label: "Inventory Category",
            columns: ["Number", "Description"]
        }
    };


    let selected = "inventory";
    let currentFile = null;
    let previewRows = [];

    function csvCell(value) {
        const text = String(value ?? "");
        return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
    }
    function download(name, content, type = "text/csv;charset=utf-8") {
        const blob = new Blob(["\ufeff", content], { type });
        const url = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = url; a.download = name; document.body.appendChild(a); a.click(); a.remove();
        URL.revokeObjectURL(url);
    }
    function getCentralApiHost() {
        let frame = window;
        const visited = [];

        while (frame && !visited.includes(frame)) {
            visited.push(frame);
            try {
                if (typeof frame.apiUrl === "function" &&
                    typeof frame.getApiHeaders === "function") {
                    return frame;
                }
                if (frame === frame.parent) break;
                frame = frame.parent;
            } catch (error) {
                break;
            }
        }

        try {
            const opener = window.opener;
            if (opener && typeof opener.apiUrl === "function" &&
                typeof opener.getApiHeaders === "function") {
                return opener;
            }
        } catch (error) { }

        throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded in index.html before opening this page.");
    }

    const API_HOST = getCentralApiHost();
    const API_BASE_URL = API_HOST.apiUrl("api").replace(/\/$/, "").replace(/\/api$/, "");
    function authHeaders(extraHeaders = {}) {
        return API_HOST.getApiHeaders(extraHeaders || {});
    }

    const apiType = key => ({ "otima-prices": "otima-selling-prices", "ledgers": "ledger-accounts", "customer-category": "customer-categories", "supplier-category": "supplier-categories", "inventory-category": "inventory-categories" }[key] || key);

    async function loadExportStores() {
        const from = $("storeFrom"), to = $("storeTo");
        if (!from || !to) return;
        try {
            const headers = authHeaders();
            if (!headers.Authorization) throw new Error("Login token not found. Please sign in again.");
            const response = await window.backOfficeFetch(`${API_BASE_URL}/api/data-transfer/stores`, { headers, cache: "no-store" });
            if (!response.ok) throw await responseError(response, "Could not load stores");
            const result = await response.json();
            const stores = result.data || result.stores || [];
            const options = stores.map(s => {
                const code = String(s.code ?? s.Code ?? s.storeCode ?? "");
                const name = String(s.name ?? s.Name ?? s.description ?? s.Description ?? "");
                return `<option value="${code.replace(/&/g, "&amp;").replace(/\"/g, "&quot;")}">${code} - ${name.replace(/</g, "&lt;").replace(/>/g, "&gt;")}</option>`;
            }).join("");
            if (!stores.length) throw new Error("No stores were returned by the API.");
            from.innerHTML = `<option value="000">First store</option>${options}`;
            to.innerHTML = `${options}<option value="ZZZ">Last store</option>`;
            from.value = "000";
            to.value = "ZZZ";
        } catch (error) {
            from.innerHTML = `<option value="000">All stores (default)</option>`;
            to.innerHTML = `<option value="ZZZ">All stores (default)</option>`;
            $("exportStatus").textContent = `Store list: ${error.message}`;
            $("exportStatus").className = "status error";
        }
    }
    loadExportStores();


    function downloadTemplate() {
        const def = definitions[selected];
        const mode = $("importPanel").hidden ? "export" : "import";
        const safeName = def.label.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "");
        download(`${safeName}-${mode}-template.csv`, def.columns.map(csvCell).join(",") + "\r\n");
    }
    function setStatus(message, type = "") {
        $("importStatus").textContent = message;
        $("importStatus").className = `status ${type}`;
    }
    function ensureProgress(id, statusId) {
        let wrap = $(id);
        if (!wrap) {
            wrap = document.createElement("div");
            wrap.id = id;
            wrap.style.cssText = "display:none;margin-top:12px;padding:12px;border:1px solid #d8e2ef;border-radius:10px;background:#f8fafc";
            wrap.innerHTML = `<div style="display:flex;justify-content:space-between;gap:12px;margin-bottom:8px;font-size:12px;color:#29415f"><span class="progress-label">Preparing...</span><strong class="progress-value">0%</strong></div><div style="height:9px;background:#e6edf5;border-radius:99px;overflow:hidden"><div class="progress-fill" style="height:100%;width:0%;background:#17365d;border-radius:99px;transition:width .15s"></div></div>`;
            const status = $(statusId);
            status.parentElement.insertBefore(wrap, status.nextSibling);
        }
        return { wrap, label: wrap.querySelector(".progress-label"), value: wrap.querySelector(".progress-value"), fill: wrap.querySelector(".progress-fill") };
    }
    function updateProgress(progress, percent, label, indeterminate = false) {
        progress.wrap.style.display = "block";
        progress.label.textContent = label;
        progress.value.textContent = indeterminate ? "…" : `${Math.max(0, Math.min(100, Math.round(percent)))}%`;
        progress.fill.style.width = indeterminate ? "35%" : `${Math.max(0, Math.min(100, percent))}%`;
        progress.fill.style.animation = indeterminate ? "dataTransferPulse 1s ease-in-out infinite alternate" : "none";
    }
    async function responseError(response, prefix) {
        const raw = await response.text();
        let body = {};
        try { body = raw ? JSON.parse(raw) : {}; } catch { }
        const detail = [body.message, body.detail, body.errors ? JSON.stringify(body.errors) : ""].filter(Boolean).join(" — ");
        return new Error(`${prefix} (${response.status})${detail ? `: ${detail}` : raw ? `: ${raw}` : ""}`);
    }
    function xhrRequest({ url, method = "GET", headers = {}, body = null, onUpload, onDownload, onProcessing }) {
        return new Promise((resolve, reject) => {
            const xhr = new XMLHttpRequest();
            xhr.open(method, url, true);
            Object.entries(headers).forEach(([key, value]) => { if (value) xhr.setRequestHeader(key, value); });
            xhr.responseType = method === "GET" ? "blob" : "text";
            if (xhr.upload && onUpload) xhr.upload.onprogress = e => onUpload(e.lengthComputable ? e.loaded / e.total * 100 : 0, e.lengthComputable);
            if (onDownload) xhr.onprogress = e => onDownload(e.lengthComputable ? e.loaded / e.total * 100 : 0, e.lengthComputable);
            xhr.onload = () => {
                if (xhr.status >= 200 && xhr.status < 300) resolve(xhr);
                else {
                    let message = `Request failed (${xhr.status}).`;
                    try { const data = JSON.parse(xhr.responseText || "{}"); message = [data.message, data.detail].filter(Boolean).join(" — ") || message; } catch { if (xhr.responseText) message = xhr.responseText; }
                    reject(new Error(message));
                }
            };
            xhr.onerror = () => reject(new Error("Network error while contacting the BackOffice API."));
            xhr.onabort = () => reject(new Error("The transfer was cancelled."));
            xhr.onloadend = () => { if (onProcessing) onProcessing(); };
            xhr.send(body);
        });
    }
    if (!document.getElementById("dataTransferProgressStyle")) {
        const style = document.createElement("style"); style.id = "dataTransferProgressStyle";
        style.textContent = "@keyframes dataTransferPulse{from{opacity:.45}to{opacity:1}}";
        document.head.appendChild(style);
    }
    function parseCsv(text) {
        const rows = []; let row = [], cell = "", quoted = false;
        for (let i = 0; i < text.length; i++) {
            const ch = text[i], next = text[i + 1];
            if (ch === '"' && quoted && next === '"') { cell += '"'; i++; }
            else if (ch === '"') { quoted = !quoted; }
            else if (ch === ',' && !quoted) { row.push(cell); cell = ""; }
            else if ((ch === '\n' || ch === '\r') && !quoted) {
                if (ch === '\r' && next === '\n') i++;
                row.push(cell); if (row.some(v => v.trim() !== "")) rows.push(row);
                row = []; cell = "";
            } else cell += ch;
        }
        if (cell.length || row.length) { row.push(cell); rows.push(row); }
        return rows;
    }
    function renderPreview(rows) {
        const host = $("previewTable");
        if (!rows.length) { host.innerHTML = '<div class="empty">The selected file contains no rows.</div>'; return; }
        const limit = 30, shown = rows.slice(0, limit);
        const table = document.createElement("table");
        const thead = document.createElement("thead"), head = document.createElement("tr");
        (shown[0] || []).forEach(value => { const th = document.createElement("th"); th.textContent = value; head.appendChild(th); });
        thead.appendChild(head); table.appendChild(thead);
        const tbody = document.createElement("tbody");
        shown.slice(1).forEach(row => {
            const tr = document.createElement("tr");
            shown[0].forEach((_, i) => { const td = document.createElement("td"); td.textContent = row[i] ?? ""; tr.appendChild(td); });
            tbody.appendChild(tr);
        });
        table.appendChild(tbody); host.replaceChildren(table);
        $("previewCount").textContent = `${Math.max(0, rows.length - 1)} data rows · showing ${Math.max(0, Math.min(limit - 1, rows.length - 1))}`;
    }
    async function handleFile(file) {
        if (!file) return;
        currentFile = file; $("fileName").textContent = `${file.name} · ${(file.size / 1024).toFixed(1)} KB`;
        $("fileMeta").classList.add("show");
        $("startImport").disabled = true;
        const ext = file.name.split(".").pop().toLowerCase();
        if (ext !== "csv") {
            previewRows = [];
            $("previewTable").innerHTML = '<div class="empty">XLSX preview requires the spreadsheet reader to be added. Please save the workbook as CSV for this preview.</div>';
            $("previewCount").textContent = "Preview unavailable";
            setStatus("File selected. Convert XLSX to CSV to preview its contents.", "error");
            return;
        }
        try {
            const text = await file.text();
            previewRows = parseCsv(text);
            renderPreview(previewRows);
            $("startImport").disabled = previewRows.length < 2;
            setStatus(previewRows.length > 1 ? "File loaded. Review the preview before importing." : "The file has no data rows.", "success");
        } catch (error) { setStatus(`Could not read file: ${error.message}`, "error"); }
    }
    function clearFile() {
        currentFile = null; previewRows = []; $("fileInput").value = ""; $("fileMeta").classList.remove("show");
        $("previewTable").innerHTML = '<div class="empty">Your spreadsheet preview will appear here.</div>';
        $("previewCount").textContent = "No file selected"; $("startImport").disabled = true; setStatus("Select a file to begin.");
    }

    document.querySelectorAll(".entity").forEach(button => button.addEventListener("click", () => {
        selected = button.dataset.entity;
        document.querySelectorAll(".entity").forEach(x => x.classList.toggle("active", x === button));
        $("selectedLabel").textContent = `Selected: ${definitions[selected].label}`;
        $("exportDataset").textContent = definitions[selected].label;
        clearFile();
    }));
    function setMode(mode) {
        const importing = mode === "import";
        $("importPanel").hidden = !importing; $("exportPanel").hidden = importing;
        $("importTab").classList.toggle("active", importing); $("exportTab").classList.toggle("active", !importing);
    }
    $("importTab").addEventListener("click", () => setMode("import"));
    $("exportTab").addEventListener("click", () => setMode("export"));
    $("browseFile").addEventListener("click", () => $("fileInput").click());
    $("fileInput").addEventListener("change", e => handleFile(e.target.files[0]));
    $("removeFile").addEventListener("click", clearFile);
    $("clearImport").addEventListener("click", clearFile);
    $("dropZone").addEventListener("dragover", e => { e.preventDefault(); $("dropZone").classList.add("drag"); });
    $("dropZone").addEventListener("dragleave", () => $("dropZone").classList.remove("drag"));
    $("dropZone").addEventListener("drop", e => { e.preventDefault(); $("dropZone").classList.remove("drag"); handleFile(e.dataTransfer.files[0]); });
    $("downloadTemplateTop").addEventListener("click", downloadTemplate);
    $("startExport").addEventListener("click", async () => {
        const def = definitions[selected];
        const params = new URLSearchParams();
        params.set("storeFrom", $("storeFrom")?.value || "000");
        params.set("storeTo", $("storeTo")?.value || "ZZZ");
        const url = `${API_BASE_URL}/api/data-transfer/export/${encodeURIComponent(apiType(selected))}?${params.toString()}`;
        const button = $("startExport");
        const progress = ensureProgress("exportProgress", "exportStatus");
        button.disabled = true;
        try {
            const headers = authHeaders();
            if (!headers.Authorization) throw new Error("Your BackOffice login token could not be found. Please sign in again.");
            updateProgress(progress, 0, `Preparing ${def.label} export...`);
            const xhr = await xhrRequest({ url, headers, onDownload: (p, known) => updateProgress(progress, p, known ? `Downloading ${def.label}...` : `Receiving ${def.label} export...`) });
            const blob = xhr.response;
            updateProgress(progress, 100, `${def.label} export completed.`);
            const objectUrl = URL.createObjectURL(blob);
            const a = document.createElement("a"); a.href = objectUrl; a.download = `${selected}-export.csv`;
            document.body.appendChild(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(objectUrl), 1000);
            $("exportStatus").textContent = `${def.label} exported successfully (${(blob.size / 1024).toFixed(1)} KB).`;
            $("exportStatus").className = "status success";
        } catch (error) {
            $("exportStatus").textContent = error.message;
            $("exportStatus").className = "status error";
            progress.label.textContent = "Export failed."; progress.value.textContent = "!";
        } finally { button.disabled = false; }
    });
    // The guide button is optional in the current page layout. Do not let its
    // absence stop the rest of this script (especially the Import handler).
    const downloadGuideButton = $("downloadGuide");
    if (downloadGuideButton) {
        downloadGuideButton.addEventListener("click", () => {
            const lines = ["Legend Systems ERP - CSV Import Guide", "", "1. Download the template for the dataset you want to import.", "2. Keep the column names and their order unchanged.", "3. Use UTF-8 CSV format and one record per row.", "4. Do not include totals, blank heading rows or merged cells.", "5. Check codes and dates before importing.", "6. Always test with a small sample first.", "", "Note: Import and export use the authenticated BackOffice API. Only CSV files are supported."];
            download("data-transfer-guide.txt", lines.join("\r\n"), "text/plain;charset=utf-8");
        });
    }
    const importButton = $("startImport");
    if (importButton) {
        // Ensure this control never submits an enclosing page/form.
        importButton.type = "button";
        importButton.addEventListener("click", async (event) => {
            event.preventDefault();
            const button = importButton;
            let progress = null;
            if (!currentFile) {
                setStatus("Please choose a CSV file before importing.", "error");
                return;
            }
            if (!previewRows || previewRows.length < 2) {
                setStatus("The selected CSV file does not contain any data rows.", "error");
                return;
            }
            button.disabled = true;
            try {
                progress = ensureProgress("importProgress", "importStatus");
                const form = new FormData();
                form.append("file", currentFile, currentFile.name);
                const headers = authHeaders();
                if (!headers.Authorization) throw new Error("Your BackOffice login token could not be found. Please sign in again.");
                updateProgress(progress, 0, `Preparing ${definitions[selected].label} import...`);
                const xhr = await xhrRequest({
                    url: `${API_BASE_URL}/api/data-transfer/import/${encodeURIComponent(apiType(selected))}`,
                    method: "POST",
                    headers,
                    body: form,
                    onUpload: (percent, known) => updateProgress(progress, percent, known ? `Uploading ${currentFile.name}...` : "Uploading file..."),
                    onProcessing: () => updateProgress(progress, 100, "File uploaded. API is validating and saving records...", true)
                });
                let result = {};
                try { result = JSON.parse(xhr.responseText || "{}"); } catch { }
                if (result.success === false) throw new Error(result.message || "The API could not import this file.");
                updateProgress(progress, 100, "Import completed successfully.");
                setStatus(result.message || `Successfully imported ${previewRows.length - 1} records.`, "success");
            } catch (error) {
                setStatus(error.message || "Import failed. Please check the API response.", "error");
                if (progress) {
                    progress.label.textContent = "Import failed.";
                    progress.value.textContent = "!";
                    progress.fill.style.width = "100%";
                    progress.fill.style.background = "#b42318";
                }
            } finally {
                button.disabled = false;
            }
        });
    }

})();