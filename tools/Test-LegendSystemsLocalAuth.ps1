#Requires -Version 5.1
# Run under Windows PowerShell. No database, API or real User Secrets are used.
$ErrorActionPreference = 'Stop'
$previous = $env:LOCALAPPDATA
$root = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N'))
$setup = Join-Path $PSScriptRoot 'Setup-LegendSystemsDevelopment.ps1'
$values = @{}
function dotnet {
    $global:LASTEXITCODE = 0
    if ($args[1] -eq 'list') {
        '//BEGIN'
        ConvertTo-Json $values
        '//END'
    } elseif ($args[1] -eq 'set') {
        $item = ($input | ConvertFrom-Json).PSObject.Properties
        foreach ($property in $item) { $values[$property.Name] = $property.Value }
    } else { throw 'Unexpected dotnet command' }
}
try {
    $env:LOCALAPPDATA = $root
    $password = 'synthetic;quoted"password'
    & $setup -MySqlPassword $password -GenerateSecrets
    $settings = New-Object System.Data.Common.DbConnectionStringBuilder
    $settings.psbase.ConnectionString = $values['ConnectionStrings:DefaultConnection']
    if ($settings['Password'] -cne $password) { throw 'Connection password did not round trip.' }
    $key = $values['CentralRegistration:OtpKey']
    $jwt = $values['Jwt:Key']
    $file = Join-Path $root 'LegendSystems\CentralAuth-Testing\otp.dpapi'
    if (!(Test-Path $file)) { throw 'Missing Legend Systems OTP file.' }
    Move-Item $file "$file.original"
    & $setup -RepairLocalAuth
    $protected = [IO.File]::ReadAllText($file)
    $secret = ConvertTo-SecureString $protected
    if ([Net.NetworkCredential]::new('', $secret).Password -cne $key) { throw 'OTP key mismatch.' }
    & $setup -RepairLocalAuth
    if ($values['Jwt:Key'] -cne $jwt -or [IO.File]::ReadAllText($file) -cne $protected -or
        $values['CentralSessions:Enabled'] -ne 'true') { throw 'Repair was not idempotent.' }
    $values['CentralRegistration:OtpKey'] = [Convert]::ToBase64String((New-Object byte[] 32))
    try { & $setup -RepairLocalAuth; throw 'Conflict accepted.' }
    catch { if ($_.Exception.Message -notlike 'Local OTP key conflict*') { throw } }
    Write-Host 'Passed local OTP initialization, repair, preservation and conflict checks.'
} finally {
    $env:LOCALAPPDATA = $previous
    if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
