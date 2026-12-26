# Legend Systems production API deployment on IIS

## Diagnose MySQL 1045

Central authentication uses ConnectionStrings:DefaultConnection and selects backoffice_auth
on that server with the same account. Registered company routing and production TLS
validation still apply. The health endpoint only establishes that the API responds.

Inspect the API pool's effective environment and the aspNetCore environmentVariables
in the deployed web.config. In particular check ConnectionStrings__DefaultConnection,
MYSQLCONNSTR_DefaultConnection, and any command-line setting for the same key. Retain
one authoritative value. Environment settings can override appsettings.Production.json.
Review names and scopes locally. Keep values out of logs, tickets and command history.

On the IIS host, test the intended account over the same TCP endpoint using the MySQL
client. Prompt for the password and substitute the actual hostname, CA and username:

    mysql --protocol=TCP --host=<certificate-host> --port=3306 --user=<account> --password --ssl-mode=VERIFY_IDENTITY --ssl-ca=<ca-file> --database=backoffice_auth

Use the DNS name covered by the certificate and grant the pool identity read access
to the CA file. If the client still returns 1045, have the DBA verify the account's
password and exact MySQL user/host match for the IIS egress address. Check
SELECT CURRENT_USER(), DATABASE(); and SHOW GRANTS FOR CURRENT_USER; after authentication.

Use one installation account. Grant schema-level SELECT, INSERT, UPDATE and DELETE
as needed on backoffice_auth and approved operational schemas. For features using
migrations and provisioning, grant only the DDL privileges their migrations require
on the planned schemas, including CREATE, ALTER, INDEX and any necessary DROP or
CREATE VIEW and SHOW VIEW. Grant schema-specific TRIGGER, EXECUTE or other privileges
only if the actual objects and workflows require them. Review backup and restore
privileges against the deployed archive mode. Do not grant global access, GRANT OPTION
or account administration as a shortcut.

## First installation

1. Publish Release to a staging directory off the live site. Keep IIS and ASP.NET
   Core Hosting Bundle installed on the server and verify HTTPS bindings.
2. Create C:\WebApps\LegendSystems.API\appsettings.Production.json from the repository
   template on the server. Configure the approved connection and origins. Keep an
   existing installation's Security:CryptoKey, JWT key, issuer and audience exactly
   as provisioned. Supply installation secrets through the existing secured store.
   Restrict filesystem access to administrators and the API app-pool identity.
3. Configure the Web deployment for https://localhost:7361 and enable CentralWeb
   for the hosted site. Keep Development configuration and Visual Studio profiles
   local. The central session and API CORS origins for this installation both include
   https://localhost:7155.
4. From the IIS host run the staged binary preflight. Use an administrator-owned
   shell configured with the same setting sources as the API pool. In particular,
   reproduce relevant pool-only overrides securely if present. The command does not
   launch HTTP listeners or apply migrations:

    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    dotnet C:\Staging\LegendSystems.API\LegendSystems.API.dll --check-production-config --contentRoot C:\WebApps\LegendSystems.API

5. Resolve every preflight error before deploying. Have the DBA verify the imported
   central schema version and plan central migrations separately if required.
   The template leaves both automatic migration switches off. Company provisioning
   uses the existing migration service. Existing company upgrades remain deliberate.

## Redeploy

1. Back up deployed binaries, web.config and private settings securely outside the
   site. Publish to a clean staging folder. The API project excludes all
   appsettings*.json from publish output. Keep the Production template in source control.
2. Run the preflight above. Stop the API app pool before replacing binaries. Copy
   staged files into the site's existing directory and preserve every appsettings
   file plus the deployed web.config. For example, on a subsequent deployment:

    robocopy C:\Staging\LegendSystems.API C:\WebApps\LegendSystems.API /E /XF "appsettings*.json" "web.config"
    if ($LASTEXITCODE -ge 8) { throw 'API copy failed.' }

   On first installation install the generated web.config with the intended IIS
   settings. Review later changes to web.config explicitly. Do not use /MIR.
   Apply the same configuration preservation rules when copying the Web package.
3. Restart the pool. Check the API health URL, then sign in through the ERP site and
   confirm company selection. Verify one authorized read, such as products or a report,
   before resuming normal operations. Use Windows Event Viewer for the safe MySQL
   diagnostic fields if login still fails.
4. If necessary, stop the pool and restore the prior binaries and configuration
   from the secured backup. This procedure does not roll back database migrations.
