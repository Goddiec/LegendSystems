# Legend Systems functional parity report

This report compares Legend Systems with approved IQora source `BackOffice-ERP` `main` at `9e2e5df008eeb52f6468a2c769cc65b32c30a156`.

Full functional parity is **not** claimed. The application was copied and rebranded, but live login, OTP, posting, reports, POS, Treasury calculations, licensing and tenant isolation were not executed against an isolated development database in this environment.

## Source and destination

| Item | Result |
| --- | --- |
| Source commit | `9e2e5df008eeb52f6468a2c769cc65b32c30a156` |
| Unfinished Treasury desktop-parity PR #34 | Not included |
| Prototype backup | Local branch `backup/legend-prototype` at `e51cdb053565b6850dbd6d703d3526ce2138d16b` |
| Migrations on source | 64 |
| Migrations on destination | 64 |
| API controllers on source | 135 |
| Web HTML pages copied | 165 |
| POS HTML pages copied | 19 |

## Copied projects

- LegendSystems.API
- LegendSystems.Web
- LegendSystems.POS
- LegendSystems.PrintAgent
- LegendSystems.Reports.Design
- LegendSystems.API.CentralAuth.Tests
- LegendSystems.API.MigrationGuard.Tests
- LegendSystems.API.Treasury.Tests
- tools

`LegendSystems.PrintAgent/appsettings.json` is tracked on IQora `main` and was force-added because the shared `.gitignore` excludes `**/appsettings.json`. It contains only local allowed origins.

## Module comparison

| Module | Copied from IQora main | Rebranded | Live tested here |
| --- | --- | --- | --- |
| Central authentication, registration, OTP | Yes | Yes | No |
| Company selection and company passwords | Yes | Yes | No |
| Company provisioning and licensing | Yes | Yes | No |
| Platform administration | Yes | Yes | No |
| Accounting, cashbook, year end | Yes | Yes | No |
| Inventory and warehouses | Yes | Yes | No |
| Sales, purchasing, approvals | Yes | Yes | No |
| Treasury dashboard and settings | Yes, from approved main only | Yes | No |
| Smart Procurement | Yes | Yes | No |
| Manufacturing | Yes | Yes | No |
| CRM | Yes | Yes | No |
| Payroll / HR documents | Yes | Yes | No |
| Reports and report designer | Yes | Yes | No |
| POS, cash-up, manager workflows | Yes | Yes | No |
| Print agent | Yes | Ports updated | No |
| Background workers | Yes | Internal lock names preserved | No |

## What was preserved

- Existing controllers, services, models, DTOs, middleware, migrations and business logic
- JWT authentication and `X-Company` routing
- DevExpress package references remain 22.1.15
- Internal protector purpose strings and the Head Office sync lock name
- Database migration identifiers, migration file contents and checksums
- Central authentication schema name `backoffice_auth`, used only through a separate configured connection string

## Independent configuration

- API `https://localhost:7361`
- Web `https://localhost:7155`
- POS `https://localhost:7115`
- Separate theme, token, company and API URL storage keys
- Separate JWT issuer and audience in the example configuration
- Separate User Secrets ID
- Production IQora hosts are not used as default API targets

## Build result

`dotnet build LegendSystems.sln -c Debug`

- LegendSystems.Web succeeded
- LegendSystems.POS succeeded
- LegendSystems.PrintAgent succeeded
- LegendSystems.API failed because DevExpress 22.1.15 is not available in this environment and NuGet resolved 25.1.3 instead

## Outstanding issues

- No isolated MySQL development database was available, so login, OTP email, posting, reports, POS and Treasury calculations were not executed
- API build requires a machine with DevExpress 22.1.15
- Some internal CSS class names such as `iqora-name` remain for compatibility; visible branding is Legend Systems
- Dark and light screenshots were captured from the static pages. Authenticated ERP and POS workflows were not exercised because the API could not be started without DevExpress 22.1.15 and an isolated database
- Prototype backup branch exists locally; pushing it depends on LegendSystems write access
- Owner Visual Studio testing is still required before merge or deployment
- Treasury desktop-parity work from unapproved PR #34 is not included and must wait until that work is merged into IQora `main`
