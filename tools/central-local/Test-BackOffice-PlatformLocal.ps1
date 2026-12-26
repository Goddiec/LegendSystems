#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Email)

$ErrorActionPreference = 'Stop'
$api = 'https://localhost:7261/api/central-admin'
$web = 'https://localhost:7055'
$session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()

function Check-Request([string]$Path, [int]$Status, $Body, $Cookies, [hashtable]$Headers) {
    $request = @{
        Uri = "$api/$Path"; NoProxy = $true; SkipHttpErrorCheck = $true; TimeoutSec = 10
        Headers = $Headers; WebSession = $Cookies
    }
    if ($null -ne $Body) {
        $request.Method = 'POST'
        $request.ContentType = 'application/json'
        $request.Body = ConvertTo-Json -InputObject $Body -Compress
    }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -ne $Status) { throw "$Path returned HTTP $($response.StatusCode), expected $Status." }
    "$Path HTTP $Status" | Write-Host
    return $response
}

$headers = @{Origin=$web; 'X-BackOffice-Central'='1'}
$null = Check-Request 'dashboard' 401 $null $session $headers
$password = Read-Host 'Enter the enrolled platform password privately' -AsSecureString
$totp = Read-Host 'Enter a current authenticator code privately' -AsSecureString
$body = @{
    Email = $Email
    Password = [pscredential]::new('platform', $password).GetNetworkCredential().Password
    Code = [pscredential]::new('platform', $totp).GetNetworkCredential().Password
}
try {
    $result = Check-Request 'login' 200 $body $session $headers
    if (($result.Content | ConvertFrom-Json).status -ne 'Success') {
        throw 'The account must already have an enabled authenticator.'
    }
} finally {
    $body.Clear()
    $password.Dispose()
    $totp.Dispose()
}
$cookie = $session.Cookies.GetCookies([uri]"$api/me")['__Secure-BackOfficePlatform']
if (!$cookie -or !$cookie.Secure -or !$cookie.HttpOnly -or $cookie.Path -ne '/api/central-admin') {
    throw 'The platform cookie did not meet the local security requirements.'
}
try {
    $profile = Check-Request 'me' 200 $null $session $headers
    $owner = ($profile.Content | ConvertFrom-Json).owner
    $null = Check-Request 'dashboard' 200 $null $session $headers
    $null = Check-Request 'directory/companies' 200 $null $session $headers
    $null = Check-Request 'directory/audit' 200 $null $session $headers
    $null = Check-Request 'directory/admins' $(if ($owner) {200} else {403}) $null $session $headers
    $negative = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $negative.Cookies.Add([uri]"$api/logout", $cookie)
    $null = Check-Request 'logout' 403 @{} $negative @{Origin=$web}
    $negative = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $negative.Cookies.Add([uri]"$api/logout", $cookie)
    $null = Check-Request 'logout' 403 @{} $negative @{Origin=$web; 'X-BackOffice-Central'='1'; 'X-Company'='demo'}
} finally {
    $null = Check-Request 'logout' 204 @{} $session $headers
}
$null = Check-Request 'dashboard' 401 $null $session $headers
'Real local platform login, dashboard, directory, audit and guard checks passed.'
