# Legend navigation acceptance register

Baseline: `f8efe23c40eb8ddf4d64a0cc3123425a7b5d5ae8`; branch `feature/legend-ui-redesign`. Existing draft PR #2 only.

## Cause and fix

The shell contained an inline flyout component whose navy backgrounds, white foreground, gold hover and border/radius resets overrode the shared theme; the older sidebar text rule also overrode active rows. Nested panels were fixed positioned inside a scrolling sidebar, with a single open-time positioning calculation. The component is replaced by a shared screen-only stylesheet and presentation-only controller. It uses the browser's manual popover top layer (supported by current Chrome/Edge and the project's Electron 35), while retaining the original DOM hierarchy so delegated route and permission logic remains unchanged. All tree labels, routes, permission attributes, app.js, authentication, fiscal templates and Product page sources are unchanged. No schema/configuration changes.

- Menu surfaces: #FFFFFF / #080808; borders #E4E4E7 / #262626; normal text #18181B / #F5F5F5; hover #F4F4F5 / #171717; selected #F3E8FF / #241033 with #7E22CE / #D8B4FE text.
- Same 10px container radius, 7px item radius, 34px minimum item height, spacing, 270px flyout width and typography in both themes.
- Menu edge clamping and left/right flip use measured rendered bounds. Internal vertical scrolling, resize and scroll repositioning, sibling closure, deepest Escape, focus restoration, arrow/Home/End navigation, disabled guards and outside click (including embedded ERP modules).
- Native button tab/Enter/Space behavior and original app.js navigation handlers are retained; no new business routes are introduced.

## Verification outcome

**432/432 branch/theme/resolution checks passed** (36 existing branches × 6 resolutions × 2 themes). All 25 flyout branches and 11 first-level sidebar groups were exercised, including every existing deepest submenu. 125 existing direct submenu destinations dispatched via the actual unchanged app.js click handler. Seven interaction checks passed. No page JavaScript exceptions in the isolated harness. Normal/selected text measured at least WCAG 4.5:1 for the opened menu and ancestors; exact palette, borders, radius, viewport bounds, reachability/hit-testing, live theme switch and measured item geometry were checked. All six sizes had no root horizontal overflow.

Screenshots are actual browser captures of the application's index.html and Product template, using the real navigation component, theme, root and route-dispatch handlers with **no network/data-backed scripts or API/database calls**. The blank product form and company placeholder are intentional: no production or customer data was used. The screenshots include the complete workspace and the explicitly opened branch; root-only screenshots are included for ordinary sidebar groups. Both modes are captured at 1366×768. Supplier Category is a single existing leaf on Edit Supplier; unlike customer and inventory, it has no further category submenu. It was not given an invented hierarchy.

The historical expanding Dashboards group in source is commented out; its two live direct navigation links were exercised instead. The edge-flip/long-scroll check temporarily inserts a synthetic additional nested presentation branch into the isolated browser fixture (not the source or routes).

## Branch register

Each resolution cell is light / dark. Depth counts the first-level inline sidebar submenu as 1. The leaf count is the number of directly contained destinations; nested leaves are counted in their own rows.

