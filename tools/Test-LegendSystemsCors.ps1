#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ApiOrigin = "https://localhost:7361",
    [string]$WebOrigin = "https://localhost:7155",
    [string]$PosOrigin = "https://localhost:7115"
)

$ErrorActionPreference = "Stop"

function Test-Preflight([string]$Origin) {
    $output = & curl.exe -k -i -X OPTIONS "$ApiOrigin/api/central-auth/login" `
        -H "Origin: $Origin" `
        -H "Access-Control-Request-Method: POST" `
        -H "Access-Control-Request-Headers: content-type,x-backoffice-central"
    $text = ($output | Out-String)
    Write-Host $text
    if ($text -notmatch "HTTP/1\.[01] 204") { throw "Preflight for $Origin did not return 204." }
    if ($text -notmatch [regex]::Escape("Access-Control-Allow-Origin: $Origin")) { throw "Preflight for $Origin is missing Access-Control-Allow-Origin." }
    if ($text -notmatch "Access-Control-Allow-Credentials: true") { throw "Preflight for $Origin is missing Access-Control-Allow-Credentials." }
    if ($text -notmatch "Access-Control-Allow-Methods:.*POST") { throw "Preflight for $Origin is missing POST in Access-Control-Allow-Methods." }
    if ($text -notmatch "Access-Control-Allow-Headers:.*(?i)content-type") { throw "Preflight for $Origin is missing Content-Type in Access-Control-Allow-Headers." }
    if ($text -notmatch "Access-Control-Allow-Headers:.*(?i)x-backoffice-central") { throw "Preflight for $Origin is missing X-BackOffice-Central in Access-Control-Allow-Headers." }
}

Test-Preflight $WebOrigin
Test-Preflight $PosOrigin
Write-Host "Legend Systems CORS preflight succeeded for ERP and POS origins."
