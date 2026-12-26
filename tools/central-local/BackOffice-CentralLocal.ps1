#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Plan','Verify','Provision','ReadMail','Approve','Suspend','Owner','UpgradeAdmin','UpgradeEmailOtp','UpgradeCompanyRegistry','UpgradeCompanyProvisioning','UpgradeCompanySessions','ConfigureCompanyProvisioning','AuthorizeEmailOtp','RequireAuthenticator','ConfigureLiveSmtp','InitializeOwnerGmail','ApproveSmtpEndpoint','ConfigurePlatformOtp','ResetOwnerOtpSends')]
    [string]$Action = 'Plan',
    [string]$Email,
    [ValidateSet('Verification','Recovery','PlatformEnrollment','PlatformCode')] [string]$MailKind = 'Verification',
    [switch]$ApplyApprovedMigrations,
    [switch]$LiveEmailApproved
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$settings = Join-Path $env:LOCALAPPDATA 'BackOffice/CentralAuth-Testing'
$otpFile = Join-Path $settings 'otp.dpapi'
$mysql = Join-Path $env:ProgramFiles 'MySQL/MySQL Server 8.0/bin/mysql.exe'
$migrations = @(Get-ChildItem -LiteralPath (Join-Path $root 'LegendSystems.API/Database/AuthMigrations') -Filter 'V*.sql' | Sort-Object Name)

function Invoke-LocalMySql([pscredential]$Credential, [string]$Sql, [switch]$Central) {
    $start = [Diagnostics.ProcessStartInfo]::new($mysql)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in '--no-defaults','--protocol=TCP','--host=127.0.0.1',('--port=' + (Read-LocalInstallation).Port),
            '--connect-timeout=5','--batch','--skip-column-names',("--user=" + $Credential.UserName)) {
        $start.ArgumentList.Add($arg)
    }
    if ($Central) { $start.ArgumentList.Add('--database=backoffice_auth') }
    $start.Environment['MYSQL_PWD'] = $Credential.GetNetworkCredential().Password
    $start.Environment['MYSQL_TEST_LOGIN_FILE'] = Join-Path $settings 'unused-client-login-path'
    $process = [Diagnostics.Process]::Start($start)
    $start.Environment.Remove('MYSQL_PWD') | Out-Null
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $process.StandardInput.WriteLine($Sql)
        $process.StandardInput.Close()
        $process.WaitForExit()
        $diagnostic = [regex]::Match($errors.GetAwaiter().GetResult(), 'ERROR \d+').Value
        if ($process.ExitCode -ne 0) { throw "Local MySQL action failed. $diagnostic" }
        $output.GetAwaiter().GetResult().Trim()
    } finally { $process.Dispose() }
}

function Read-LocalInstallation {
    $raw = $env:ConnectionStrings__DefaultConnection
    if ([string]::IsNullOrWhiteSpace($raw)) {
        throw 'Set ConnectionStrings__DefaultConnection from the secure installation configuration before using this local maintenance tool.'
    }
    $options = [System.Data.Common.DbConnectionStringBuilder]::new()
    try { $options.ConnectionString = $raw }
    catch { throw 'DefaultConnection is invalid.' }
    $server = [string]$options['Server']
    $port = if ($options.ContainsKey('Port')) { [int]$options['Port'] } else { 3306 }
    if ($server -notin '127.0.0.1','localhost' -or ($port -lt 1 -or $port -gt 65535)) {
        throw 'This local maintenance tool requires a valid configured loopback MySQL endpoint.'
    }
    return [pscustomobject]@{ Options = $options; Port = $port }
}

function Read-Admin {
    $options = (Read-LocalInstallation).Options
    $username = [string]$options['User ID']
    if ([string]::IsNullOrWhiteSpace($username) -or [string]::IsNullOrEmpty([string]$options['Password'])) {
        throw 'DefaultConnection must provide the existing MySQL user ID and password.'
    }
    return [pscredential]::new($username, (ConvertTo-SecureString ([string]$options['Password']) -AsPlainText -Force))
}

function Save-Private([string]$Value, [string]$Path) {
    $cipher = ConvertFrom-SecureString (ConvertTo-SecureString $Value -AsPlainText -Force)
    $stage = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($stage,$cipher)
        [IO.File]::Move($stage,$Path,$true)
    } finally { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage } }
}

function Confirm-LocalSchema([pscredential]$Credential) {
    $marker = Invoke-LocalMySql $Credential "SELECT setting_value FROM tblsystemsettings WHERE setting_key='local_testing_fixture';" -Central
    if ($marker -ne '1') { throw 'This is not the designated local central testing schema.' }
}

function Get-CentralBackupInventory([pscredential]$Credential) {
    Invoke-LocalMySql $Credential @'
SELECT 'TABLE', TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA='backoffice_auth' AND TABLE_TYPE='BASE TABLE'
UNION ALL SELECT 'VIEW', TABLE_NAME FROM information_schema.VIEWS WHERE TABLE_SCHEMA='backoffice_auth'
UNION ALL SELECT 'TRIGGER', TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA='backoffice_auth'
UNION ALL SELECT ROUTINE_TYPE, ROUTINE_NAME FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA='backoffice_auth'
UNION ALL SELECT 'EVENT', EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA='backoffice_auth';
'@ -Central
}