| Branch | Depth | Direct destinations | 1024×768 | 1280×720 | 1366×768 | 1440×900 | 1920×1080 | 2560×1440 | Open-menu captures |
|---|---:|---:|---|---|---|---|---|---|---|
| Edit Inventory | 1 | 5 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](inventory-light.jpg) · [Dark](inventory-dark.jpg) |
| Edit Inventory → Category | 2 | 4 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](inventory-category-light.jpg) · [Dark](inventory-category-dark.jpg) |
| Edit Customer | 1 | 3 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](customers-light.jpg) · [Dark](customers-dark.jpg) |
| Edit Customer → Category | 2 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](customers-category-light.jpg) · [Dark](customers-category-dark.jpg) |
| Edit Supplier | 1 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](suppliers-light.jpg) · [Dark](suppliers-dark.jpg) |
| Edit Ledger | 1 | 3 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](ledger-light.jpg) · [Dark](ledger-dark.jpg) |
| Process Customer | 1 | 4 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](sales-light.jpg) · [Dark](sales-dark.jpg) |
| Process Supplier | 1 | 4 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](purchases-light.jpg) · [Dark](purchases-dark.jpg) |
| Work Space | 1 | 8 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](workspace-light.jpg) · [Dark](workspace-dark.jpg) |
| Finance | 1 | 6 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](finance-light.jpg) · [Dark](finance-dark.jpg) |
| Reports | 1 | 3 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-light.jpg) · [Dark](reports-dark.jpg) |
| Reports → General Ledger | 2 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-general-ledger-light.jpg) · [Dark](reports-general-ledger-dark.jpg) |
| Reports → General Ledger → Financial Reports | 3 | 4 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-general-ledger-financial-reports-light.jpg) · [Dark](reports-general-ledger-financial-reports-dark.jpg) |
| Reports → General Ledger → Transactions | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-general-ledger-transactions-light.jpg) · [Dark](reports-general-ledger-transactions-dark.jpg) |
| Reports → General Ledger → Listing | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-general-ledger-listing-light.jpg) · [Dark](reports-general-ledger-listing-dark.jpg) |
| Reports → Customers | 2 | 3 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-light.jpg) · [Dark](reports-customers-dark.jpg) |
| Reports → Customers → Documents | 3 | 5 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-documents-light.jpg) · [Dark](reports-customers-documents-dark.jpg) |
| Reports → Customers → Analyse Sales | 3 | 6 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-analyse-sales-light.jpg) · [Dark](reports-customers-analyse-sales-dark.jpg) |
| Reports → Customers → Detailed Ledger | 3 | 1 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-detailed-ledger-light.jpg) · [Dark](reports-customers-detailed-ledger-dark.jpg) |
| Reports → Customers → Outstanding Quotes | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-outstanding-quotes-light.jpg) · [Dark](reports-customers-outstanding-quotes-dark.jpg) |
| Reports → Customers → Monthly/Periodic | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-monthly-periodic-light.jpg) · [Dark](reports-customers-monthly-periodic-dark.jpg) |
| Reports → Customers → Listing | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-customers-listing-light.jpg) · [Dark](reports-customers-listing-dark.jpg) |
| Reports → Suppliers | 2 | 1 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-light.jpg) · [Dark](reports-suppliers-dark.jpg) |
| Reports → Suppliers → Documents | 3 | 5 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-documents-light.jpg) · [Dark](reports-suppliers-documents-dark.jpg) |
| Reports → Suppliers → Analyse Purchase | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-analyse-purchase-light.jpg) · [Dark](reports-suppliers-analyse-purchase-dark.jpg) |
| Reports → Suppliers → Detailed Ledger | 3 | 1 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-detailed-ledger-light.jpg) · [Dark](reports-suppliers-detailed-ledger-dark.jpg) |
| Reports → Suppliers → Outstanding Orders/GRVs | 3 | 3 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-outstanding-orders-grvs-light.jpg) · [Dark](reports-suppliers-outstanding-orders-grvs-dark.jpg) |
| Reports → Suppliers → Monthly/Periodic | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-monthly-periodic-light.jpg) · [Dark](reports-suppliers-monthly-periodic-dark.jpg) |
| Reports → Suppliers → Listing | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-suppliers-listing-light.jpg) · [Dark](reports-suppliers-listing-dark.jpg) |
| Reports → Inventory | 2 | 6 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-inventory-light.jpg) · [Dark](reports-inventory-dark.jpg) |
| Reports → Inventory → History | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-inventory-history-light.jpg) · [Dark](reports-inventory-history-dark.jpg) |
| Reports → Inventory → Slow Moving | 3 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-inventory-slow-moving-light.jpg) · [Dark](reports-inventory-slow-moving-dark.jpg) |
| Reports → Inventory → Listing | 3 | 6 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-inventory-listing-light.jpg) · [Dark](reports-inventory-listing-dark.jpg) |
| Reports → Transactions | 2 | 10 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](reports-transactions-light.jpg) · [Dark](reports-transactions-dark.jpg) |
| Users | 1 | 2 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](users-light.jpg) · [Dark](users-dark.jpg) |
| Settings | 1 | 6 | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | ✓ / ✓ | [Light](settings-light.jpg) · [Dark](settings-dark.jpg) |

## Interaction register

| Test | Result |
|---|---|
| All 125 leaf routes dispatch through original app handler | PASS |
| Keyboard arrows, Home/End, deepest Escape and focus restoration | PASS |
| Click outside closes nested menus | PASS |
| Click in embedded ERP module closes flyouts | PASS |
| Sidebar collapse closes menus; reopen works | PASS |
| Direct dashboard routes, disabled parent and hidden permission leaf | PASS |
| Dynamic nested branch, screen edge flip, long menu scrolling and resize | PASS |

## Key opened-menu screenshots

### Edit Inventory → Category

![Inventory categories — light](inventory-category-light.jpg)

![Inventory categories — dark](inventory-category-dark.jpg)

### Reports → General Ledger → Financial Reports

![Financial reports — light](reports-general-ledger-financial-reports-light.jpg)

![Financial reports — dark](reports-general-ledger-financial-reports-dark.jpg)

### Reports → Customers → Documents

![Customer document reports — light](reports-customers-documents-light.jpg)

![Customer document reports — dark](reports-customers-documents-dark.jpg)

## Reproduce

```bash
python tools/ui-redesign/check_redesign.py
CHROMIUM_EXECUTABLE=/path/to/chromium python tools/ui-redesign/navigation_check.py
```

See [verification.json](verification.json) for the complete 432-row matrix, route/permission attributes, exact geometry and measured shell colours. Test harness loads static HTML/CSS/fonts, the real theme, workspace and flyout scripts, and the existing app.js root toggle/route dispatch code verbatim. No network traffic except local assets. The matrix was run in reduced-motion mode for deterministic final-state CSS measurement; non-reduced default transitions remain short colour transitions. Interaction tests were run separately after correcting the fixture's stale (commented-out) dashboard group selector. Browser: Chromium 158. The existing repo-wide contract check passes for 184 templates; its sole narrow inline script exception is the replaced legacy flyout presentation code.

## Remaining owner acceptance / limitations

- A fully authenticated ERP session with actual user/company/permission combinations, data-backed destination loads, saving, transaction processing, printing, licensing and accounting cannot be established safely in this offline environment. The original dispatch and bindings were preserved, but the downstream business workflows still require the owner's isolated-database acceptance.
- .NET SDK not available here; full .NET build unverified. No API processes started, live/shared IQora database accessed or migrations run.
- Older embedded browser fallback uses fixed positioning rather than the native top layer; not tested on older browsers. Current Electron target is modern. Native popovers are click-to-open; no hover-to-open redesign was introduced to preserve existing interaction.
- Visual evidence is the open-menu offline fixture, not an authenticated screenshot. No claim of live database or production verification.
- Draft PR must remain open, unmerged and undeployed until owner acceptance.
