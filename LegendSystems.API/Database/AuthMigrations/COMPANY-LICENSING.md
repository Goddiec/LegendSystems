# Company licensing

## Central migration and rollout

V010__company_licensing.sql adds licence settings, module entitlements, renewals, manual payments, audit entries and reminder claims to backoffice_auth. The central migrator uses its existing history, checksum and lock. No company database migration is required. Use the existing central migration credential for DDL and keep credentials in the approved secure configuration. The runtime credential needs the central application's usual SELECT, INSERT and UPDATE access. Keep cloud migration auto-application disabled.

1. In Visual Studio, open the solution from the feature worktree and select the HTTPS API and Web development profiles. Configure central authentication and company sessions using private configuration and disposable copies of the central and company databases.
2. Point the central migration connection at the disposable backoffice_auth database. Enable CentralAuthMigrations__Enabled for that local run and check that version 010 is installed once. Restart and verify its checksum and history are unchanged. Disable the migration setting again.
3. Set CompanyLicensing__Enabled=true and leave CompanyLicensing__Enforce=false. Sign into central administration as the platform owner with MFA, open Licences & Subscriptions and configure existing companies. During company registration the optional licence step opens after the company is saved.
4. Give two assigned test companies distinct licences, module selections and operating limits. Rehearse access using ERP and POS accounts before enabling enforcement. Known ERP routes are classified in CompanyLicensingPolicy. Review newly added or unmapped company routes before rollout.
5. Set CompanyLicensing__Enforce=true on the disposable environment and restart the API. Use the matrix below. Check company selection, existing sessions and installed POS clients before enabling enforcement elsewhere.
6. If testing email, set CompanyLicensing__RemindersEnabled=true and CentralRegistration__LiveDeliveryApproved=true and use the existing central SMTP settings with a test mailbox. CompanyLicensing__ReminderDays defaults to 14, 7, 3 and 1. A reminder claim is unique per company, expiry and interval. A failed send is logged and its claim is retained to avoid automatic duplicate sends.

All licensing switches default to false. The enabled flag exposes licensing administration and status while existing business access remains available. Enforcement also activates the licensing feature and denies business operations when a required entitlement cannot be verified. An expired company can use explicitly classified reads through an authorised central company session. Suspended and unlicensed companies cannot open a business session. Existing ERP permissions still govern access and an expiry never deletes company data.

## Platform owner API

Paths are relative to /api/central-admin. HTTPS and platform-owner authorization apply to every endpoint. Writes also require recent MFA. Use the registered central company ID, and send dates as ISO 8601 UTC timestamps.

| Method and path | Purpose |
| --- | --- |
| GET /licences?search=&status=&page=1 | Company listings, subscription counts and seat usage |
| GET /licences/{id} | Licence settings and current store usage when available |
| GET /licences/{id}/history?page=1 | Renewal, payment and audit history |
| POST /licences/{id}/settings | Create or edit the plan, dates, grace period, limits, modules, and notes |
| POST /licences/{id}/renew | Renew and optionally record a manual payment in the same transaction. Submit the current revision and reuse the same operation ID for a retry |
| POST /licences/{id}/status | Suspend or reactivate with the current revision |

For exact payload properties see CompanyLicence.cs. A stale revision returns HTTP 409. Payment recording is manual and attached to renewals.

## Local validation matrix

| Scenario | Verify |
| --- | --- |
| New and existing company | Register a synthetic company and assign a trial. Confirm existing unlicensed companies still work with enforcement off. Turn enforcement on and verify unlicensed access is denied. |
| Calendar and renewal | Try a Jan 31 monthly start and a Feb 29 annual start. Renew an active subscription from its expiry, an expired subscription from the current date and an expired subscription with an explicit new start. Retry an identical renewal request and confirm one renewal, payment and audit entry. |
| Grace and existing tokens | Use a short custom period or expired test dates. Check writes during grace, then retry with the same token after grace. Verify approved reads remain available, mutations fail and central sign-out and switching still work. |
| Company assignments and modules | Switch between two assigned companies with different licence states. Try changing X-Company on an existing token and requesting a licence write as a company administrator. Check a licensed module with and without the required ERP permission, then remove the licence module while the user is still signed in. |
| Suspension and restoration | Suspend an active company with an open ERP or POS session and repeat a transaction. Reactivate or renew and confirm eligible access returns on company reopen. |
| Concurrent seat and store limits | Leave one place available and submit two parallel assignment or store-create requests. Verify at most one succeeds. Lower a limit below existing usage and check the warning and preservation of existing records. |
| Migration and email | Run the disposable central migration twice, check one V010 history record and repeat the same reminder job for one expiry and interval. Simulate SMTP failure and confirm business operations continue. |
| Visual and compatibility | Toggle Light and Dark Mode, use a narrow viewport, and review registration, settings, renewal, payment and audit views. Test operational login and refresh, installed POS routes and background transaction handling against the disposable companies. |

Offline checks cover licence calculations, state and decision rules, migration resource structure and synthetic portal rendering. The local matrix exercises MySQL, real authentication and SMTP behaviour.
