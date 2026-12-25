#Requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$api = 'https://localhost:7261/api/central-auth'
$setup = Join-Path $PSScriptRoot 'BackOffice-CentralLocal.ps1'
$email = 'smoke-' + [Guid]::NewGuid().ToString('N') + '@example.test'
$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
$session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
$approved = $false

function Check([string]$Route, [int]$Expected, [hashtable]$Body, [string]$Method = 'POST',
        [switch]$OtherCompany, [switch]$WithoutCsrf, [string]$Label = $Route) {
    $headers = @{ Origin = 'https://localhost:7055'; 'X-BackOffice-Central' = '1' }
    $requestSession = $session
    # Invoke-WebRequest persists headers in its session, not just cookies.
    if ($OtherCompany -or $WithoutCsrf) {
        $requestSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    }
    if ($OtherCompany) { $headers['X-Company'] = 'demo' }
    if ($WithoutCsrf) { $headers.Remove('X-BackOffice-Central') }
    $request = @{
        Uri = "$api/$Route"; Method = $Method; Headers = $headers; WebSession = $requestSession
        NoProxy = $true; TimeoutSec = 10; SkipHttpErrorCheck = $true
    }
    if ($Method -eq 'POST') {
        $request.ContentType = 'application/json'
        $request.Body = if ($Body) { $Body | ConvertTo-Json -Compress } else { '{}' }
    }
    $result = Invoke-WebRequest @request
    if ($result.StatusCode -ne $Expected) { throw "$Label returned HTTP $($result.StatusCode), expected $Expected." }
    Write-Host "$Label (HTTP $Expected)."
    return $result
}

try {
    $user = @{ Email = $email; Password = $password }
    $registration = @{
        FirstName = 'Smoke'; LastName = 'Fixture'; Email = $email; PhoneNumber = '0123456789'
        Password = $password; ConfirmPassword = $password
    }
    $null = Check 'register' 403 $registration -OtherCompany -Label 'Cross-company registration request rejected'
    $null = Check 'register' 202 $registration -Label 'Registration accepted'
    $verification = & $setup -Action ReadMail -Email $email
    if ($verification -notmatch '\A[0-9]{6}\z') { throw 'The encrypted mailbox did not return a verification code.' }
    Write-Host 'Verification code retrieved from the encrypted local mailbox.'
    $null = Check 'verify-email' 200 @{ Email = $email; Code = $verification }
    $verification = $null
    $pending = Check 'login' 403 $user -Label 'Sign-in denied before account approval'
    if (($pending.Content | ConvertFrom-Json).status -ne 'PendingApproval') { throw 'Verified account was not pending approval.' }
    & $setup -Action Approve -Email $email
    $approved = $true
    $null = Check 'login' 200 $user
    $cookies = $session.Cookies.GetCookies([uri]"$api/me")
    foreach ($name in '__Secure-BackOfficeCentral','__Secure-BackOfficeRefresh') {
        if (!$cookies[$name] -or !$cookies[$name].Secure -or !$cookies[$name].HttpOnly -or
            $cookies[$name].Path -ne '/api/central-auth') { throw 'Central session cookie protections were missing.' }
    }
    $identity = Check 'me' 200 -Method GET
    if (($identity.Content | ConvertFrom-Json).hasCompany) { throw 'New test account unexpectedly has company access.' }
    $null = Check 'logout' 403 -WithoutCsrf -Label 'Request without CSRF header rejected'
    $refreshBefore = $cookies['__Secure-BackOfficeRefresh'].Value
    $null = Check 'refresh' 200
    $rotated = $session.Cookies.GetCookies([uri]"$api/me")['__Secure-BackOfficeRefresh']
    if (!$rotated -or $rotated.Value -ceq $refreshBefore) { throw 'The refresh credential did not rotate.' }
    Write-Host 'Refresh credential rotated.'
    $refreshBefore = $null
    $null = Check 'logout' 204
    $null = Check 'me' 401 -Method GET -Label 'Session rejected after logout'
} finally {
    if ($approved) { & $setup -Action Suspend -Email $email }
}
