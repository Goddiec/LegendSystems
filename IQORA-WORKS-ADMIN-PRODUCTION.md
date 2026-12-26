# Works Admin production operations

This increment registers the existing company worker in Production only when
Works Admin is correctly enabled and CompanyProvisioning:Enabled is true.
It uses DefaultConnection and the registry's endpoint and schema restrictions.
The existing recent-MFA and owner checks still apply. The worker does not create
MySQL accounts or overwrite an existing schema.

## Amend the existing secured API configuration

Use appsettings.Production.template.json as a reference. Merge, rather than
replace, the following settings after the corresponding checks below:

    "CompanyLicensing": {
      "Enabled": true,
      "Enforce": false,
      "RemindersEnabled": false
    },
    "CompanyProvisioning": {
      "Enabled": true
    }

Preserve the current DefaultConnection, JWT and legacy encryption settings,
PlatformAdministration:TotpKey, EmailOtp:Key, SMTP credentials and exact approved
origin arrays. Preserve the current background-processing configuration and
company registrations. Keep CentralAuthMigrations:Enabled and
Migrations:AutoApply disabled for routine production startup. The company
provisioning worker applies migrations within its new, verified company schema.

### Licensing rollout

The licensing, subscription and module endpoints require CompanyLicensing:Enabled.
V010 supplies the licence store, V011 the subscription package structure, and
V012 the module registry. Verify the central V013 history using the read-only
verifier described in LEGEND SYSTEMS-WORKS-ADMIN.md before changing feature flags.

Keep Enforce=false during inventory and setup. List every active (and every
planned) company. Review active dates, suspension, grace, allotted users and
stores, approved modules including POS, and any store or till limits the system
actually enforces. The following first-pass inventory excludes no active company:

    SELECT c.id, c.company_code, (l.company_id IS NOT NULL) AS has_licence,
           l.starts_at, l.expires_at, l.suspended, l.max_users, l.max_stores
    FROM tblcompanies c
    LEFT JOIN tblcompanylicences l ON l.company_id=c.id
    WHERE c.status='Active'
    ORDER BY c.id;

Review package assignments and effective modules in the admin portal. Test ERP
and POS sign-in, company switching, posting, scheduled processing and reports on
a representative nonproduction clone with enforcement before considering enabling
it on the live API. No licence or entitlement is created by this deployment.

### Provisioning

Use an installation account restricted to the intended endpoint and approved
company schema names. Keep VerifyFull and certificate hostname validation for
remote MySQL. Independently review SHOW GRANTS FOR CURRENT_USER on the approved
endpoint. The existing account needs central reads and queue, registry, assignment
and audit writes. On each preapproved new schema, have the DBA review only the
DDL and DML required by the release scripts. A scoped example for DBA review is:

    GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX, DROP,
          CREATE VIEW, SHOW VIEW, TRIGGER, REFERENCES,
          CREATE ROUTINE, ALTER ROUTINE, EXECUTE
    ON approved_company_schema.*
    TO 'existing_installation_account'@'approved_iis_host';

Replace the placeholders only after reviewing the exact schema and migrations.
The application does not execute this GRANT. Remove privileges unnecessary for
the reviewed workflow. Avoid global grants, GRANT OPTION and CREATE USER.
An arbitrary future schema cannot safely be provisioned with a schema-specific
grant for a different name. Preapprove the intended name and test its privileges
on a disposable equivalent before enabling production creation.

The existing owner workflow accepts a verified initial company administrator,
tracks job progress, applies schema migrations, and registers the company
inactively. Review its connection, assign the approved company administrator
and licence, then activate it through the portal. Licence selection is a separate
existing workflow. A failed job can leave a partial schema. Keep its status and
logs, verify ownership and have the DBA review recovery. Do not retry by
dropping or overwriting that schema automatically.

## Deploy and verify

Publish both API and Web Release packages to clean staging folders. Deploy the
Web package to the existing dedicated Works Admin site using the same host,
bindings and settings. Existing ERP and POS code does not require republishing
for this increment. Follow LEGEND SYSTEMS-WORKS-ADMIN.md for the IIS stop, backup and
overlay sequence, preserving appsettings files and web.config.

Before enabling either feature, run the staged API with
--check-platform-admin-config and --contentRoot C:\WebApps\LegendSystems.API under
the same effective settings as IIS. It reads configuration, central schema
history and feature tables. A PASS for a feature table proves read access only.
It cannot prove CREATE DATABASE or other DDL permissions, send SMTP mail or
run provisioning jobs. Validate those separately on disposable infrastructure.

