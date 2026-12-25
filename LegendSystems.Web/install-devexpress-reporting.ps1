$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$analyticsJs = Join-Path $root 'node_modules/@devexpress/analytics-core/dist/js'
$analyticsCss = Join-Path $root 'node_modules/@devexpress/analytics-core/dist/css'
$reportingJs = Join-Path $root 'node_modules/devexpress-reporting/dist/js'
$reportingCss = Join-Path $root 'node_modules/devexpress-reporting/dist/css'

$targetAnalytics = Join-Path $root 'wwwroot/lib/analytics'
$targetReporting = Join-Path $root 'wwwroot/lib/reporting'
New-Item -ItemType Directory -Force -Path $targetAnalytics, $targetReporting | Out-Null

$files = @(
    @{ Source = (Join-Path $analyticsJs 'dx-querybuilder.js'); Target = $targetReporting },
    @{ Source = (Join-Path $reportingJs 'dx-reportdesigner.js'); Target = $targetReporting },
    @{ Source = (Join-Path $analyticsCss 'dx-querybuilder.css'); Target = $targetReporting },
    @{ Source = (Join-Path $reportingCss 'dx-reportdesigner.css'); Target = $targetReporting }
)

foreach ($file in $files) {
    if (-not (Test-Path $file.Source)) {
        throw "Required DevExpress file was not found: $($file.Source). Confirm the installed npm package version is 22.1.15."
    }
    Copy-Item $file.Source $file.Target -Force
}

Write-Host 'Designer and Query Builder files copied.' -ForegroundColor Green
Write-Host 'Existing dx-analytics-core.js and dx-webdocumentviewer.js were retained.'
