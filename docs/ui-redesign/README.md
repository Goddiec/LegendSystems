# Legend Systems visual identity redesign

**Latest owner-approved design standardisation:** [updated implementation, screenshot gallery and verification](standardisation/README.md). The information below records the first redesign pass.

## Scope and baseline

Base: `feature/full-iqora-migration` at `10259b41d2e9febb44719c12d94b5b9322de0ce6`.
The draft PR targets that migration branch, not the older prototype on main, so the review contains only redesign changes. No deployment, merge, production connection or database operation is part of this work.

The audit identified 165 Web and 19 POS HTML templates. Of these, 183 are interactive templates (161 use the existing ERP theme, 4 formerly standalone Web pages, 18 use the POS theme); one Electron A4 print template is intentionally excluded. See [coverage.md](coverage.md) for every template and the existing shared CSS/JS inventory. No separate digital receipt template was located in the repository; print/receipt generation is not modified.

## Implementation

- `brand/legend-design.css` is a screen-only foundation with purple `#9333EA`, secondary `#7E22CE`, light `#F7F7FA` and white surfaces, dark `#18181B`, semantic tokens, Plus Jakarta Sans, focus and component states, cards, forms, grids, tabs, dialog and reporting compatibility styling. Existing theme API and storage keys are retained. The foundation and OFL font files are identical in Web and POS because the applications deploy independently. Update both copies together; the regression guard enforces equality. Fonts are local, not loaded from third-party servers.
- Existing ERP and POS theme entry points import the foundation. Four standalone pages load it directly. Central admin, registration, treasury and POS native chrome receive local compatibility adjustments.
- `css/legend-workspace.css` gives the main shell a compact header, sidebar with expandable groups, an accessible collapse control, outline icons, workspace breadcrumb, responsive header controls and a consistent surface structure. Existing company, role, profile, theme, notification, sign-out, status and version controls remain connected to their original logic.
- Product and customer maintenance have redesigned headers, action toolbars, search, grouped cards and tab styles. Customer/supplier processing use grouped document details, delivery fields, summary, entry strip, scrollable transaction grid and actions. Existing functions, fields, validation, document types and posting semantics remain in place.
- Layout patterns draw on the supplied design references and the requested modern, spacious quality; they do not recreate reference-only demo data, KPI cards or new transaction features. Existing form workflows are retained.
- All existing JavaScript, services, DB migrations, auth configuration and print rendering code remain unchanged. The only new JavaScript observes presentation state for the sidebar and breadcrumb.

## Verification

| Check | Result |
|---|---|
| Static preservation | PASS: all 184 HTML templates compared; 9 modified templates retain original scripts, IDs, controls and event/data bindings. Every interactive template has a design entry point. Existing C#, API, DB, configuration and JS files are unchanged. Legacy A4 print template unchanged. |
| Foundation consistency | PASS: Web/POS copies and local font assets match. |
| JS syntax | PASS: new workspace script passes Node syntax check. |
| Presentation execution | PASS: isolated Chromium fixture runs actual theme scripts and new workspace script; verifies theme persistence, focus outline and keyboard Tab, sidebar expanded state across viewport changes, breadcrumb updates, POS theme API and no page errors. Fixture simulates the existing sidebar class mutation, not app.js navigation. |
| Before screenshots | PASS: 16 static layout renders across eight pages and two themes at 1366×768. |
| Priority page responsive checks | PASS: 112 static layouts (shell, product, customer, customer/supplier processing, central login, POS workspace and POS login; light/dark; 1024×768, 1280×720, 1366×768, 1920×1080, 2560×1440, 768×1024 and 390×844). No root horizontal overflow detected. Mobile header and customer document button overflow corrected and retested. |
| Broad template smoke check | PASS: 366 static renders of 183 interactive templates in both modes at 1366×768; no root horizontal overflow detected. This scan is not exhaustive accessibility or visual acceptance. |
| .NET build / integration tests | BLOCKED: dotnet SDK unavailable in this execution environment. |
| Actual authentication, OTP, company isolation, permissions, live forms and posting, accounting totals, print/POS hardware | PENDING: require owner-provided isolated test environment, credentials, databases and approved tooling. No live/shared IQora database or API was contacted. |
| Complete manual visual/accessibility review | PENDING: priority screenshots reviewed, broad templates smoke-rendered, but remaining complex dialogs, charts, dynamic grids and responsive breakpoints require manual QA. No claim that all inherited local styles or business-specific colours are removed. |