function Assert-CentralBackup([string]$Path, [string]$Inventory) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'mysqldump did not create a backup file.' }
    $bytes = (Get-Item -LiteralPath $Path).Length
    if ($bytes -eq 0) { throw 'mysqldump created an empty backup file (0 bytes).' }
    $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($entry in ($Inventory -split '\r?\n')) {
        $kind, $name = $entry -split [char]9, 2
        if (!$name -or $name -notmatch '^[A-Za-z0-9_]+$') { throw 'Unexpected central backup inventory identifier.' }
        $identifier = [regex]::Escape(([char]96 + $name + [char]96))
        if ($kind -eq 'TABLE') {
            $expected.Add("table $name", "^CREATE TABLE $identifier\s*\(")
            $expected.Add("table data section $name", "^-- Dumping data for table $identifier\s*$")
        } else {
            $expected.Add("$kind $name", "^(?!INSERT\b).*?\b$kind\s+(?:$identifier|$name)(?=\s|\(|\*/|$)")
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $last = ''
    $reader = [IO.StreamReader]::new($Path, [Text.UTF8Encoding]::new($false, $true), $false)
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            if (!$line.Trim()) { continue }
            $last = $line
            if ($line.StartsWith('USE ' + [char]96)) {
                if ($line -cne ('USE ' + [char]96 + 'backoffice_auth' + [char]96 + ';')) {
                    throw 'The backup contains an unexpected database target.'
                }
                $null = $seen.Add('schema')
            }
            foreach ($item in $expected.GetEnumerator()) {
                if (!$seen.Contains($item.Key) -and $line -cmatch $item.Value) { $null = $seen.Add($item.Key) }
            }
        }
    } catch [Text.DecoderFallbackException] {
        throw "Backup is not valid UTF-8 ($bytes bytes)."
    } finally { $reader.Dispose() }

    if ($last -notmatch '^-- Dump completed on\s+\S') {
        throw "Backup is missing its final mysqldump completion marker ($bytes bytes)."
    }
    $missing = @($expected.Keys | Where-Object { !$seen.Contains($_) })
    if (!$seen.Contains('schema')) { $missing += 'schema selection' }
    if ($missing.Count) { throw "Backup is incomplete ($bytes bytes). Missing: $($missing -join ', ')." }
    $bytes
}

function Backup-LocalCentralSchema([pscredential]$Credential, [int]$NextVersion = 5) {
    $dump = Join-Path (Split-Path -Parent $mysql) 'mysqldump.exe'
    if (!(Test-Path -LiteralPath $dump -PathType Leaf)) { throw "MySQL mysqldump not found at $dump." }
    $versionOutput = & $dump --no-defaults --version
    if ($LASTEXITCODE -ne 0 -or $versionOutput -notmatch '\bVer (8\.0\.\d+)\b') {
        throw "Unable to confirm a MySQL 8.0 mysqldump client at $dump."
    }
    Write-Host "Using mysqldump $($Matches[1]) at $dump."
    $inventory = Get-CentralBackupInventory $Credential
    $directory = Join-Path $settings 'Backups'
    try {
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        $backup = Join-Path $directory ("backoffice_auth-before-V00$NextVersion-" + [Guid]::NewGuid().ToString('N') + '.sql')
        $partial = "$backup.partial"
        [IO.File]::Open($partial, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write).Dispose()
    } catch [UnauthorizedAccessException], [IO.IOException] {
        throw "Cannot create the backup file under $directory ($($_.Exception.GetType().Name))."
    }
    $start = [Diagnostics.ProcessStartInfo]::new($dump)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardError = $true
    foreach ($arg in '--no-defaults','--protocol=TCP','--host=127.0.0.1',('--port=' + (Read-LocalInstallation).Port),
            '--single-transaction','--quick','--routines','--events','--triggers','--set-gtid-purged=OFF',
            '--no-tablespaces','--skip-column-statistics','--dump-date','--default-character-set=utf8mb4','--hex-blob',
            '--databases','backoffice_auth',("--user=" + $Credential.UserName),("--result-file=" + $partial)) {
        $start.ArgumentList.Add($arg)
    }
    $start.Environment['MYSQL_PWD'] = $Credential.GetNetworkCredential().Password
    $start.Environment['MYSQL_TEST_LOGIN_FILE'] = Join-Path $settings 'unused-client-login-path'
    $process = $null
    try {
        $process = [Diagnostics.Process]::Start($start)
        $start.Environment.Remove('MYSQL_PWD') | Out-Null
        $stderr = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        $size = if (Test-Path -LiteralPath $partial -PathType Leaf) { (Get-Item -LiteralPath $partial).Length } else { 0 }
        if ($process.ExitCode -ne 0 -or $stderr -match '\[ERROR\]|\bGot error:') {
            $detail = switch -Regex ($stderr) {
                'unknown (?:variable|option)' { 'Client rejected a command-line option.'; break }
                'Access denied|privilege' { 'MySQL denied authentication or required backup privileges.'; break }
                "Can't connect|Lost connection" { 'MySQL connection failed or was interrupted.'; break }
                'Permission denied|Cannot create|Could not create|Error writing|No space' { 'Backup output could not be created or written.'; break }
                default { 'No recognized diagnostic; raw stderr withheld.' }
            }
            $number = [regex]::Match($stderr, '(?:Got error:\s*|errno\s*[=:]?\s*)(\d{1,5})')
            if ($number.Success) { $detail += " Error number $($number.Groups[1].Value)." }
            throw "mysqldump exit code $($process.ExitCode); output $size bytes. $detail"
        }
        $size = Assert-CentralBackup $partial $inventory
        [IO.File]::Move($partial, $backup)
        Write-Host "Verified backup contents ($size bytes), including the local schema, tables and triggers."
    } finally {
        $start.Environment.Remove('MYSQL_PWD') | Out-Null
        if ($process) { $process.Dispose() }
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
    }
    $backup
}

function Confirm-CentralIntegrity([pscredential]$Credential, [int]$Version) {
    $tables = 'tblusers,tblcompanies,tblusercompanies,tblroles,tbluserroles,tblemailverification,tblpasswordreset,' +
              'tblrefreshtokens,tblusersessions,tblauthenticationaudit,tblcompanyprovisioning,tblsystemsettings,' +
              'tblplatformmfa,tblplatformrecovery'
    if ($Version -ge 5) { $tables += ',tblplatformemailmfa' }
    if ($Version -ge 8) { $tables += ',tblcompanysessions' }
    $checks = @((Invoke-LocalMySql $Credential "CHECK TABLE $tables;" -Central) -split '\r?\n')
    if ($checks.Count -ne ($tables -split ',').Count -or
        @($checks | Where-Object { $_ -notmatch '^backoffice_auth\.\w+\s+check\s+status\s+OK$' }).Count) {
        throw 'Central table integrity check failed.'
    }
    $structure = Invoke-LocalMySql $Credential @'
SELECT
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
        AND ((TABLE_NAME='tblemailverification' AND COLUMN_NAME='is_resend')
          OR (TABLE_NAME='tblusersessions' AND COLUMN_NAME IN ('access_digest','access_expires_at','platform_mfa_at','last_activity_at'))
          OR (TABLE_NAME='tblauthenticationaudit' AND COLUMN_NAME IN ('outcome','reason'))
          OR (TABLE_NAME='tblcompanies' AND COLUMN_NAME='company_code'))),
    (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA='backoffice_auth'
        AND TRIGGER_NAME IN ('tr_auth_revoke_sessions_on_security_change','tr_auth_audit_session_revocation_on_account_change',
                             'tr_auth_role_insert_revoke','tr_auth_role_delete_revoke')),
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
        AND TABLE_NAME='tblusersessions' AND COLUMN_NAME='platform_email_mfa');
