# MySQL account consolidation status

Central runtime identity and central migrations use `ConnectionStrings:DefaultConnection` against `backoffice_auth`. Standard API startup registers company access services with the installation connection. Windows local administration still requires its OTP and MFA keys and central fixture marker. Platform Administration provides full company backup exports. Platform Administration also has a signed data restore profile for compatible company schemas.

Company migration V084 installs or replaces the turnover view with SQL SECURITY INVOKER. Each authorized report preparation request replaces the view using the same V084 definition, then queries it before the browser opens the report. This requires the primary-account configuration and a valid company session with report and store permissions. MySQL requires CREATE VIEW and DROP to replace the view and SELECT on its source objects.

Run `Review-TurnoverViewGrant.sql` as an authorized DBA if the migration account lacks view privileges. Review generated grants against the active connection mode before applying them.

Run `Audit-LegacyBackOfficeAccounts.sql` with server-wide metadata visibility before considering account retirement. Check views, routines, triggers and events listed by the script. Review application deployments, scheduled jobs, backup clients, MySQL roles and active connections for each account. An empty dependency result covers only objects visible to the auditor. Retain existing accounts while BackOffice still uses their credentials. For a verified unused account, capture its grants, review a reversible lock, monitor, then review deletion separately.

## Installation credentials

Store the installation MySQL connection in local user secrets or the
deployment secret store as `ConnectionStrings:DefaultConnection`. Set
the configured server, port, username and password. Existing installations
must provide a valid DefaultConnection before upgrading. The central runtime
no longer loads separate authentication or migration connection strings or
Windows database DPAPI files. The former opt-in flag is ignored.

Remote connections require `SslMode=VerifyFull` and a certificate trusted for
the configured hostname. Keep company endpoints aligned with that server and
port and activate company access through the central registry. Configure HTTPS
origins, JWT signing, OTP and MFA separately from MySQL credentials.

### Windows administration

The Windows Development integration retains its protected OTP and platform
MFA keys and checks the central fixture marker. Registered company
assignments, report licensing and assigned-store restrictions still apply.

A platform owner with recent MFA
can supply a new company schema name in the provisioning wizard. The
worker uses the installation endpoint and account, rejects reserved and
existing schemas, applies the company migrations and registers the new
company inactive for the existing activation and assignment workflow.

The background processing registry chooses enabled jobs. It reads routing
columns only and opens both the processing registry and company connections
with DefaultConnection. A target must match the configured host and port
and an active company registry entry. The existing accounting licence check
still applies when enforcement is enabled. Remote processing requires
certificate and hostname verification.

Apply V084 through the standard company migration runner. Development can apply it on the next authenticated company request when `Migrations:AutoApply` is enabled. Production requires the approved migration deployment process. New company provisioning applies V084 through its existing migration step.

Run the isolated root-only test with
`Invoke-DisposableMySqlTests.ps1 -Configuration Release -ConfiguredAccountOnly`.
It checks the exact account list before and after three hosted provisioning jobs, V084 in every new schema, inactive company registration, company and store isolation, YTD view recovery and the DBA audit result.
Keep the prior deployment and protected configuration available until production acceptance and rollback planning are complete.
Company exports are available in Platform Administration. Use Platform Administration for the signed data restore profile. Review all remaining credential dependencies before retiring
any existing account.

| Path | Primary-account behavior | Required access |
| --- | --- | --- |
| Central identity and migrations | Fixed central schema and configured endpoint | Existing central DML and enabled migration DDL |
| Windows company sessions and scoped ERP reports | Company assignment plus configured endpoint and active company registry | Only the company operations granted to the configured account |
| Company migrations | Same endpoint and active registry checks before connecting | DDL and migration history DML in the target company |
| Windows company provisioning | New company schema entered by an authorized platform owner | Create the new schema and install its objects, including V084 |
| Turnover report preparation | Replaces and queries the company INVOKER view on each OK request | CREATE VIEW, DROP on the view, and SELECT on the view and its sources |
| Background processing | Enabled processing registry entry, approved endpoint and company schema | SELECT on `dataprocessingcentre.tblcompanies`, INSERT and UPDATE on processing audit tables, and company transaction DML |
| Company backup export | Platform owner with recent MFA exports an active registered InnoDB company using DefaultConnection | SELECT, SHOW VIEW, TRIGGER, EVENT, and applicable routine definition privileges |

