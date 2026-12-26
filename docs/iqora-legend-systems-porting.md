# Porting functional improvements between IQora and Legend Systems

IQora and Legend Systems are independent applications. Copy functional changes; do not copy branding, secrets, ports, or deployment settings.

## What may be copied

- Business rules, controllers, services, posting logic, and report calculations
- Database migration SQL, identifiers, and checksums
- Automated tests that do not embed product secrets
- Shared functional JavaScript that is not brand-specific

## What must stay separate

- Product names, logos, colours, typography, and user-facing text
- Project, assembly, and namespace identities
- JWT issuer and audience, signing keys, encryption keys, and cookies
- User Secrets IDs and local secret stores
- Database servers, credentials, and provisioning targets
- Ports, CORS origins, Electron application data, and Print Agent identity
- Deployment scripts, IIS sites, and environment configuration

## Controlled transfer

1. Start from a reviewed commit in the source repository.
2. Create a dedicated branch in the destination repository.
3. Copy only the functional files required by the change.
4. Reapply destination namespaces, project references, and branding.
5. Keep destination `appsettings`, User Secrets, ports, and CORS origins unchanged.
6. Preserve migration identifiers, SQL, and checksums exactly.
7. Keep compatibility headers such as `X-BackOffice-Central`, `X-BackOffice-Restore-Confirm`, and `X-BackOffice-Print` unless both applications change them together.
8. Keep the central schema name `backoffice_auth` inside each application's isolated database.
9. Build and test the destination application against its own database.
10. Open a draft pull request and wait for owner approval before merging.

Do not add a shared runtime package or shared database that would prevent either application from running independently.
