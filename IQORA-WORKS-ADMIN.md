# Deploy Legend Systems Works Admin on IIS

## Opt in one existing owner to production email OTP

Production requires an authenticator by default. Email OTP is an explicit
installation option plus a per-account authorization in tblplatformemailmfa.
A browser setting or an SMTP setting on its own cannot change the factor.
The old AuthorizeEmailOtp maintenance action in tools/central-local is limited
to local fixtures and does not support the production V013 schema.

1. Publish the reviewed LegendSystems.API Release package to a clean staging
   directory. Existing Works Admin Web pages already have the six-digit code,
   countdown, and resend controls. No Web changes are needed for this revision.
2. Merge these fields into the secured effective API settings. Preserve the
   existing TotpKey, SMTP credentials, JWT settings, encryption keys, and
   DefaultConnection. Generate a separate 32-byte random key, base64-encode it,
   and store it directly in the approved vault without logging it.

       "PlatformAdministration": {
         "Enabled": true,
         "TotpKey": "KEEP_EXISTING_BASE64_TOTP_KEY",
         "EmailOtp": {
           "Enabled": true,
           "Key": "NEW_SEPARATE_32_BYTE_BASE64_KEY"
         },
         "Smtp": {
           "Host": "smtp.gmail.com",
           "Port": 587,
           "From": "EXISTING_APPROVED_SENDER",
           "DisplayName": "Legend Systems Works Admin",
           "Username": "EXISTING_SMTP_ACCOUNT",
           "Password": "EXISTING_SECRET_FROM_VAULT",
           "Tls": true,
           "TimeoutSeconds": 20
         }
       }

   The above is a configuration fragment. Keep existing approved SMTP values
   if they differ. Port 587 uses STARTTLS. Normal ERP registration and recovery
   retain their separate settings. Keep the exact admin origin in the central
   session and CORS allowlists.

3. Run the staged DLL's --check-platform-admin-config against the deployed
   content root and the same effective configuration as IIS. Then run the
   read-only V009–V013 checksum verifier if not already verified on this release.
   A FAIL on registration prevents service resolution and can cause HTTP 503.
   The check validates SMTP settings without testing delivery. A delivery
   failure after accepted credentials uses the existing delivery-failure
   response and does not issue a session.
4. After separate approval for the factor change, back up backoffice_auth.
   Stop the API app pool for the change window. Verify owner ID 5 is the
   intended existing owner and has no activated authenticator. Use the same
   installation account and verified MySQL TLS endpoint on the authorized
   management host. At the interactive MySQL prompt connected to backoffice_auth,
   run the reviewed script from tools/mysql/Authorize-WorksAdminEmailOtp.sql:

       source C:/Staging/Authorize-WorksAdminEmailOtp.sql

   Expect PASS. The guarded V013 transaction refuses an ineligible owner,
   clears pending enrollment and outstanding email challenges for that owner,
   revokes existing sessions, and records an audit event. It preserves
   previously enrolled authenticators, roles, account status, passwords,
   existing resend history, and migration records. It runs no schema migration.
   Do not run against a different owner or retry an unexpected refusal blindly.
5. Copy the verified API overlay into C:\WebApps\LegendSystems.API while
   preserving appsettings files and web.config, then start the API pool.
   Verify the existing owner receives a code at the registered mailbox.
   Verify no admin session is issued before code verification, that a verified
   code cannot be reused, and that an ordinary ERP user cannot enter the portal.

Production uses the existing fixed policy: five-minute code validity, a
60-second resend cooldown, five sends per rolling hour, and five verification
attempts before a 15-minute factor lock. The sign-in attempt expires after
15 minutes. SMTP rejection cannot grant a session. Disabling EmailOtp and
recycling the pool returns to authenticator-only sign-in and prevents use of
email-factor sessions. Arrange approved authenticator enrollment for the
owner before expecting access through that rollback path.

## Diagnose a deployed registration failure

Run this command from the deployed API directory, with the same environment and
settings sources as the IIS application pool:

    Set-Location C:\WebApps\LegendSystems.API
    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    dotnet .\LegendSystems.API.dll --check-platform-admin-config --contentRoot C:\WebApps\LegendSystems.API

The command exits before starting web or background services. It identifies the
assembly build and content root, reports each registration prerequisite and its
winning provider, checks the central tables and owner status, and verifies V013
and V009–V013 checksums read-only. It prints no configuration values, account
identifiers, passwords or keys. It does not send email. SMTP delivery still needs
a live enrollment check.

