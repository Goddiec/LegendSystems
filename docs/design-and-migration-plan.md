# Legend Systems design and migration plan

## Purpose

Create Legend Systems as an independent application and repository. Keep the existing IQora / BackOffice-ERP application untouched. Use the latest approved stable BackOffice-ERP source (`main` at `9e2e5df`) as the functional baseline after the visual prototypes are approved.

This document is the approval plan. The current deliverable is the design system and working prototypes, not a full module restyle.

## Design reference

LORO (`https://loro.co.za/`) was inspected as visual inspiration only. No LORO source, logos or branded assets were copied.

Observed LORO patterns worth adapting:

- Full-bleed photography with a dark overlay
- Transparent header over the hero
- Large centred headline with one italic accent phrase
- Compact centred authentication card over the same photography
- Rounded mobile menu sheet
- Hairline borders, modest shadows, generous section spacing
- Violet used as a primary action colour

Legend Systems uses its own palette, logo, copy and photography:

- Primary `#9333EA`, accent `#7C3AED`
- Dark background `#18181B`, dark cards `#27272A`
- Light background `#F4F4F5`, light cards `#FFFFFF`
- Plus Jakarta Sans
- Original Legend mark

Photography is from Unsplash and is used only in the prototype.

## Current application findings

The approved ERP is a multi-page ASP.NET / static HTML application:

- Company login: `login.html`
- Central registration and OTP: `register.html`, `verify-email.html`
- Platform administration: `central-admin-login.html`
- Workspace shell: `index.html`
- Financial dashboard: `dashboard.html`
- Treasury: `treasury-dashboard.html`
- Sales workspace: `salesworkspace.html`
- POS: `BackOffice.POS`

The current visual system is IQora navy and gold, with page-level CSS duplicated across many HTML files. Authentication, JWT, `X-Company` routing, company password checks and OTP services must stay in place. Only the presentation layer should change after approval.

## Prototype scope for approval

1. Public landing page
2. Login
3. OTP verification
4. Company selection and company password
5. Main ERP workspace
6. Financial dashboard
7. Treasury dashboard, including stock ageing tooltip and funding statuses
8. Sales invoice processing
9. POS

Each prototype supports dark and light themes through one shared stylesheet and script. Sample data is labelled as sample data.

Additional auth screens included for review: registration, password recovery and platform administration login.

## Migration approach after approval

1. Create the independent Legend Systems repository from approved `main`.
2. Introduce `css/legend.css` and shared components. Stop adding page-level colour rules.
3. Restyle authentication without changing API contracts or security controls.
4. Restyle the workspace shell, then dashboards, then transaction pages, then remaining modules.
5. Keep iframe pages on the same theme tokens so a theme change applies immediately without signing out.
6. Preserve DevExpress 22.1.15, JWT authentication, company database isolation and existing migrations.
7. Do not merge or deploy until the owner tests and approves.

## Out of scope until approval

- Changing IQora branding or files
- Rewriting business logic, SQL or authentication providers
- Production deployment
- Applying the new design to every remaining module