'@ -Central
    $expected = ('8','4',([string]([int]($Version -ge 5)))) -join [char]9
    if ($structure -ne $expected) { throw "Central migration structure does not match V00$Version." }
    if ($Version -ge 6) {
        $registry = Invoke-LocalMySql $Credential @'
SELECT
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
        AND TABLE_NAME='tblcompanies' AND COLUMN_NAME IN ('trading_name','registration_number','tax_number',
            'contact_email','contact_telephone','physical_address','database_server','database_port','database_username',
            'credential_reference','connection_status','last_connection_success_at','created_by','modified_at','modified_by')),
    (SELECT GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX) FROM information_schema.STATISTICS
      WHERE TABLE_SCHEMA='backoffice_auth' AND TABLE_NAME='tblcompanies' AND INDEX_NAME='uq_auth_companies_endpoint' AND NON_UNIQUE=0);
'@ -Central
        if ($registry -ne (('15','database_server,database_port,database_name') -join [char]9)) {
            throw 'V006 company registry columns or endpoint uniqueness are incomplete.'
        }
    }
    if ($Version -ge 7) {
        $jobs = Invoke-LocalMySql $Credential @'
SELECT
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
       AND TABLE_NAME='tblcompanyprovisioning' AND COLUMN_NAME IN
           ('public_id','endpoint_key','request_json','stage','started_at','administrator_user_id')),
    (SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA='backoffice_auth'
       AND TABLE_NAME='tblcompanyprovisioning' AND NON_UNIQUE=0
       AND INDEX_NAME IN ('uq_auth_provisioning_public_id','uq_auth_provisioning_target')),
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
       AND TABLE_NAME='tblcompanies' AND COLUMN_NAME IN ('country_code','currency_code'));
'@ -Central
        if ($jobs -ne (('6','2','2') -join [char]9)) { throw 'V007 provisioning schema is incomplete.' }
    }
    if ($Version -ge 8) {
        $sessions = Invoke-LocalMySql $Credential @'
SELECT
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth' AND TABLE_NAME='tblcompanysessions'
       AND COLUMN_NAME IN ('id','parent_session_id','user_id','company_id','local_user_id','expires_at','revoked_at')),
    (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA='backoffice_auth'
       AND TRIGGER_NAME IN ('tr_auth_assignment_revoke_company_sessions','tr_auth_company_revoke_company_sessions'));
'@ -Central
        if ($sessions -ne (('7','2') -join [char]9)) { throw 'V008 company sessions schema is incomplete.' }
    }
}

if ($Action -eq 'Plan') {
    "Target: backoffice_auth on the configured loopback endpoint. No SQL was executed."
    $migrations | ForEach-Object { [pscustomobject]@{ Migration = $_.Name; SHA256 = (Get-FileHash -LiteralPath $_.FullName).Hash } }
    return
}

if ($Action -eq 'ReadMail') {
    if ([string]::IsNullOrWhiteSpace($Email)) { throw 'Supply the exact test email with -Email.' }
    Add-Type -AssemblyName System.Security.Cryptography.ProtectedData
    $mail = Join-Path $settings 'Mailbox'
    if (!(Test-Path -LiteralPath $mail)) { throw 'The local mailbox is empty.' }
    foreach ($file in Get-ChildItem -LiteralPath $mail -File -Filter '*.dpapi' | Sort-Object LastWriteTimeUtc -Descending) {
        $bytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($file.FullName), $null,
            [Security.Cryptography.DataProtectionScope]::CurrentUser)
        try { $item = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json }
        finally { [Array]::Clear($bytes) }
        if ($item.address -ieq $Email -and $item.kind -eq $MailKind -and ([DateTimeOffset]$item.expiresAt) -gt [DateTimeOffset]::UtcNow) {
            $item.code
            return
        }
    }
    throw 'No unexpired matching message was found.'
}

if ($Action -eq 'ConfigureLiveSmtp') {
    if (!$LiveEmailApproved) { throw 'Obtain separate approval for live email testing.' }
    if (!(Test-Path -LiteralPath $settings -PathType Container)) { throw 'Complete central local setup first.' }
    if ((Read-Host 'Type ENABLE LIVE SMTP to confirm this approved configuration') -cne 'ENABLE LIVE SMTP') { return }
    $smtp = @{
        Host = Read-Host 'SMTP server'
        Port = Read-Host 'SMTP port (STARTTLS)'
        From = Read-Host 'Sender email address'
        DisplayName = Read-Host 'Sender display name'
        Recipient = Read-Host 'Exact verified owner Gmail address allowed to receive live OTP'
        TimeoutSeconds = Read-Host 'Connection/send timeout in seconds (1-60)'
        Tls = 'true'
    }
    $alias = Read-Host 'Optional exact Gmail plus-address for disposable registration and recovery (Enter to skip)'
    if ($alias) {
        $gmail = '\A(?<mailbox>[A-Za-z0-9.]+)(?:\+[A-Za-z0-9._-]+)?@gmail\.com\z'
        $ownerAddress = [regex]::Match($smtp.Recipient, $gmail, 'IgnoreCase')
        $userAddress = [regex]::Match($alias, $gmail, 'IgnoreCase')
        if (!$ownerAddress.Success -or !$userAddress.Success -or $alias -notmatch '\+' -or
            $ownerAddress.Groups['mailbox'].Value.Replace('.','') -ine $userAddress.Groups['mailbox'].Value.Replace('.','')) {
            throw 'The optional address must be a plus-address for the same Gmail inbox.'
        }
        $smtp.RegistrationRecoveryRecipient = $alias
    }
    $credential = Get-Credential -Message 'Enter SMTP username and password privately'
    if (!$credential) { throw 'SMTP configuration cancelled.' }
    $smtp.Username = $credential.UserName
    $smtp.Password = $credential.GetNetworkCredential().Password
    Save-Private ($smtp | ConvertTo-Json -Compress) (Join-Path $settings 'smtp-testing.dpapi')
    'SMTP settings saved under Windows DPAPI. No message was sent.'
    return
}