The old response mentioning approved local migration and MFA means that the
platform service was absent after HTTPS and origin checks. In the Production
registration path, failures are configuration-related: Production environment,
PlatformAdministration:Enabled, DefaultConnection, CentralSessions:Enabled, the
admin origin in CentralSessions:AllowedOrigins, the 32-byte base64 TOTP key, or
one of the enrollment SMTP fields. Database and migration access failures happen
after registration, not at this particular guard. Production sign-in has no
Windows DPAPI or loopback requirement. Remote MySQL must still use VerifyFull.

A shell cannot inherit variables scoped solely to IIS. Compare the shell's
diagnostic with the Works Admin startup lines from the running IIS API. If needed,
inspect effective environment variable names and sources in IIS without printing
their values. Capture startup output only in a restricted location. A platform
startup line prints its deployed API build, followed by registration PASS or the
specific failed keys. If the deployed DLL does not recognize the command or the
running API still returns the old local-only text, verify the IIS site's physical
path and running process before assuming that a new binary was deployed.

## Why the existing site returns 503

The platform controller first checks HTTPS and, for POST, the approved origin and
X-BackOffice-Central header. It returns the quoted 503 when PlatformAdministration
is absent from dependency injection. Prior builds registered it only on Windows
Development through CentralLocalDevelopment, using the local schema gate and the
protected platform-mfa.dpapi key. Changing a migration flag cannot enable that
registration in Production. Customer sign-in is a different service.

## Publish the Release staging packages

On the build machine, use the reviewed PR commit in a clean checkout. Use the
.NET 8 SDK or a compatible SDK and restore from the application's approved NuGet
feeds. On the IIS server install the supported .NET 8 Hosting Bundle. The packages
below are framework-dependent. Stage outside all IIS site roots and start with
two empty directories (use a new staging root if any prior package exists):

    dotnet publish .\LegendSystems.API\LegendSystems.API.csproj -c Release --self-contained false -o C:\Staging\LegendSystems.API
    if ($LASTEXITCODE -ne 0) { throw 'API publish failed.' }
    dotnet publish .\LegendSystems.Web\LegendSystems.Web.csproj -c Release --self-contained false -o C:\Staging\LegendSystems.Web
    if ($LASTEXITCODE -ne 0) { throw 'Web publish failed.' }

Inspect the packages before copying them to the IIS server. The API folder
must contain LegendSystems.API.dll and web.config. The Web folder must contain
LegendSystems.Web.dll, web.config, wwwroot\central-login.html and
wwwroot\central-admin-login.html. Neither package should contain appsettings files.
If building elsewhere, transfer those complete folders to the same staging paths
on the server. Do not copy staged files into an IIS site before running preflight.

Works Admin uses the exact same Web artifacts. There is no separate project to
publish. Create a dedicated IIS site and application pool with No Managed Code.
Use C:\WebApps\BackOffice.WorksAdmin as its physical path. For first installation,
copy the whole staged Web package, including its generated web.config. Bind
HTTPS on port 443 with hostname localhost:7155, SNI and the matching certificate.
Set the approved host filter for the new instance. A request to its root must
redirect to /central-admin-login.html. For updates to any existing site, copy
as an overlay with /E /XF "appsettings*.json" "web.config", never /MIR.
Preserve the existing ERP site's production settings and app-pool configuration.

Because the owner is already provisioned, use the existing account. If its
status shows no completed TOTP enrollment, separately verify there is no retained
authenticator material that needs the prior installation key. Never replace an
existing key merely because one owner is unenrolled. When no installation key
or retained enrollment exists, generate 32 random bytes once, encode them in
base64 and store them directly in the approved vault. Enable Works Admin only
after SMTP and the key are configured. Sign in with the existing owner, retrieve
the enrollment message privately, confirm the authenticator, record the recovery
codes securely, and verify a new sign-in with a fresh authenticator code.

To check for retained enrollment without exposing it, run this read-only query
on backoffice_auth before generating a new installation key:

    SELECT COUNT(*) AS retained_authenticators
    FROM tblplatformmfa
    WHERE encrypted_secret IS NOT NULL;

## V013 production rollout

For an installation that already reports schema_version 13 and V009–V013 history,
run verification, then leave both automatic migration switches off. This verifies
the stored digests against the embedded release scripts in a read-only transaction
and recognizes only the runner's supported historical line endings. It does not
create tables, update history, take the migration lock, or run DDL.

    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    dotnet C:\Staging\LegendSystems.API\LegendSystems.API.dll --verify-central-migrations --contentRoot C:\WebApps\LegendSystems.API
    if ($LASTEXITCODE -ne 0) { throw 'Stop: central checksum verification failed.' }

Use the same effective settings as the IIS API app pool. If a digest fails,
retain the installed schema and history. Identify the release that applied it
before proceeding.