After rollout, verify owner email OTP and resend, safe SMTP status, licensing
lists with enforcement off, authorized company selection, a report and a POS
read, and the owner-only company provisioning options. Submit a production
creation job only for the approved company and schema.

Rollback the feature toggles separately. Stop accepting jobs and allow any
running provisioning operation to reach a recorded terminal state before
disabling its worker or recycling the pool. To revert binaries, restore the
prior package and retain production secrets, schema and migration history.
No new migrations are included in this increment.

## Optional SMTP editor for Works Admin

The editor is disabled by default. It is separate from customer registration and
password-reset SMTP. Keep the existing PlatformAdministration:Smtp values as a
known working recovery configuration, including its password.

To enable the editor after testing on staging, create a dedicated absolute local
directory outside the sites and document roots. Give the API app-pool identity
Modify access and restrict other access to system administrators. Use a single
API worker process, enable **Load User Profile** for that IIS pool, and keep
the same pool identity. Example settings to merge under PlatformAdministration:

    "SmtpManagement": {
      "Enabled": true,
      "Directory": "C:\\ProgramData\\Legend Systems\\WorksAdminSmtp",
      "OwnerEmail": "REPLACE_WITH_EXISTING_VERIFIED_OWNER_EMAIL"
    }

Only the installed relay host and port are allowed in the editor. Change these
through the secured IIS configuration if moving to a different relay. STARTTLS
is mandatory. Sign in with recent MFA, send a test to the registered owner,
and enter its six-digit confirmation to save. A rejected, expired or unconfirmed
test leaves the active relay unchanged. The saved configuration is protected by
Windows DPAPI for the app-pool identity and must be kept outside Git and the
deployment package. Keep an existing session open and verify a fresh sign-in
in another browser context after saving.

If the new relay fails, set SmtpManagement:Enabled to false and recycle the
API pool to restore the installed relay. Disabling the editor leaves the
protected override file in place. Review or securely move it out of that
directory before enabling the editor again. No database changes are required.

## OTP policy

In OTP Configuration, the owner can adjust
expiry, resend cooldown, sends per hour and verification attempts after
signing in with recent MFA. Changes are audited in the central database.
Production keeps both resend controls mandatory, with expiry of 1–5 minutes,
cooldown of 60–300 seconds, 2–5 sends per hour and 2–5 verification attempts.
The existing 15-minute lockout, account verification method, keys and delivery
settings remain installation-controlled.

## Scope still pending

The Add Platform
Administrator action leads to the existing owner-only grant for a verified
central user. Invitations, new-account creation, per-module platform roles and
MFA-method assignment still require separate work. Subscription selection is not
part of the provisioning form. Do not treat this increment as full production
acceptance for those capabilities.

## Works Admin navigation and provisioning status

For this increment, publish the Release LegendSystems.API package to the API
staging directory and LegendSystems.Web to the dedicated Works Admin staging
directory. The same Web package supplies both hosts, but the customer ERP
site and POS do not need republishing for these changes. Back up the existing
IIS deployments and retain their appsettings, secrets and web.config. There
are no new settings or migrations. Roll back by restoring the previous API
and Works Admin Web packages after any running provisioning job has finished.

On staging, open the Works Admin login at narrow and wide viewport sizes.
Check that both website links open #/ in the current tab
and Return to Web sign-in opens https://localhost:7155/central-login.html
in the current tab. Verify the website action remains available during OTP
and authenticator enrollment, on the signed-in dashboard, and after sign-out.

During a disposable provisioning run, the API reports schema statements
processed by the active worker. The existing durable stage remains the
fallback when querying another process or after a restart. The final
success, failure and registration states remain persisted. Counts include
statements reviewed and skipped by the provisioning allowlist.

### Initial local ERP administrator

Configured-account provisioning requires a local administrator username
and a 12–128 character password with confirmation. The defaults are admin
and user code 001. The verified central email identifies the linked user.
Preserve the existing Security:CryptoKey and the API Data Protection key
ring. The queued password is protected for the specific job and expires
after one hour. Wait for queued jobs to finish before upgrading or rolling
back. An older queued job with no protected administrator password fails
before creating its database. Review the failed job before resubmitting.

The configured DefaultConnection needs SELECT and INSERT on company
tblusers and tblusergroups, and access to the central company, assignment
and audit tables. Registration, initialization and the assignment commit
together once the schema has been built. The company stays inactive until
approved. Store, till and licensing restrictions still apply.