if (!(Test-Path -LiteralPath $mysql -PathType Leaf)) { throw 'The MySQL 8.0 command-line client was not found.' }

function Confirm-LocalListener {
    $listeners = @(Get-NetTCPConnection -LocalPort (Read-LocalInstallation).Port -State Listen | Where-Object {
        $_.LocalAddress -in '127.0.0.1','0.0.0.0','::'
    })
    if (!$listeners -or @($listeners | Where-Object {
        (Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName -ne 'mysqld'
    }).Count) {
        throw 'The approved local MySQL port must be owned by mysqld.'
    }
}

if ($Action -eq 'ApproveSmtpEndpoint') {
    if (!$LiveEmailApproved) { throw 'Explicit SMTP endpoint approval is required.' }
    if (!(Test-Path -LiteralPath $settings -PathType Container)) { throw 'Complete central local setup first.' }
    $hostName = (Read-Host 'Company SMTP provider DNS hostname').Trim()
    $portInput = Read-Host 'STARTTLS port'
    $port = 0
    if ($hostName -notmatch '\.' -or [Uri]::CheckHostName($hostName) -ne [UriHostNameType]::Dns -or
        ![int]::TryParse($portInput,[ref]$port) -or $port -lt 1 -or $port -gt 65535) {
        throw 'Enter a DNS hostname and a valid STARTTLS port.'
    }
    $approvalFile = Join-Path $settings 'smtp-endpoints.dpapi'
    $approved = @()
    if (Test-Path -LiteralPath $approvalFile) {
        $secret = ConvertTo-SecureString (Get-Content -LiteralPath $approvalFile -Raw).Trim()
        $approved += @([pscredential]::new('endpoints',$secret).GetNetworkCredential().Password | ConvertFrom-Json)
    }
    $approved += ('{0}:{1}' -f $hostName,$port)
    Save-Private (ConvertTo-Json -InputObject @($approved | Sort-Object -Unique) -Compress) $approvalFile
    'Endpoint approved for Testing. Restart the Development API before selecting it in the portal.'
    return
}

if ($Action -in 'ConfigurePlatformOtp','ResetOwnerOtpSends') {
    Confirm-LocalListener
    if ((Read-Host "Type $Action backoffice_auth to confirm") -cne "$Action backoffice_auth") {
        throw 'Action cancelled.'
    }
    $admin = Read-Admin
    Confirm-LocalSchema $admin
    if ($Action -eq 'ConfigurePlatformOtp') {
        $hourly = Read-Host 'Hourly send limit enabled? Enter yes or no'
        $cooldown = Read-Host 'Resend cooldown enabled? Enter yes or no'
        if ($hourly -notin 'yes','no' -or $cooldown -notin 'yes','no') { throw 'Enter yes or no for both limits.' }
        $useHourly = ($hourly -eq 'yes').ToString().ToLowerInvariant()
        $useCooldown = ($cooldown -eq 'yes').ToString().ToLowerInvariant()
        $sql = @"
START TRANSACTION;
INSERT INTO tblsystemsettings(setting_key,setting_value)
VALUES('local_platform_email_otp_options',
    JSON_OBJECT('ExpiryMinutes',5,'CooldownSeconds',60,'SendsPerHour',5,'VerificationAttempts',5,
        'LimitHourlySends',CAST('$useHourly' AS JSON),'EnforceCooldown',CAST('$useCooldown' AS JSON)))
ON DUPLICATE KEY UPDATE setting_value=JSON_SET(setting_value,
    '$.LimitHourlySends',CAST('$useHourly' AS JSON),'$.EnforceCooldown',CAST('$useCooldown' AS JSON));
INSERT INTO tblauthenticationaudit(event_type,outcome,reason)
VALUES('PlatformOtpSettingsChanged','Success','LocalOperator');
COMMIT;
"@
        $null = Invoke-LocalMySql $admin $sql -Central
        Write-Output 'Testing OTP send limits updated.'
        return
    }
    $sql = @"
START TRANSACTION;
SET @owner = (
    SELECT CASE WHEN COUNT(*)=1 THEN MIN(u.id) END
    FROM tblusers u JOIN tblplatformemailmfa m ON m.user_id=u.id
    WHERE u.account_status='Active' AND u.email_verified AND m.authorized_at IS NOT NULL
      AND EXISTS(SELECT 1 FROM tbluserroles ur JOIN tblroles r ON r.id=ur.role_id
                 WHERE ur.user_id=u.id AND r.name='PlatformOwner')
);
UPDATE tblplatformemailmfa
SET sent_times=JSON_ARRAY(), login_digest=NULL, code_digest=NULL
WHERE user_id=@owner;
INSERT INTO tblauthenticationaudit(subject_user_id,event_type,outcome,reason)
SELECT @owner,'PlatformOtpSendsReset','Success','LocalOperator' WHERE @owner IS NOT NULL;
SELECT IF(@owner IS NULL,0,1);
COMMIT;
"@
    if ((Invoke-LocalMySql $admin $sql -Central) -ne '1') {
        throw 'Expected exactly one active, verified Platform Owner authorized for email OTP.'
    }
    Write-Output 'Testing owner send history cleared. Request a fresh code.'
    return
}

if ($Action -eq 'InitializeOwnerGmail') {
    if (!$LiveEmailApproved) { throw 'Explicit approval is required to send the owner mailbox-verification email.' }
    if (Get-NetTCPConnection -State Listen -LocalPort 7261 -ErrorAction SilentlyContinue) { throw 'Stop Development API debugging first.' }
    Confirm-LocalListener
    $admin = Read-Admin
    Confirm-LocalSchema $admin
    if ((Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central) -notin '5','6','7','8') {
        throw 'Verified local V005 or V006 is required.'
    }
    $eligible = Invoke-LocalMySql $admin @'
SELECT COUNT(*) FROM tblusers u JOIN tbluserroles ur ON ur.user_id=u.id JOIN tblroles r ON r.id=ur.role_id
WHERE r.name='PlatformOwner' AND u.account_status='Active' AND u.email_verified
    AND u.approved_at<=UTC_TIMESTAMP(6)
    AND NOT EXISTS(SELECT 1 FROM tblplatformmfa m WHERE m.user_id=u.id AND m.enabled_at IS NOT NULL);
'@ -Central
    if ($eligible -ne '1') { throw 'One active verified owner without completed authenticator enrollment is required.' }
    $gmail = (Read-Host 'Enter your personal Gmail address (sender and verified owner address)').Trim()
    if ($gmail -notmatch '\A[A-Za-z0-9.]+@gmail\.com\z') { throw 'Enter a personal @gmail.com address.' }
    $addressHex = [Convert]::ToHexString([Text.Encoding]::UTF8.GetBytes($gmail))
    $normalized = [Convert]::ToHexString([Text.Encoding]::UTF8.GetBytes($gmail.Normalize().ToUpperInvariant()))
    $conflict = Invoke-LocalMySql $admin @"
SELECT COUNT(*) FROM tblusers u WHERE u.normalized_email=CONVERT(0x$normalized USING utf8mb4)
    AND NOT EXISTS(SELECT 1 FROM tbluserroles ur JOIN tblroles r ON r.id=ur.role_id
        WHERE ur.user_id=u.id AND r.name='PlatformOwner');
"@ -Central
    if ($conflict -ne '0') { throw 'That Gmail address already belongs to a different local account. No verification email was sent and no settings were changed.' }
    $alias = (Read-Host 'Optional plus-address for disposable registration and recovery (Enter to skip)').Trim()
    if ($alias) {
        $parts = [regex]::Match($alias, '\A(?<box>[A-Za-z0-9.]+)\+[A-Za-z0-9._-]+@gmail\.com\z', 'IgnoreCase')
        if (!$parts.Success -or $parts.Groups['box'].Value.Replace('.','') -ine $gmail.Split('@')[0].Replace('.','')) {
            throw 'Enter a plus-address for the same Gmail inbox.'
        }
    }
    $secret = Read-Host 'Paste the Google App Password privately' -AsSecureString
    $password = [pscredential]::new($gmail,$secret).GetNetworkCredential().Password.Replace(' ','')
    if ($password -notmatch '\A[A-Za-z0-9]{16}\z') { throw 'Expected a 16-character Google App Password.' }
    $code = [Security.Cryptography.RandomNumberGenerator]::GetInt32(1000000).ToString('D6')
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(5)
    $smtp = [Net.Mail.SmtpClient]::new('smtp.gmail.com',587)
    $smtp.EnableSsl = $true
    $smtp.UseDefaultCredentials = $false
    $smtp.Credentials = [Net.NetworkCredential]::new($gmail,$password)
    $smtp.Timeout = 20000
    $message = [Net.Mail.MailMessage]::new($gmail,$gmail,'Verify BackOffice ERP owner email',
        "Enter this code in your local PowerShell prompt within five minutes: $code")
    try { $smtp.Send($message) }
    catch [Net.Mail.SmtpException] { throw "Gmail did not accept the verification message ($($_.Exception.StatusCode)). Saved settings were preserved." }
    finally { $message.Dispose(); $smtp.Dispose() }

    $verified = $false
    for ($attempt=0; $attempt -lt 5 -and [DateTimeOffset]::UtcNow -lt $deadline; $attempt++) {
        $entered = Read-Host 'Enter the six-digit code received in Gmail' -MaskInput
        if ([DateTimeOffset]::UtcNow -lt $deadline -and $entered -ceq $code) { $verified = $true; break }
    }
    if (!$verified) { throw 'Mailbox verification failed or expired. The existing account and settings were preserved.' }

    $smtpSettings = @{ Host='smtp.gmail.com'; Port='587'; From=$gmail; DisplayName='BackOffice ERP'; Username=$gmail;
        Password=$password; TimeoutSeconds='20'; Tls='true'; Recipient=$gmail }
    if ($alias) { $smtpSettings.RegistrationRecoveryRecipient = $alias }
    $selection = [Guid]::NewGuid().ToString('N')
    $prepared = Join-Path $settings "smtp-owner-$selection.dpapi"
    # The API uses this file only after the database transaction selects it.
    Save-Private ($smtpSettings | ConvertTo-Json -Compress) $prepared
    try {
        $result = Invoke-LocalMySql $admin @"
START TRANSACTION;
SELECT u.id,u.password_hash INTO @owner,@old_hash FROM tblusers u
WHERE u.account_status='Active' AND u.email_verified AND u.approved_at<=UTC_TIMESTAMP(6)
    AND EXISTS(SELECT 1 FROM tbluserroles ur JOIN tblroles r ON r.id=ur.role_id WHERE ur.user_id=u.id AND r.name='PlatformOwner')
    AND NOT EXISTS(SELECT 1 FROM tblplatformmfa m WHERE m.user_id=u.id AND m.enabled_at IS NOT NULL)
FOR UPDATE;
SET @eligible=IF(EXISTS(SELECT 1 FROM tblusers WHERE normalized_email=CONVERT(0x$normalized USING utf8mb4)
    AND id<>@owner),NULL,@owner);
UPDATE tblusers SET email=CONVERT(0x$addressHex USING utf8mb4),
    normalized_email=CONVERT(0x$normalized USING utf8mb4) WHERE id=@eligible;
INSERT INTO tblplatformemailmfa (user_id,authorized_at) SELECT @eligible,UTC_TIMESTAMP(6) WHERE @eligible IS NOT NULL
    ON DUPLICATE KEY UPDATE authorized_at=UTC_TIMESTAMP(6),login_digest=NULL,code_digest=NULL;
UPDATE tblplatformmfa SET encrypted_secret=NULL,enrollment_digest=NULL,enrollment_until=NULL,enrollment_sent=NULL
    WHERE user_id=@eligible AND enabled_at IS NULL;
UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6) WHERE user_id=@eligible AND revoked_at IS NULL;
UPDATE tblpasswordreset SET consumed_at=UTC_TIMESTAMP(6) WHERE user_id=@eligible AND consumed_at IS NULL;
UPDATE tblemailverification SET consumed_at=UTC_TIMESTAMP(6) WHERE user_id=@eligible AND consumed_at IS NULL;
INSERT INTO tblauthenticationaudit (subject_user_id,event_type,outcome,reason)
    SELECT @eligible,'PlatformOwnerGmailVerified','Success','LocalOperator' WHERE @eligible IS NOT NULL;
SELECT COUNT(*) INTO @associated FROM tblusers u JOIN tblplatformemailmfa m ON m.user_id=u.id
    WHERE u.id=@eligible AND BINARY u.password_hash=BINARY @old_hash AND m.authorized_at IS NOT NULL;
INSERT INTO tblsystemsettings(setting_key,setting_value)
    SELECT 'local_owner_smtp_configuration','$selection' WHERE @associated=1
    ON DUPLICATE KEY UPDATE setting_value='$selection';
COMMIT;
SELECT @associated;
"@ -Central
    } catch {
        $failure = $_
        try {
            $active = Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='local_owner_smtp_configuration';" -Central
        } catch {
            throw 'Could not confirm whether initialization committed. The encrypted candidate was kept for recovery. Check the database selection before retrying.'
        }
        if ($active -cne $selection) {
            Remove-Item -LiteralPath $prepared
            throw $failure
        }
        $result = '1'
    }
    if ($result -eq '0') {
        Remove-Item -LiteralPath $prepared
        throw 'The owner became ineligible or the Gmail address was claimed during verification. SMTP settings were not changed.'
    }
    if ($result -ne '1') { throw 'The owner setup could not be confirmed. Check the selected configuration before retrying.' }
    'Gmail mailbox verified. Existing owner and password preserved. Email OTP is authorized and SMTP settings are encrypted.'
    return
}