A shared account can have MySQL privileges in multiple company schemas.
BackOffice therefore checks company identity, store assignments and the
approved target before opening the connection. Root belongs only in the
isolated local acceptance test. A production deployment needs a dedicated
configured account with grants reviewed by the DBA and a separate
end-to-end acceptance test.

### Restoring the Windows company selector

The local Windows registry uses IPv4 loopback for company endpoints. The
Development user secrets can use localhost. Both spellings now match the
same approved loopback endpoint at the configured port. Company services
register after the central fixture and schema checks. Platform features
still validate their protected MFA key.

Configure DefaultConnection in Development user secrets. Register and activate each company in Platform Administration and assign the ERP user. On the investigated machine,
the registry already contains demo, fuse_demo and company at 127.0.0.1:3306.
Keep schema provisioning and automatic migrations disabled when retesting
login against an existing database. Restart the rebuilt API and Web
processes to pick up service registration and configuration changes.

### Legacy account dependency review

These findings describe tracked source. The DBA must separately review live
grants and definers, deployed environment variables, protected settings,
scheduled jobs, backup clients and external applications. The audit SQL
prints review statements only and suppresses them until the installation
username is provided in the script.

| MySQL account | Tracked dependency or evidence | Safe to retire |
| --- | --- | --- |
| backoffice_auth_test | The Windows runtime and local bootstrap no longer depend on this account. Review older deployments and protected settings. | Unverified |
| backoffice_auth_operator | Local fixture maintenance now uses the installation account. Verify other administrator tools and deployed settings. | Unverified |
| backoffice_test | Historical Windows company setup instructions name the account. Legacy company connections can still consume protected credentials. | Unverified |
| bo_operational | Legacy provisioning accepts an operational account in its protected configuration. It is unnecessary for configured-account provisioning. | Unverified |
| bo_provisioner | Legacy provisioning accepts a separate provisioning account. It is unnecessary for configured-account provisioning. | Unverified |
| backoffice_auth_app | The central runtime no longer reads its dedicated connection setting. Verify external jobs and deployed consumers before retirement. | Unverified |
| backoffice_auth_migrator | Central migration startup no longer reads its dedicated connection setting. Review older deployments and bootstrap jobs. | Unverified |
| backoffice_company_migrator | No runtime literal found. Assigned-company migrations use DefaultConnection. Old administration endpoints and jobs still need review. | Unverified |
| backoffice_migration | No runtime literal found. Review existing migration configuration and DBA jobs. | Unverified |
| backoffice_intelligence_demo | No runtime literal found. Review deployed Intelligence configuration, object definers and legacy scoped company credentials. | Unverified |

The Windows local bootstrap uses the existing account from the environment variable `ConnectionStrings__DefaultConnection` and retains the local fixture and interactive owner checks. It creates no MySQL accounts. The hosted background processor no longer reads or decrypts stored MySQL credentials. Existing columns remain in place for other deployed consumers. Backup and restore and the complete installation cutover still require
acceptance testing. Retain all legacy accounts while these checks are open.

### Module connection review

- Scoped reports, Intelligence query execution and conversation history use
  the registered company connection. Intelligence queries retain their
  read-only transactions and existing store and report permission checks.
- POS connection testing, login and manager authorization resolve active
  companies on the installation endpoint. ERP/POS user password checks are
  independent of the installation MySQL account.
- Licence metadata uses the central installation connection. Background
  posting checks the active company and accounting entitlement before opening
  the company connection.
- Legacy reporting paths and several ERP controllers still build connection
  strings directly from DefaultConnection. The scheduled SARS monitor also
  reads its default schema directly. Their full live multi-company regression
  coverage remains outstanding.
- The current Backup and Restore page is a prototype. Its arbitrary target
  selectors and uploaded SQL filenames do not establish authorization. A
  restore backend must validate the archive and destination separately and
  require a server-verified destructive-operation confirmation before changing
  company data.

