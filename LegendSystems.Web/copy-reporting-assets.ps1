$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$modules = Join-Path $root "node_modules"
$lib = Join-Path $root "wwwroot/lib"

if (!(Test-Path $modules)) {
    throw "node_modules was not found. Run npm install in the folder containing package.json first."
}

function Copy-Asset([string]$source, [string]$destination) {
    $sourcePath = Join-Path $modules $source
    if (!(Test-Path $sourcePath)) { throw "Required DevExpress asset not found: $sourcePath" }
    $destinationPath = Join-Path $lib $destination
    $destinationDirectory = Split-Path -Parent $destinationPath
    New-Item -ItemType Directory -Force -Path $destinationDirectory | Out-Null
    Copy-Item $sourcePath $destinationPath -Force
}

Copy-Asset "jquery/dist/jquery.min.js" "jquery/jquery.min.js"
Copy-Asset "jquery-ui-dist/jquery-ui.min.js" "jquery-ui/jquery-ui.min.js"
Copy-Asset "jquery-ui-dist/jquery-ui.min.css" "jquery-ui/jquery-ui.min.css"
Copy-Asset "knockout/build/output/knockout-latest.js" "knockout/knockout-latest.js"

Copy-Asset "cldrjs/dist/cldr.js" "cldr/cldr.js"
Copy-Asset "cldrjs/dist/cldr/event.js" "cldr/cldr-event.js"
Copy-Asset "cldrjs/dist/cldr/supplemental.js" "cldr/cldr-supplemental.js"
Copy-Asset "cldrjs/dist/cldr/unresolved.js" "cldr/cldr-unresolved.js"

Copy-Asset "globalize/dist/globalize.js" "globalize/globalize.js"
Copy-Asset "globalize/dist/globalize/message.js" "globalize/globalize-message.js"
Copy-Asset "globalize/dist/globalize/number.js" "globalize/globalize-number.js"
Copy-Asset "globalize/dist/globalize/currency.js" "globalize/globalize-currency.js"
Copy-Asset "globalize/dist/globalize/date.js" "globalize/globalize-date.js"

Copy-Asset "devextreme/dist/js/dx.all.js" "devextreme/dx.all.js"
Copy-Asset "devextreme/dist/css/dx.common.css" "devextreme/dx.common.css"
Copy-Asset "devextreme/dist/css/dx.light.css" "devextreme/dx.light.css"

Copy-Asset "@devexpress/analytics-core/dist/js/dx-analytics-core.js" "analytics/dx-analytics-core.js"
Copy-Asset "@devexpress/analytics-core/dist/css/dx-analytics.common.css" "analytics/dx-analytics.common.css"
Copy-Asset "@devexpress/analytics-core/dist/css/dx-analytics.light.css" "analytics/dx-analytics.light.css"

Copy-Asset "devexpress-reporting/dist/js/dx-webdocumentviewer.js" "reporting/dx-webdocumentviewer.js"
Copy-Asset "devexpress-reporting/dist/css/dx-webdocumentviewer.css" "reporting/dx-webdocumentviewer.css"

Write-Host "DevExpress Reporting client assets copied to wwwroot/lib." -ForegroundColor Green
