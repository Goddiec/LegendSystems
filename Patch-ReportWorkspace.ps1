param([string]$Path = '.\LegendSystems.Web\wwwroot\js\report-workspace-integration.js')
$ErrorActionPreference = 'Stop'
$Path = (Resolve-Path $Path).Path
$s = [IO.File]::ReadAllText($Path)
if ($s.Contains('SalesByCategoryGpReport')) { throw 'Already patched or partially patched; inspect the file.' }
function Replace-Once([string]$Old,[string]$New) {
    if ([regex]::Matches($script:s,[regex]::Escape($Old)).Count -ne 1) { throw "Expected exactly one anchor: $Old" }
    $script:s = $script:s.Replace($Old,$New)
}
Replace-Once '    if (!modulePage) {' @'
    const categoryGpFrame = document.getElementById("salesByCategoryGPDialogFrame");
    const categoryGpDialog = document.getElementById("salesByCategoryGPDialog") || categoryGpFrame?.closest("dialog");

    if (!modulePage) {
'@
Replace-Once '"SalesByItemReport", "SupplierInvoiceDocumentsReport", "LedgerAccountListingReport",' '"SalesByItemReport", "SalesByCategoryGpReport", "SupplierInvoiceDocumentsReport", "LedgerAccountListingReport",'
Replace-Once '"CashMovementReport", "InvoiceDocumentsReport", "SalesByItemReport",' '"CashMovementReport", "InvoiceDocumentsReport", "SalesByItemReport", "SalesByCategoryGpReport",'
Replace-Once '        if (data.type === "BACKOFFICE_SALES_BY_ITEM_SUBMIT") {' @'
        if (data.report === "sales-by-category-gp" &&
            ["report-dialog:submit", "report-dialog:cancel", "report-dialog:close"].includes(data.type)) {
            if (!categoryGpFrame || event.source !== categoryGpFrame.contentWindow) return;
            const payload = data.payload || {};
            closeCriteria(categoryGpDialog, categoryGpFrame);
            if (data.type === "report-dialog:submit")
                openReport("SalesByCategoryGpReport", payload, payload.printTo || "screen");
            return;
        }

        if (data.type === "BACKOFFICE_SALES_BY_ITEM_SUBMIT") {
'@
Copy-Item $Path "$Path.category-gp.bak"
[IO.File]::WriteAllText($Path,$s,[Text.UTF8Encoding]::new($false))
Write-Host 'Report workspace updated successfully.'