Screenshots are offline static renders. The harness strips application scripts and blocks non-local requests; no live data, authentication or transaction logic is run. Empty or default values are original template values, not new demo records. The index fixture mounts the existing product template to illustrate the shell; screenshot breadcrumbs are static until app.js is running. These are not proof of live behavior.

## Before / after screenshots

| Area | Before | After |
|---|---|---|
| Application shell | [Light](before-index-light.png) · [Dark](before-index-dark.png) | [Light](after-index-light.png) · [Dark](after-index-dark.png) · [1024×768](after-index-light-1024x768.png) · [Mobile](after-index-light-390x844.png) |
| Inventory | [Light](before-product-light.png) · [Dark](before-product-dark.png) | [Light](after-product-light.png) · [Dark](after-product-dark.png) |
| Customer | [Light](before-customer-light.png) | [Light](after-customer-light.png) |
| Process Customer | [Light](before-processcustomer-light.png) | [Light](after-processcustomer-light.png) · [1024×768](after-processcustomer-light-1024x768.png) · [Mobile](after-processcustomer-light-390x844.png) |
| Process Supplier | [Light](before-processsupplier-light.png) · [Dark](before-processsupplier-dark.png) | [Light](after-processsupplier-light.png) · [Dark](after-processsupplier-dark.png) · [1024×768](after-processsupplier-light-1024x768.png) · [Mobile](after-processsupplier-light-390x844.png) |
| Central login | [Before](before-central-login-light.png) | [After](after-central-login-light.png) |
| POS workspace | [Light](before-POS-index-light.png) · [Dark](before-POS-index-dark.png) | [Light](after-POS-index-light.png) · [Dark](after-POS-index-dark.png) |
| POS login | [Before](before-POS-login-light.png) | [After](after-POS-login-light.png) |

Detailed measurements: [before](before-visual-results.json), [after](after-visual-results.json), [all templates](all-visual-results.json). Full changed-file list: [changed-files.txt](changed-files.txt).

## Reproduce

From the repository root with Python 3, Playwright and Chromium installed:

    python tools/ui-redesign/check_redesign.py
    node --check LegendSystems.Web/wwwroot/js/legend-workspace.js
    python tools/ui-redesign/check_presentation.py
    python tools/ui-redesign/visual_check.py after
    python tools/ui-redesign/visual_check.py all

Use `CHROMIUM_EXECUTABLE` to select a local Chromium binary. For before shots, use `LEGEND_VISUAL_ROOT` pointing to a worktree at the baseline and run `visual_check.py before`. These commands do not start the ERP or API.

## Owner acceptance checklist (isolated environment only)

- Build `LegendSystems.sln` with the existing DevExpress version and run existing test projects. Do not enable automatic migrations on shared data.
- Verify login, email OTP, assigned company switch, expired sessions, permissions and licensing with isolated test accounts.
- Check each priority page using existing data: lookup, create/update/reject/delete as permitted, every tab, validation, serials, prices, images and user shortcuts.
- Check all customer/supplier document types, allocations, batch posting, values/tax/rounding, credit limits, inventory and ledger updates against expected isolated database state.
- Verify dynamic UI across all remaining modules, print previews, fiscal documents, POS hardware and responsive breakpoints. Test keyboard flows, focus, dialogs, contrast and console messages during real operations.
- Record findings and approve the exact commit only after successful testing. No merge or deployment is authorized by this draft.
