# Company migration setup and verification

Automatic migration runs on validated operational company requests in Development with
`Migrations__AutoApply=true`. Leave this disabled in cloud development. Production skips automatic migration.
Manual schema setup retains its existing Development administrator requirements and configuration.

## Enroll a migration account

Use the central registry's company ID, server, port, and schema. Have a DBA provide a
separate account for that backup schema with only the schema-level DDL and DML grants
required by its pending migrations and history table. Grant no global privileges or grant option.
The application does not create accounts or grant privileges. Remote migration endpoints require verified TLS.

Run as the same Windows user as the Development API:

```powershell
$credential = Get-Credential
./tools/central-local/Set-CompanyMigrationCredential.ps1 -CompanyId $companyId -Server $server -Port $port -Database $schema -Credential $credential
```

Enroll or rotate each credential once. The file is DPAPI-protected outside the repository and bound to the company ID and exact endpoint. Re-enroll if that endpoint changes. A company with no enrolled credential can continue using compatible ERP features while the migration check logs a warning.

## Verify on disposable copies

1. Register two backup copies on different hosts or ports and assign both to the test account. Enroll each migration credential using its registered endpoint. Select each company and open its workspace. Confirm the company ID and schema in the logs and inspect each copy's history separately.
2. Register a new backup copy with no prior run on this API process. Confirm the first authorized workspace request checks its schema. Repeat for a current database and confirm zero pending migrations and no new history rows.
3. On a copy with V071 applied and V072 pending, open the workspace and inspect `tblusers` and `tblschema_migrations`. Confirm the existing language column retains its data and defaults to `en`; the new nullable columns are `date_format` (default `yyyy-MM-dd`) and `time_format` (default `24`). Confirm one V072 history row with a checksum.
4. On another copy, prepare the state after only the V072 date column was added, leaving V072 pending. Repeat the request. Verify the date column survives and the time column and history row are added once. A failed legacy migration with non-repeatable statements can need manual schema reconciliation before retry. Preserve its history and original definition.
5. Send concurrent authorized workspace requests to the same pending copy, including through two API processes if available. Confirm one history row per version. Restart the API and verify zero pending migrations.
6. On a disposable copy with pending changes, enroll a separate account lacking the necessary DDL privileges. Verify the API logs the failure and compatible reads continue. Re-enroll a properly scoped account, wait for the retry interval or restart the API, and check the pending version.
7. Start a disposable Production instance with the opt-in flag set. Verify the startup log reports automatic company migrations disabled and company history stays unchanged.
