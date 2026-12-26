#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$MySqlServer = "127.0.0.1",
    [int]$MySqlPort = 3306,
    [string]$MySqlUser = "legend_systems_app",
    [string]$MySqlPassword,
    [switch]$GenerateSecrets,
    [switch]$RepairLocalAuth
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$apiProject = Join-Path $repoRoot "LegendSystems.API\LegendSystems.API.csproj"

if (-not (Test-Path -LiteralPath $apiProject)) {
    throw "LegendSystems.API.csproj was not found. Run this script from the Legend Systems repository."
}

function New-RandomBytes([int]$Length) {
    $bytes = New-Object byte[] $Length
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    return $bytes
}

function Set-Secret([string]$Key, [string]$Value) {
    # Use stdin to preserve quoted connection strings and keep secrets off the process command line.
    $OutputEncoding = New-Object Text.UTF8Encoding($false)
    @{ $Key = $Value } | ConvertTo-Json -Compress | dotnet user-secrets set --project $apiProject | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not store $Key in Legend Systems User Secrets."
    }
}

function Install-LocalOtp([string]$Key) {
    if ($env:OS -ne 'Windows_NT') { throw "Local OTP protection requires Windows under the API user's account." }
    if ([Convert]::FromBase64String($Key).Length -ne 32) { throw "CentralRegistration:OtpKey must encode 32 bytes." }
    $directory = Join-Path $env:LOCALAPPDATA 'LegendSystems\CentralAuth-Testing'
    $path = Join-Path $directory 'otp.dpapi'
    [void][IO.Directory]::CreateDirectory($directory)
    Add-Type -AssemblyName System.Security
    $scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
    if ([IO.File]::Exists($path)) {
        $hex = [IO.File]::ReadAllText($path).Trim()
        if ($hex -notmatch '^(?:[0-9a-f]{2})+$') { throw "Invalid local OTP file. Existing file preserved." }
        [byte[]]$blob = for ($i = 0; $i -lt $hex.Length; $i += 2) { [Convert]::ToByte($hex.Substring($i, 2), 16) }
        $bytes = [Security.Cryptography.ProtectedData]::Unprotect($blob, $null, $scope)
        if ([Text.Encoding]::Unicode.GetString($bytes) -cne $Key) { throw "Local OTP key conflict. Existing keys preserved." }
        return
    }
    $blob = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::Unicode.GetBytes($Key), $null, $scope)
    $hex = [BitConverter]::ToString($blob).Replace('-', '')
    $stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew)
    try { $stream.Write([Text.Encoding]::ASCII.GetBytes($hex), 0, $hex.Length) }
    finally { $stream.Dispose() }
}

if ($RepairLocalAuth) {
    if ($GenerateSecrets) { throw "Repair does not rotate secrets." }
    $lines = & dotnet user-secrets list --json --project $apiProject
    if ($LASTEXITCODE -ne 0) { throw "Could not read Legend Systems API User Secrets." }
    $json = ($lines | Where-Object { $_ -notmatch '^\s*//' }) -join [Environment]::NewLine
    try { $existing = ConvertFrom-Json -InputObject $json }
    catch { throw "Could not parse Legend Systems API User Secrets." }
    if (!$existing.'CentralRegistration:OtpKey') { throw "Missing CentralRegistration:OtpKey in Legend Systems API User Secrets." }
    Install-LocalOtp $existing.'CentralRegistration:OtpKey'
    Set-Secret "CentralSessions:Enabled" "true"
    Set-Secret "CentralAuth:UseLocalCredentials" "true"
    Write-Host "Legend Systems local OTP protection verified. Existing credentials preserved."
    return
}

if ([string]::IsNullOrWhiteSpace($MySqlPassword)) {
    $secure = Read-Host "Enter the isolated Legend Systems MySQL password" -AsSecureString
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { $MySqlPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}

if ([string]::IsNullOrWhiteSpace($MySqlPassword)) {
    throw "A Legend Systems MySQL password is required. Do not reuse IQora credentials."
}

$jwtKey = if ($GenerateSecrets) { [Convert]::ToBase64String((New-RandomBytes 48)) } else { Read-Host "Enter a new Legend Systems JWT signing key of at least 32 bytes" }
$cryptoKey = if ($GenerateSecrets) { [Convert]::ToBase64String((New-RandomBytes 32)).Substring(0, 32) } else { Read-Host "Enter a new Legend Systems encryption key of 16, 24, or 32 bytes" }
$otpKey = if ($GenerateSecrets) { [Convert]::ToBase64String((New-RandomBytes 32)) } else { Read-Host "Enter a new Legend Systems OTP key as Base64 for 32 bytes" }

if ([Text.Encoding]::UTF8.GetByteCount($jwtKey) -lt 32) {
    throw "Jwt:Key must be at least 32 bytes."
}
if ([Text.Encoding]::UTF8.GetByteCount($cryptoKey) -notin 16, 24, 32) {
    throw "Security:CryptoKey must be 16, 24, or 32 bytes."
}

$settings = New-Object System.Data.Common.DbConnectionStringBuilder
$settings['Server'] = $MySqlServer
$settings['Port'] = $MySqlPort
$settings['Database'] = 'backoffice_auth'
$settings['User ID'] = $MySqlUser
$settings['Password'] = $MySqlPassword
$settings['SslMode'] = 'Preferred'
$connection = $settings.ConnectionString
Install-LocalOtp $otpKey

Set-Secret "ConnectionStrings:DefaultConnection" $connection
Set-Secret "Security:CryptoKey" $cryptoKey
Set-Secret "Jwt:Key" $jwtKey
Set-Secret "Jwt:Issuer" "LegendSystemsAPI"
Set-Secret "Jwt:Audience" "LegendSystemsERP"
Set-Secret "CentralRegistration:OtpKey" $otpKey
Set-Secret "CentralSessions:Enabled" "true"
Set-Secret "CentralSessions:AllowedOrigins:0" "https://localhost:7155"
Set-Secret "CentralSessions:AllowedOrigins:1" "https://localhost:7115"
Set-Secret "Cors:AllowedOrigins:0" "https://localhost:7155"
Set-Secret "Cors:AllowedOrigins:1" "https://localhost:7115"
Set-Secret "Cors:AllowedOrigins:2" "http://localhost:7155"
Set-Secret "Cors:AllowedOrigins:3" "http://localhost:7115"
Set-Secret "Migrations:AutoApply" "false"
Set-Secret "CentralAuthMigrations:Enabled" "false"
Set-Secret "CentralAuth:UseLocalCredentials" "true"

Write-Host "Legend Systems development secrets were stored in the local User Secrets store for LegendSystems.API."
Write-Host "JWT issuer: LegendSystemsAPI"
Write-Host "JWT audience: LegendSystemsERP"
Write-Host "Database schema remains backoffice_auth inside the isolated Legend Systems MySQL server."
Write-Host "Automatic migrations remain disabled. Apply migrations only after confirming the target is not an IQora database."