if ($Action -eq 'ConfigureCompanyProvisioning') {
    throw 'Configure DefaultConnection and use the platform company provisioning wizard. Separate provisioning credentials are retired.'
}

if ($Action -in 'UpgradeCompanyRegistry','UpgradeCompanyProvisioning','UpgradeCompanySessions') {
    $next = switch ($Action) {
        'UpgradeCompanySessions' { 8 }
        'UpgradeCompanyProvisioning' { 7 }
        default { 6 }
    }
    $previous = $next - 1
    if (!$ApplyApprovedMigrations) { throw "Obtain explicit approval before applying V00$next." }
    if (Get-NetTCPConnection -State Listen -LocalPort 7261 -ErrorAction SilentlyContinue) {
        throw "Stop the Development API on port 7261 before backing up and applying V00$next."
    }
    if ((Read-Host "Type APPLY V00$next backoffice_auth to confirm") -cne "APPLY V00$next backoffice_auth") { return }
    Confirm-LocalListener
    $admin = Read-Admin
    Confirm-LocalSchema $admin
    if ((Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central) -ne [string]$previous) {
        throw "V00$next requires the approved local V00$previous baseline."
    }
    Confirm-CentralIntegrity $admin $previous
    $migration = @($migrations | Where-Object Name -Like "V00${next}__*.sql")
    if ($migration.Count -ne 1) { throw "The reviewed V00$next migration is missing." }
    $countSql = 'SELECT (SELECT COUNT(*) FROM tblusers),(SELECT COUNT(*) FROM tbluserroles),(SELECT COUNT(*) FROM tblcompanies),(SELECT COUNT(*) FROM tblusercompanies);'
    $before = Invoke-LocalMySql $admin $countSql -Central
    $backup = Backup-LocalCentralSchema $admin $next
    "Verified pre-V00$next backup: $backup"
    "Backup SHA-256: $((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash)"
    $null = Invoke-LocalMySql $admin (Get-Content -Raw -LiteralPath $migration[0].FullName) -Central
    Confirm-CentralIntegrity $admin $next
    if ((Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central) -ne [string]$next -or
        (Invoke-LocalMySql $admin $countSql -Central) -ne $before) {
        throw "V00$next postflight verification failed. Keep the backup and inspect the schema before restarting."
    }
    "V00$next applied. The central schema and existing user, role, company and assignment counts verified."
    return
}

