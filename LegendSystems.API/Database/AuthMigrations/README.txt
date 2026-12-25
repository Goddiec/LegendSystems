Central authentication Phase 1

Current request path
  Web and POS send the selected database as X-Company to /api/auth/login.
  AuthController builds an operational connection from DefaultConnection,
  verifies the legacy company password, reads tblusers and tblusergroups, and
  issues the existing JWT. Company controllers and transaction context
  factories open a company-scoped connection. The operational migration
  middleware remains separate, with automatic migration enabled only by explicit Development configuration.

Central database
  backoffice_auth holds identity, status, roles, company mappings, verification
  and reset records, sessions and refresh token digests, audit records,
  provisioning history and settings. See V001 for keys and constraints.
  tblusercompanies associates one central user and one company with the
  existing local user ID. The association is unique in both directions within
  a company. Operational users, groups, permissions, and transaction ownership
  stay in their original company. Platform roles convey no company assignment.

Apply the central migration only after approval
  Use MySQL 8.0.20 or newer and a dedicated empty backoffice_auth schema with
  utf8mb4. A database administrator can create it on an approved server.
  Apply V001__central_auth_foundation.sql explicitly with a migration account
  scoped to that schema. The migration uses USE backoffice_auth and performs
  no company database operations. The final transaction writes schema_version
  1. MySQL DDL commits independently. If application fails partway, inspect
  the schema before any further action. For a disposable fixture, recreate
  the fixture. For an approved existing central environment, use a reviewed
  recovery procedure.

  Keep schema DDL credentials separate from runtime credentials. Set
  ConnectionStrings__CentralAuthConnection using an approved secret provider
  or a process-only environment variable. Its ordinary format is:

      Server=<approved-host>;Port=<port>;Database=backoffice_auth;User ID=<account>;Password=<private>;SslMode=VerifyFull

  Remote connections require verified TLS. The application does not fall back
  to DefaultConnection. No central connection is opened at ordinary Phase 1
  startup. Development can opt in to the existing protected local central credentials.

Initial platform owner
  Use the private terminal of an authorised operator. Verify the owner's
  email independently and generate a unique password with a password manager.
  Use a temporary dedicated account for bootstrap, restricted to the central
  schema, with only the SELECT, INSERT and UPDATE permissions required for
  tblsystemsettings, tblroles, tblusers, tbluserroles and tblauthenticationaudit.
  A DBA can grant the permissions per table and remove the temporary account
  immediately after bootstrap.

  Set BACKOFFICE_CENTRAL_AUTH_BOOTSTRAP only in the provisioning process
  environment, using the private bootstrap connection string with an approved
  loopback address. Do not pass it as a command argument. From a built API
  project, run:

      dotnet run --no-build --no-launch-profile -- --provision-central-owner

  The command prompts for email verification attestation, identity and a
  masked password. It starts neither the web host nor company migrations.
  Role assignment, the audit record and the consumed marker commit together.
  Concurrent and later bootstrap attempts cannot add another owner. Clear
  the process variable and revoke the temporary database account afterward.
  The owner is marked as requiring MFA. Phase 1 issues no central identity.

Tests
  Build and run BackOffice.API.CentralAuth.Tests. To include actual MySQL
  constraints and concurrent bootstrap, run Invoke-DisposableMySqlTests.ps1
  from the test project after building it. The runner starts a dedicated
  loopback-only instance on an ephemeral port with new temporary data and
  credentials, then removes it. It never uses the installed service or demo.

Phase 2 Web registration
  Apply V002 explicitly after V001 on the approved central schema. V002 adds
  the resend marker and lookup indexes. Keep automatic migrations disabled.
  Local central OTP uses the encrypted mailbox unless live delivery is explicitly enabled.
  The disposable integration suite applies both migrations and uses an
  in-memory email sink. It does not send SMTP.

  The ordinary host exposes /api/central-auth/register,
  /api/central-auth/verify-email and /api/central-auth/resend-otp. Registration
  remains unavailable until approved deployment configuration enables both
  CentralRegistration__Enabled and CentralRegistration__LiveDeliveryApproved.
  Provide a private base64-encoded OTP HMAC key (at least 32 random bytes),
  CentralAuthConnection and SMTP Host, Port, From, Username and Password
  through the approved secret provider. Use STARTTLS. Do not put any values
  in launch profiles, client scripts, or source control.

  A committed registration or resend queues delivery in memory. Restarting
  the API or delivery failure can drop mail. The user can request a new code
  after the cooldown. Rotating the OTP HMAC key invalidates outstanding
  codes. Maintain a retention policy for expired codes and audit data. The
  per-IP limiter is process-local. Before enabling public registration across
  multiple instances, add a shared edge rate limit and configure trusted
  proxy handling so untrusted clients cannot spoof the limiter key.

  Web browser and hosted Web Electron use the same Web pages and API URL
  configuration. POS retains the existing password-only endpoint, JWT,
  company selection, till settings and local user IDs. Phase 2 does not issue
  central identity or company-scoped tokens, and email verification stops at
  PendingApproval without company grants.

Before Phase 3
  Add compromised-password screening and confirm the registration policies
  and mail provider before public rollout. Before issuing any central
  identity, verify account status and MFA as applicable. Use separate
  validation schemes for platform and company-scoped tokens. The legacy
  JWT does not bind a company. Audit existing direct database connections
  and EF1002 warnings, and enforce X-Company/token agreement for all new
  Web company-scoped requests before enabling company selection.