For a previously provisioned company, sign in as Platform Owner with recent
MFA, suspend the company, open its details and choose Initialize missing
administrator. The action uses the verified central user from the successful
provisioning job. Existing credentials and group permissions are preserved.
The operation rejects unlinked local accounts, conflicting identifiers and
unapproved targets. Keep the company inactive until access has been reviewed.

Republish LegendSystems.API and LegendSystems.Web for the dedicated Works Admin
site. There are no new settings or migrations. Roll back the binaries after
running jobs reach a terminal state. Preserve the existing company data,
configuration, and encryption and Data Protection keys. A rollback does not
remove a company administrator already created by this release.

## Company default data and repair

The configured-account worker seeds store 001 in both store tables, the
CASH account, the 87-account starter chart for ledger scopes 000 and 001,
the 24 ledger classifications, customer/supplier/inventory categories,
price lists, posting groups, and basic POS settings. It uses the financial
periods supplied in the interview. It assigns the verified initial ERP
administrator to store 001 in the same transaction as the central mapping.
Runtime POS store, till, licence and company controls still apply.

### Legacy INSERT review

The exact numbered upload was unavailable in this checkout. The review used
the available Downloads/NewCompanyController.cs and checked the matching
script in LegendSystems.API/Controllers/NewCompanyController.cs.

| Classification | Legacy targets and disposition |
| --- | --- |
| Essential company defaults | tblmultistore, tblstores, the CASH row in tblcustomers, tblledger, tblentrytype, tblgroups, tblpricelist, tblcustomercategories, tblsuppliercategories, tblinventorycategory and tblparameters2. The dedicated seeder supplies reviewed values. tblparameters and tblledgerparameters remain owned by the existing company/accounting setup. tblusers and tblusergroups remain owned by the administrator initializer. |
| Optional reference or configuration | tbldescription and tblincoterms are existing approved reference seed scripts. tblbarcodelabels, tblportdestination, tblcontainerparameters, tblprocsettings and tblprocplanningpolicy are optional configuration and stay out of the core seed. The operational administrator can configure these features when needed. |
| Country-specific | tbltaxtypes: confirm tax configuration before activation. The South African starter profile includes the legacy 15% standard code and the separate zero-rated code. Other countries receive the zero-rate reference placeholder, with no inferred standard rate. The other legacy special-use tax rows require separate country review. |
| Excluded or unsafe | Legacy store API hash, integration values in tbltwilioparameters, and legacy administrator seed credentials. Stock, customer imports, posting and matching data, tblprocabc, tblprocforecast, tblprocforecastdaily, tblprocstockcoverage, tblprocsuggestedpo, tblprocrebalancing and tblmatch are not copied. DML inside permitted trigger/procedure definitions is retained as executable business logic, not replayed as seed data. |

### Repair and deployment

- Publish LegendSystems.API to the API site and LegendSystems.Web to the dedicated
  Works Admin site. The changed Web files are central-admin.html and
  js/central-admin.js. Preserve existing IIS settings and installed credentials.
  There are no migrations. This change does not publish a POS package.
- Before offering repair, configure the existing CompanyBackup:MySqlDumpPath
  and CompanyBackup:CheckpointDirectory values if missing. Use the existing
  installation account, verified TLS, and grants for consistent schema
  export, reads and inserts. Put the checkpoint directory outside web roots
  and deployment folders and restrict its access to the API identity and
  authorized backup operators.
- As the Platform Owner, suspend the previously provisioned company, open
  its details, and choose Preview missing defaults. The preview is read-only.
  Review the table counts and the selected database. With recent MFA, choose
  Back up and add missing defaults and type REPAIR followed by that database
  name. The API retains a checksummed compressed MySQL backup before issuing
  the first INSERT. Existing store, customer and ledger records are preserved.
  If an original administrator has no mapping, resolve it through the existing
  administrator setup action. Confirm locale, tax, stores, accounting,
  licensing and till configuration before activating the company.
- Roll back by restoring the previous API and Works Admin Web packages after
  jobs reach a terminal state. Package rollback leaves committed records and
  retained backups in place. Treat a database rollback as a separate
  authorized recovery operation. Verify the SHA-256 and test restoration in
  a disposable schema first. The retained SQL dump is a DBA recovery artifact,
  with its own restore procedure separate from the application-managed archive.