if ($Action -eq 'Verify') {
    Confirm-LocalListener
    $admin = Read-Admin
    $present = Invoke-LocalMySql $admin @'
SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME='backoffice_auth';
'@
    if ($present -ne '1') { 'backoffice_auth was not found. No SQL changes were made.'; return }
    $snapshot = Invoke-LocalMySql $admin @'
SELECT
    (SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA='backoffice_auth'
        AND TABLE_NAME IN ('tblusers','tblcompanies','tblusercompanies','tblroles','tbluserroles',
        'tblemailverification','tblpasswordreset','tblrefreshtokens','tblusersessions','tblauthenticationaudit',
        'tblcompanyprovisioning','tblsystemsettings')),
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
        AND TABLE_NAME='tblemailverification' AND COLUMN_NAME='is_resend'),
    (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA='backoffice_auth'
        AND TABLE_NAME='tblusersessions' AND COLUMN_NAME IN ('access_digest','access_expires_at')),
    (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA='backoffice_auth'
        AND TRIGGER_NAME IN ('tr_auth_revoke_sessions_on_security_change','tr_auth_audit_session_revocation_on_account_change'));
'@
    $counts = $snapshot -split "`t"
    "V001 tables: $($counts[0])/12. V002 resend column: $($counts[1])/1. V003 access columns: $($counts[2])/2. V003 triggers: $($counts[3])/2."
    if ($counts[0] -eq '12') {
    $status = Invoke-LocalMySql $admin @'
SELECT CASE WHEN
    EXISTS(SELECT 1 FROM tblsystemsettings WHERE setting_key='schema_version' AND setting_value IN ('3','4','5','6','7','8'))
    AND EXISTS(SELECT 1 FROM tblsystemsettings WHERE setting_key='local_testing_fixture' AND setting_value='1')
    THEN 'verified' ELSE 'incomplete' END;
'@ -Central
        "Supported version and local-fixture marker: $status."
        $version = Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central
        if ($version -in '3','4','5','6','7','8') { "Schema version: V00$version." }
        if ($version -in '5','6','7','8') {
            $emailObjects = Invoke-LocalMySql $admin @'
SELECT (SELECT COUNT(*) FROM information_schema.TABLES
        WHERE TABLE_SCHEMA='backoffice_auth' AND TABLE_NAME='tblplatformemailmfa') +
       (SELECT COUNT(*) FROM information_schema.COLUMNS
        WHERE TABLE_SCHEMA='backoffice_auth' AND TABLE_NAME='tblusersessions' AND COLUMN_NAME='platform_email_mfa');
'@ -Central
            if ($emailObjects -ne '2') { throw 'V005 schema objects are incomplete.' }
            'V005 email policy table and session factor flag verified.'
        }
        if ($version -in '6','7','8') {
            Confirm-CentralIntegrity $admin ([int]$version)
            "V00$version company registry verified."
        }
    }
    "Protected OTP key present: $(Test-Path -LiteralPath $otpFile)."
    return
}