The MigrationGuard executable also supports `--installation-tls-only`. Point
`BACKOFFICE_TEST_TLS_CONNECTION` at a disposable MySQL instance on an
ephemeral port with host `localhost.`, an existing named fixture account,
a `backoffice_auth` schema, `SslMode=VerifyFull` and a trusted fixture CA.
Use a server certificate with a DNS name for localhost and no IP address
identity. The test verifies encrypted login and rejects the same server at
127.0.0.1 because the IP is absent from the certificate. This exercises the
remote TLS policy on loopback. Deployment networking and CA rotation still
require live acceptance.

### Company database backup export

Configure `CompanyBackup:MySqlDumpPath` with the absolute path to the trusted
MySQL 8.0 client executable on the API host. The existing installation
account needs visibility into all objects it must export, including stored
routines, and the required MySQL privileges. See the
[MySQL mysqldump manual](https://dev.mysql.com/doc/refman/8.0/en/mysqldump.html).
No extra MySQL account is needed. Remote dump connections use
`VERIFY_IDENTITY` and configured PEM certificate settings.

In Platform Administration, open Companies and choose **Download backup**
for an active company. A platform owner needs a recent MFA sign-in. The
browser must support streaming to a file selected by the user. Keep the
downloaded SHA-256 value separately and compare it before using the archive.
Treat the backup as confidential company data.

The API spools one gzip archive at a time using the API account's temporary
directory. Give that directory private permissions and sufficient free
space. `CompanyBackup:MaximumSqlBytes` caps uncompressed output, with an 8 GiB
default. Backup generation times out after one hour. Schedule the export
outside schema changes and other DDL. Transactional consistency requires
InnoDB tables. Central records, database accounts and server grants are
outside the company export.

### Application-managed restore

Configure a private random 32-byte base64 key in the deployment secret
store as `CompanyBackup:RestoreSigningKey`, and an existing private directory
outside web roots as `CompanyBackup:CheckpointDirectory`. Use the same key
to export and restore. Keep the key available for retained archives and
checkpoints. Treat archive and checkpoint contents as confidential.

In Platform Administration, choose **Download restore archive** for an
active company. The `.bor` format contains signed data values, the company
ID and endpoint, and a layout and migration-history fingerprint. A SQL or
gzip dump is never accepted by this route. Select **Restore data** and
type `RESTORE <database>` with a recent owner MFA sign-in. Check **Restore
status** if the request does not return. Verify an uncertain commit against
the server checkpoint before acknowledging it.

This implementation restores data into the same company and compatible
schema. It does not recreate schema objects. Size is bounded to 32 MiB per
archive and 256 KiB per field. Foreign-key dependencies, triggers, stored
routines, events, non-InnoDB tables, DEFINER views, and unsupported column
types fail closed. The normal ERP schema includes the sales-header trigger and foreign keys, so this profile does not restore the full ERP schema.
The current installation account must already have complete metadata
visibility, without partial revokes, and the required SELECT, INSERT,
DELETE, LOCK TABLES and CREATE TEMPORARY TABLES privileges. No grants are
changed by BackOffice.

Values are staged in connection-private temporary tables. MySQL table
locks drain other writers to the target tables and prevent concurrent
target changes during the checkpoint and transactional cutover. The API
also rejects routed traffic and skips background posting for the destination
during maintenance in the restoring process. Do not run schema changes
during this operation. Cross-process data locking belongs to MySQL, while
the web status and uncertain-commit acknowledgement gate are process-local.
Recovery checkpoints and central audit events survive a process restart.

To test with a real local MySQL client on a disposable instance, run
`LegendSystems.API.CentralAuth.Tests/Invoke-DisposableMySqlTests.ps1 -Configuration Release -BackupChecksOnly`.

Run the same disposable provisioning fixture with
`-NamedInstallationAccount` in place of `-ConfiguredAccountOnly` to use
`installation_fixture` as the sole non-system MySQL account. The fixture
renames its initializer account before BackOffice connects, preserving that
account's broad test privileges. This fixture does not validate a production
least-privilege grant set. Combine `-NamedInstallationAccount` with
`-BackupChecksOnly` to test export, checksum, and native-client recovery of
the exported archive into the original disposable company schema. That
round-trip does not exercise an application restore endpoint.