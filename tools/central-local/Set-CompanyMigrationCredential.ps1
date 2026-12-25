#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1, [ulong]::MaxValue)][ulong]$CompanyId,
    [Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][ValidateRange(1, 65535)][int]$Port,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_]{1,64}$')][string]$Database,
    [Parameter(Mandatory)][PSCredential]$Credential
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The credential must be enrolled on Windows.' }
if ([Uri]::CheckHostName($Server) -eq [UriHostNameType]::Unknown) { throw 'Invalid company server.' }
if ($Credential.UserName -notmatch '^[A-Za-z0-9_]{1,32}$' -or $Credential.UserName -eq 'root' -or
    $Credential.Password.Length -eq 0) { throw 'Use a dedicated migration account.' }

$directory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'BackOffice/CompanyMigrationCredentials'
$path = Join-Path $directory ($CompanyId.ToString([cultureinfo]::InvariantCulture) + '.dpapi')
$payload = @{
    CompanyId = $CompanyId
    Server = $Server
    Port = $Port
    Database = $Database
    Username = $Credential.UserName
    Password = $Credential.GetNetworkCredential().Password
}
$bytes = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress))
try {
    $protected = [Security.Cryptography.ProtectedData]::Protect(
        $bytes, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    [void][IO.Directory]::CreateDirectory($directory)
    $temp = Join-Path $directory ([guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllBytes($temp, $protected)
        [IO.File]::Move($temp, $path, $true)
    }
    finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
}
finally {
    [Array]::Clear($bytes)
    $payload.Clear()
}
Write-Output "Protected migration credential enrolled for company $CompanyId."