if ($Action -eq 'Provision') {
    if (!$ApplyApprovedMigrations) { throw 'Obtain explicit approval before applying V001–V003.' }
    if ((Read-Host 'Type APPLY backoffice_auth to confirm this approved local migration') -cne 'APPLY backoffice_auth') { return }
    $baseline = @($migrations | Where-Object Name -Match '^V00[1-3]__')
    if (@($baseline.Name) -join ',' -cne 'V001__central_auth_foundation.sql,V002__registration_delivery_limits.sql,V003__central_sessions_and_recovery.sql') {
        throw 'Unexpected migration set. Review the plan again.'
    }
    if (Test-Path -LiteralPath $otpFile) {
        throw 'Private central settings already exist. Review the prior setup before retrying.'
    }
    Confirm-LocalListener
    $admin = Read-Admin
    $objects = Invoke-LocalMySql $admin @'
SELECT (SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA='backoffice_auth') +
       (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA='backoffice_auth') +
       (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA='backoffice_auth') +
       (SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA='backoffice_auth');
'@
    if ($objects -ne '0') { throw 'Existing central objects found. No changes were made.' }
    $null = Invoke-LocalMySql $admin 'CREATE DATABASE IF NOT EXISTS backoffice_auth CHARACTER SET utf8mb4;'
    foreach ($migration in $baseline) {
        $null = Invoke-LocalMySql $admin (Get-Content -Raw -LiteralPath $migration.FullName) -Central
    }
    $null = Invoke-LocalMySql $admin "INSERT INTO tblsystemsettings (setting_key,setting_value) VALUES ('local_testing_fixture','1');" -Central
    New-Item -ItemType Directory -Path $settings -Force | Out-Null
    Save-Private ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) $otpFile
    'Local central testing database prepared. No company database was changed.'
    return
}

if ($Action -eq 'UpgradeAdmin') {
    if (!$ApplyApprovedMigrations) { throw 'Obtain explicit approval before applying V004.' }
    if ((Read-Host 'Type APPLY V004 backoffice_auth to confirm approved central administration setup') -cne 'APPLY V004 backoffice_auth') { return }
    Confirm-LocalListener
    $admin = Read-Admin
    Confirm-LocalSchema $admin
    $version = Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central
    if ($version -ne '3') { throw 'Upgrade requires the approved local V003 baseline. Inspect partial or repeated changes before continuing.' }
    $migration = @($migrations | Where-Object Name -EQ 'V004__platform_administration.sql')
    if ($migration.Count -ne 1) { throw 'The reviewed V004 migration is missing.' }
    $keyPath = Join-Path $settings 'platform-mfa.dpapi'
    if (Test-Path -LiteralPath $keyPath) { throw 'A platform MFA key already exists. Review this setup before proceeding.' }
    if (!(Test-Path -LiteralPath $otpFile)) {
        throw 'The existing local API DPAPI settings must be ready before applying V004.'
    }
    $null = Invoke-LocalMySql $admin (Get-Content -Raw -LiteralPath $migration[0].FullName) -Central
    Save-Private ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) $keyPath
    'V004 and local platform administration setup are ready. Restart the Development API.'
    return
}