Check the existing owner without selecting emails, password hashes, TOTP seeds,
encrypted envelopes, OTP values, or recovery digests:

    SELECT u.id AS owner_id, u.account_status, u.email_verified,
           (u.approved_at IS NOT NULL AND u.approved_at <= UTC_TIMESTAMP(6)) AS approved,
           (u.locked_until IS NOT NULL AND u.locked_until > UTC_TIMESTAMP(6)) AS password_locked,
           (m.enabled_at IS NOT NULL AND m.encrypted_secret IS NOT NULL) AS totp_enrolled,
           m.enabled_at AS totp_enrolled_at_utc,
           (m.locked_until IS NOT NULL AND m.locked_until > UTC_TIMESTAMP(6)) AS factor_locked,
           (e.authorized_at IS NOT NULL) AS legacy_email_factor_authorized
    FROM tblusers AS u
    JOIN tbluserroles AS ur ON ur.user_id = u.id
    JOIN tblroles AS r ON r.id = ur.role_id AND r.name = 'PlatformOwner'
    LEFT JOIN tblplatformmfa AS m ON m.user_id = u.id
    LEFT JOIN tblplatformemailmfa AS e ON e.user_id = u.id
    ORDER BY u.id;

The expected owner is Active, verified and approved. If totp_enrolled is 1,
retrieve the exact matching PlatformAdministration:TotpKey from the secured
configuration or vault. For enrollment created by the Windows local fixture, the
matching key may be in platform-mfa.dpapi. That envelope requires the original
Windows user profile and its DPAPI context. An approved operator should recover
it there and transfer it directly to the secret store without console output,
logs, chat, or Git. Confirm provenance before deploying it. The database does not
contain the encryption key. A backup of the encrypted database and the recovery
codes cannot substitute for the key in the existing sign-in flow. If it is lost,
stop and arrange separately approved owner recovery. Do not reset the owner marker
or delete MFA rows. A new key is appropriate only when there are no existing
authenticator envelopes to preserve.

For SMTP use an approved authenticated submission relay over STARTTLS, usually
port 587. Port 465 implicit TLS is unsuitable for the existing SmtpClient path.
Require the relay certificate to validate through the Windows trust store, use
an approved From address, and store the SMTP password in the existing secure
provider. Confirm that a real enrollment message reaches the verified mailbox.
Already enrolled owners normally enter a fresh authenticator code instead.

For a direct redeploy, stage and verify the Release package before stopping the
existing API app pool. Back up deployed binaries, settings and IIS configuration
to a restricted, separate location. In elevated PowerShell, set the pool name
to the actual pool shown in IIS Manager:

    Import-Module WebAdministration
    $apiPool = '<existing API pool name>'
    Stop-WebAppPool -Name $apiPool
    robocopy C:\Staging\LegendSystems.API C:\WebApps\LegendSystems.API /E /XF "appsettings*.json" "web.config"
    if ($LASTEXITCODE -ge 8) { throw 'Copy failed. Restore the prior binaries before starting the pool.' }
    Start-WebAppPool -Name $apiPool

Preserve any privately managed file outside those exclusions through the existing
deployment process. Do not mirror the directory. Run the existing production
preflight before the copy. Publish the Web frontend independently. Configure the
Works Admin HTTPS binding as described below. On the separately deployed public
website, update only the existing Works Admin link in its own source to
https://localhost:7155, then republish that website. The public landing page is
not tracked in this repository.

## Inventory and migrate the central schema

Connect from an approved management host with the same installation account and
certificate policy as the API. Use the interactive password prompt:

    mysql --protocol=TCP --host=<certificate-host> --port=3306 --user=<installation-account> --password --ssl-mode=VERIFY_IDENTITY --ssl-ca=<ca-file> --database=backoffice_auth

Run these read-only queries locally. Keep the results private when they contain
deployment details.

    SELECT setting_key, setting_value
    FROM tblsystemsettings
    WHERE setting_key IN ('schema_version','platform_owner_provisioned');

    SELECT table_name
    FROM information_schema.tables
    WHERE table_schema = DATABASE() AND table_name IN
      ('tblplatformmfa','tblplatformrecovery','tblplatformemailmfa',
       'tbluserroles','tblroles','tblusersessions','tblcentral_schema_migrations');

If the history table exists, also run:

    SELECT version, checksum, applied_at
    FROM tblcentral_schema_migrations ORDER BY version;

V004__platform_administration.sql introduces platform roles, authenticator
enrollment and recovery, and session controls. V005__platform_email_otp.sql adds
the alternative email-code schema. Works Admin defaults to authenticator codes. Email OTP is available when explicitly enabled and authorized as documented above. Existing installations should
have the complete central baseline V001 through V008 and then V009 through V013.
Baseline V001–V008 uses schema version markers. V009 onward has checksum history.
The other V010 file named update_local_username_mapping is a manual script,
not part of the migration runner.

