#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$MySqlServer = "127.0.0.1",
    [int]$MySqlPort = 3306,
    [string]$MySqlUser = "legend_systems_app",
    [string]$MySqlPassword,
    [switch]$GenerateSecrets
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
    & dotnet user-secrets set $Key $Value --project $apiProject | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not store $Key in Legend Systems User Secrets."
    }
}

if ([string]::IsNullOrWhiteSpace($MySqlPassword)) {
    $secure = Read-Host "Enter the isolated Legend Systems MySQL password" -AsSecureString
    $MySqlPassword = [Runtime.InteropServices.Marshal]::PtrToStringAuto(
        [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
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

$connection = "Server=$MySqlServer;Port=$MySqlPort;Database=backoffice_auth;User ID=$MySqlUser;Password=$MySqlPassword;SslMode=Preferred"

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