if ($Action -in 'UpgradeEmailOtp','AuthorizeEmailOtp','RequireAuthenticator') {
    if ($Action -eq 'UpgradeEmailOtp') {
        if (!$ApplyApprovedMigrations) { throw 'Obtain explicit approval before applying V005.' }
        if (Get-NetTCPConnection -State Listen -LocalPort 7261 -ErrorAction SilentlyContinue) {
            throw 'Stop the Development API on port 7261 before backing up and applying V005.'
        }
        if ((Read-Host 'Type APPLY V005 backoffice_auth to confirm') -cne 'APPLY V005 backoffice_auth') { return }
    } else {
        if (!$Email -or $Email.Length -gt 254 -or $Email -notmatch '\A[^\s@]+@[^\s@]+\z') {
            throw 'Supply the exact verified administrator email using -Email.'
        }
        $confirmation = if ($Action -eq 'AuthorizeEmailOtp') { 'AUTHORIZE EMAIL OTP' } else { 'REQUIRE AUTHENTICATOR' }
        if ((Read-Host "Type $confirmation to confirm this named administrator") -cne $confirmation) { return }
    }
    Confirm-LocalListener
    $admin = Read-Admin
    Confirm-LocalSchema $admin
    $version = Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central
    if ($Action -eq 'UpgradeEmailOtp') {
        if ($version -ne '4') { throw 'V005 requires the approved local V004 baseline.' }
        $migration = @($migrations | Where-Object Name -EQ 'V005__platform_email_otp.sql')
        if ($migration.Count -ne 1) { throw 'The reviewed V005 migration is missing.' }
        Confirm-CentralIntegrity $admin 4
        'V001–V004 structure and central table integrity verified.'
        $snapshotSql = 'SELECT (SELECT COUNT(*) FROM tblusers),(SELECT COUNT(*) FROM tbluserroles),(SELECT COUNT(*) FROM tblcompanies);'
        $before = Invoke-LocalMySql $admin $snapshotSql -Central
        $backup = Backup-LocalCentralSchema $admin
        "Verified pre-V005 backup: $backup"
        "Backup SHA-256: $((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash)"
        $null = Invoke-LocalMySql $admin (Get-Content -Raw -LiteralPath $migration[0].FullName) -Central
        Confirm-CentralIntegrity $admin 5
        if ((Invoke-LocalMySql $admin "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version';" -Central) -ne '5' -or
            (Invoke-LocalMySql $admin $snapshotSql -Central) -ne $before) {
            throw 'V005 postflight verification failed. Keep the backup and inspect before restarting the API.'
        }
        'V005 applied. Central table integrity and existing user, role and company counts verified.'
        return
    }
    if ($version -notin '5','6','7','8') { throw 'Apply the approved V005 migration before authorizing email OTP.' }
    $normalized = [Convert]::ToHexString([Text.Encoding]::UTF8.GetBytes($Email.Normalize().ToUpperInvariant()))
    $policy = if ($Action -eq 'AuthorizeEmailOtp') {
@'
SET @eligible=IF(EXISTS(SELECT 1 FROM tblplatformmfa WHERE user_id=@subject AND enabled_at IS NOT NULL),NULL,@subject);
INSERT INTO tblplatformemailmfa (user_id,authorized_at)
    SELECT @eligible,UTC_TIMESTAMP(6) WHERE @eligible IS NOT NULL
      AND NOT EXISTS(SELECT 1 FROM tblplatformemailmfa WHERE user_id=@eligible);
SET @changed=ROW_COUNT();
UPDATE tblplatformemailmfa SET authorized_at=UTC_TIMESTAMP(6),login_digest=NULL,code_digest=NULL
    WHERE user_id=@eligible AND authorized_at IS NULL;
SET @changed=@changed+ROW_COUNT();
'@
    } else {
@'
UPDATE tblplatformemailmfa SET authorized_at=NULL,login_digest=NULL,code_digest=NULL
    WHERE user_id=@subject AND authorized_at IS NOT NULL;
SET @changed=ROW_COUNT();
'@
    }
    $event = if ($Action -eq 'AuthorizeEmailOtp') { 'PlatformEmailOtpAuthorized' } else { 'PlatformAuthenticatorRequired' }
    $result = Invoke-LocalMySql $admin @"
START TRANSACTION;
SELECT u.id INTO @subject FROM tblusers u
    WHERE u.normalized_email=CONVERT(0x$normalized USING utf8mb4) AND u.email_verified
      AND u.account_status='Active' AND u.approved_at<=UTC_TIMESTAMP(6)
      AND EXISTS(SELECT 1 FROM tbluserroles ur JOIN tblroles r ON r.id=ur.role_id
        WHERE ur.user_id=u.id AND r.name IN ('PlatformOwner','PlatformAdmin'))
    FOR UPDATE;
$policy
UPDATE tblplatformmfa SET encrypted_secret=NULL,enrollment_digest=NULL,enrollment_until=NULL,
    enrollment_sent=NULL WHERE user_id=@subject AND @changed=1 AND enabled_at IS NULL;
UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6) WHERE user_id=@subject AND @changed=1 AND revoked_at IS NULL;
INSERT INTO tblauthenticationaudit (subject_user_id,event_type,outcome,reason)
    SELECT @subject,'$event','Success','LocalOperator' WHERE @changed=1;
COMMIT;
SELECT @changed;
"@ -Central
    if ($result -ne '1') { throw 'No eligible administrator changed. Verify the exact email, account status, authorization and whether authenticator MFA is already active.' }
    if ($Action -eq 'AuthorizeEmailOtp') { 'Email OTP authorized for the named administrator. No email was sent.' }
    else { 'Authenticator MFA is now required for the named administrator. Existing sessions were revoked.' }
    return
}

Confirm-LocalListener
$operator = Read-Admin
Confirm-LocalSchema $operator

if ($Action -eq 'Owner') {
    dotnet run --no-launch-profile --project (Join-Path $root 'LegendSystems.API/LegendSystems.API.csproj') -- --provision-central-owner
    if ($LASTEXITCODE -ne 0) { throw 'Owner bootstrap did not complete.' }
    return
}

if ($Email -notmatch '\A[A-Za-z0-9._+-]{1,64}@example\.test\z') {
    throw 'Local approval and suspension are limited to disposable @example.test accounts.'
}
$normalized = $Email.ToUpperInvariant()
$from = if ($Action -eq 'Approve') { 'PendingApproval' } else { 'Active' }
$to = if ($Action -eq 'Approve') { 'Active' } else { 'Suspended' }
$event = if ($Action -eq 'Approve') { 'LocalFixtureApproved' } else { 'LocalFixtureSuspended' }
$approval = if ($Action -eq 'Approve') { ',approved_at=UTC_TIMESTAMP(6)' } else { '' }
$result = Invoke-LocalMySql $operator @"
START TRANSACTION;
SELECT id INTO @fixture FROM tblusers WHERE normalized_email='$normalized'
    AND account_status='$from' AND email_verified=TRUE AND NOT mfa_required
    AND NOT EXISTS(SELECT 1 FROM tbluserroles WHERE user_id=tblusers.id) FOR UPDATE;
UPDATE tblusers SET account_status='$to'$approval WHERE id=@fixture;
SET @changed=ROW_COUNT();
INSERT INTO tblauthenticationaudit (subject_user_id,event_type)
    SELECT @fixture,'$event' WHERE @changed=1;
COMMIT;
SELECT @changed;
"@ -Central
if ($result -ne '1') { throw 'No eligible fixture account matched. Check verification and account status.' }
"Disposable test account is now $to."