Take a verified database backup and schedule a maintenance window. If status is
V008–V013 and prerequisites are present, run the embedded checksum-aware runner
using the staged Release API and the API's secured effective configuration:

    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    dotnet C:\Staging\LegendSystems.API\LegendSystems.API.dll --apply-central-migrations --contentRoot C:\WebApps\LegendSystems.API
    if ($LASTEXITCODE -ne 0) { throw 'Central migration failed. Stop deployment.' }

Recheck the version and history. If the marker is below V008, missing, inconsistent,
or required role/MFA tables are absent, stop. Restore and rehearse the exact
versioned baseline on a disposable clone and have the DBA review a recovery
procedure. Do not replay V004/V005 by hand against an existing, possibly partial
schema or edit migration history. Leave both automatic migration flags disabled
for this deployment. The same configured account is used. No user grants or
account creation commands are included.

## API settings

Merge the PlatformAdministration section from appsettings.Production.template.json
into the existing private API settings or equivalent secured provider. Do not
overwrite DefaultConnection, Security:CryptoKey or any JWT values. Keep
CentralSessions:Enabled=true and CentralAuth:UseLocalCredentials=false. Add
https://localhost:7155 to CentralSessions:AllowedOrigins and Cors:AllowedOrigins,
keeping the current ERP entries. Do not add wildcard origins.

Configure the approved SMTP endpoint, from-address, authentication and STARTTLS.
A distinct mailbox or SMTP account is unrelated to MySQL. Store a persistent
32-byte base64 TOTP key in the secured configuration provider. Generate it once
for an installation with no prior enrolled platform authenticators. If the
database contains previously enrolled authenticators, securely recover and retain
their matching key or use the established recovery process. An unrelated new
key cannot decrypt existing TOTP seeds. Turn PlatformAdministration:Enabled on
only after the migration and SMTP preparation. Configuration errors leave the
platform service unavailable and log a settings reason. Customer login remains
independent.

The platform request guard accepts only HTTPS, the exact Works Admin Origin,
and X-BackOffice-Central: 1. The platform cookie remains Secure, HttpOnly,
host-only to the API, SameSite=Strict and scoped to /api/central-admin. The three
public HTTPS hosts share the legend.local site. The existing role and MFA policies
and recent-factor checks remain required.

## Portal and account activation

1. Add the localhost:7155 DNS record to the IIS frontend and install a
   certificate covering the hostname. Publish LegendSystems.Web Release to a clean
   staging directory. For a dedicated IIS site, deploy those same application
   binaries to C:\WebApps\BackOffice.WorksAdmin under a separate IIS app pool.
   Use an HTTPS 443 binding for localhost:7155 with SNI and the correct
   certificate. Set AllowedHosts to localhost:7155 for this instance. The root
   redirects to /central-admin-login.html. The existing Web frontend configuration
   maps this hostname to https://localhost:7361.
2. Leave C:\WebApps\LegendSystems.Web and C:\WebApps\Legend Systems.Web in place. Deploy the API
   using LEGEND SYSTEMS-IIS-DEPLOYMENT.md and preserve deployed settings and web.config.
3. For an already provisioned PlatformOwner, sign in and enroll an authenticator
   if prompted. An active, verified and approved central account is required.
   The owner can grant the PlatformAdmin role through the existing portal to a
   verified account. Do not promote an ordinary customer account using direct SQL.
4. If the first owner really has not been provisioned (marker 0), use the
   interactive command on a trusted machine with an approved loopback connection
   to the MySQL installation:

       dotnet .\LegendSystems.API.dll --provision-central-owner --contentRoot <secure-config-directory>

   Verify the email independently and type VERIFIED when asked. The password
   is entered interactively without echo. The command preserves the one-time
   marker and will refuse remote bootstrap or a second owner. If a managed
   remote endpoint offers no approved local execution, stop and use the DBA's
   reviewed owner recovery or installation procedure. Do not reset the marker.
5. Complete enrollment from the approved mailbox, add the seed to the
   authenticator privately, confirm with a current code, and retain the
   single-use recovery codes in the approved vault. Sign out and sign back in
   with a fresh authenticator code. Verify an ordinary ERP account cannot sign
   in to the portal and the existing customer's sign-in and company switching
   still work. No platform session should be created without the factor.

## Rollback

Disable PlatformAdministration:Enabled and recycle the API app pool. Remove or
disable the dedicated admin IIS binding if necessary. Preserve the TOTP key,
migration history, and backups. If rolling back application binaries, restore the
previous package and its matching private configuration without sharing secrets.
Do not downgrade or undo database changes with ad hoc SQL. A database restore
requires a separate reviewed maintenance plan.
