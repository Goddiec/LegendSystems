# Legend Systems — final UI/UX standardisation

Continuation of draft PR #2 on `feature/legend-ui-redesign`, starting at owner-approved light-mode commit `9420a6a85a9ebee8cfa089e36e2d314f6775d02b`. No merge or deployment. No configuration, database, API, permission or business-logic changes.

## What changed

- Product's approved light theme remains unmodified; a same-browser 1366×768 RGB pixel comparison against the prior PR commit is identical. [Pixel evidence](approved-product-pixel-check.txt).
- Shared action-group styling now explicitly covers 163 existing action groups on 70 Web templates plus the unchanged Product master. Existing buttons, IDs, shortcuts, permission attributes and handlers remain; no synthetic controls. Core record maintenance (Supplier, Store, GL, Salesman, User Accounts and Groups) follows Product's white header, compact toolbar, nested card and tab system. Category, transaction, cashbook, journal, stock/IBT, warehouse, manufacturing, procurement-related, CRM and other pages use their actual relevant actions. Context-specific filters, confirmations, lookup/report selector and native POS controls use compatible shared styles without inventing Add/Save buttons.
- The single screen-only `brand/legend-standard.css` is imported by the existing shared foundation. Independently hosted Web and POS copies are identical and guarded by the existing regression test. Explicit `data-legend-*` presentation attributes and inline outline icons reuse the existing controls; no new application JavaScript. Existing theme persistence, session and event wiring are unchanged.
- True-black mode: background and chrome #000000; surface #080808; input #0D0D0D; secondary #101010; border #262626; text #F5F5F5 and secondary #A1A1AA; purple #9333EA/#7E22CE; selected #241033; red and green semantic states. Preserve categorical chart colours and financial indicators. Shared styling also covers generated controls using conventional component classes.
- Per-template audit corrected legacy blues in maintenance, document processing, finance, HR, report selectors, POS and standalone screens. A dark-only report selector geometry override was removed (the original style ID retained) to restore theme layout parity.

## Updated screenshots

These are real offline renders of existing templates (no added mock data). Application scripts are stripped to prevent calls to any live API or database. Some existing template default values, loading indicators and external images cannot populate offline.

| Workspace | Light | True black |
|---|---|---|
| Main application workspace | [Light](index-light.png) | [Dark](index-dark.png) |
| Inventory | [Light](product-light.png) | [Dark](product-dark.png) |
| Customer | [Light](customer-light.png) | [Dark](customer-dark.png) |
| Supplier | [Light](supplier-light.png) | [Dark](supplier-dark.png) |
| Store | [Light](store-light.png) | [Dark](store-dark.png) |
| Process Customer | [Light](processcustomer-light.png) | [Dark](processcustomer-dark.png) |
| Process Supplier | [Light](processsupplier-light.png) | [Dark](processsupplier-dark.png) |
| Finance / General Ledger | [Light](generalledger-light.png) | [Dark](generalledger-dark.png) |
| Edit General Ledger | [Light](ledger-light.png) | [Dark](ledger-dark.png) |
| Cashbook | [Light](cashbook-light.png) | [Dark](cashbook-dark.png) |
| Inventory category | [Light](inventorycategory-light.png) | [Dark](inventorycategory-dark.png) |
| User groups | [Light](usergroups-light.png) | [Dark](usergroups-dark.png) |
| POS | [Light](POS-index-light.png) | [Dark](POS-index-dark.png) |

## Verification results

| Verification | Result |
|---|---|
| Product light reference | PASS: identical RGB pixels at 1366×768, same Chromium/fixture. |
| Scope and static regression | PASS: 184 original HTML templates checked. 71 modified since previous PR commit, all original script content, control attributes, IDs, event and data-binding attributes retained; 73 changed against migration baseline. No existing JS, API, C#, SQL, auth settings or migration changes. A4 print template remains unchanged. |
| Shared CSS assets | PASS: foundation, standardisation and OFL font assets identical in Web/POS. |
| Browser presentation test | PASS: existing theme persistence/API, Tab focus, breadcrumb, navigation state, POS theme preference; no fixture page errors. |
| Six resolution audit | PASS: 183 interactive templates × 6 screen sizes × 2 modes = 2,196 final offline renders. 1,098 theme pairs, zero root horizontal-overflow observations, zero measured visible-control position/size/font or visibility differences (>1px), zero render errors. All 1,098 dark body backgrounds exactly #000000. A second full sweep and repeat on six affected pages verified final scoped refinements. |
| Legacy large surface audit | PASS for detected non-semantic candidates. Seven remaining observations in CRM Contacts and CRM Leads are existing categorical chart bars, deliberately preserved. Detection threshold 4,000px²; very small controls, gradients, hidden states and contrast are not exhaustively measured. |
| Build and data-backed tests | PENDING: .NET SDK and isolated test DB not provided here. No live API or database contact. |
| Full manual/dynamic acceptance | PENDING: inspect populated grids, hidden tabs, dynamic popups, responsive nested clipping, actual authentication and permissions, validation, keyboard sequences, posting, reports and POS hardware locally. The automated template sweep is not a functional or comprehensive contrast/accessibility certification. |

[Complete page-by-page report](module-verification.md) · [Raw final measurements](verification.json) · [Changed files in this update](changed-files.txt).

## Reproduce

Run from repository root with Python 3, Playwright and Chromium (use `CHROMIUM_EXECUTABLE` to specify executable). No running ERP/API or database is required.

```sh
python tools/ui-redesign/check_redesign.py
python tools/ui-redesign/check_redesign.py 9420a6a85a9ebee8cfa089e36e2d314f6775d02b
python tools/ui-redesign/check_presentation.py
python tools/ui-redesign/standardisation_check.py --all-sizes
```

The final measurement JSON combines the full sweep with the six-page scoped retest of last colour refinements; `--page` may be repeated for targeted reruns. No changed page is omitted from the final measurements.

## Owner acceptance

Build solution in Visual Studio against the existing DevExpress dependencies; test authenticated company selection/permissions, all maintenance tabs and lookups, transaction validation and posting in an isolated data environment, and print/POS functions. Keep PR #2 draft until the exact updated commit is approved. No database migration required. Do not merge or deploy automatically.
