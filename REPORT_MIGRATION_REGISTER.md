# Legacy report migration register

## Child dataset adapters and two original data APIs

The 187-row CSV now records 131 bulk-imported designs, four previously adapted layouts and 52 declarations whose disposition remains open. This checkpoint adds 12 original designs. It clears all five entries in the previous import blocker list and imports seven layouts that originally had no designer SQL adapter. Barcode, subreport fragment, and test-layout declarations are still tracked even when their viewer role is pending.

The two crosstabs retain their original members `view_sales_purchases_per_month_per_store_1` and `view_income_statement_reporting`. The chart retains its qualified `Query.*` series fields. Both nested detail bands retain `Query`. When DevExpress demands data, these controls receive the report's actual provider-supplied source. The five designers compile and instantiate. Their original named datasets, runtime rendering and legacy reconciliation remain outstanding.

Two confirmed runtime query variants now have data APIs. `GET /api/reports/sales-journal-all` ports the original LEGENDAPI all-journal date, store and document-type filters over `view_sales_journals`. `GET /api/reports/stock-on-hand-by-item` ports the WinForms By Item ranges and optional zero-stock exclusion over `view_stock_on_hand_detailed`. Both restrict results to assigned stores. The journal masks cost when the user's permissions require it. The original views must already exist in the registered company schema.

The CSV contains seven confirmed query-source records and separately marks designer metadata and launcher candidates. Sales Analysis Codes still requires its own selector with code lookups and the original defaults before viewer activation. The current compact viewer and Customer Invoice were preserved. This checkpoint introduces no new connected workflow, user acceptance or schema migration.

## Resource adaptations, original price API and compact viewer

Eight of the 13 previously blocked classes now import. Six retain the original embedded tax-invoice heading. The importer preserves the translated delivery and purchase note captions and the two original checkbox glyph pairs from the designer resources. The bulk total is 119.

Five attempted layouts still need runtime child-source wiring. `rptsalespurchasespermonthperstore` and `ConsolidatedIncomeStatementReport` assign SQL sources directly to crosstabs. `rptSalestoCost` does so for its chart. `rptConsIncomeStatement` and `rptaccounlistedgrouped` bind nested detail bands to designer queries. Importing them without mapping those bindings would change the rendered reports.

`GET /api/reports/inventory-price-listing` ports the original `MaininterfaceERP.cs::load_report_item_price_list` store and main-category ranges against `view_stock_price`. The API preserves stored prices, intersects the selected range with assigned stores and retains existing company, report and licence checks. The registered company's existing view is required. No schema changes are applied.

The mapping CSV now records the original Sales Analysis Codes selector and its current menu mismatch. `SalesAnalysisCodesReport` is a proposed viewer identifier. The existing menu currently opens the Sales by Item and Sales Rep selector. No new viewer route is exposed for this report or Inventory Price Listing.

The shared viewer has a 28px tab strip, a 20px close target per tab and no secondary header. The script test verified closing an inactive tab, closing the active tab and restoring the prior workspace after the last close. Release builds and DevExpress constructor and viewer tests passed. Browser visual and responsive acceptance remain pending.

## Physical import expansion and API foundation

This checkpoint adds 68 original class and designer pairs, bringing the repeatable bulk manifest to 111. The [mapping CSV](tools/legacy-reports/report-mapping.csv) covers all 187 inventory rows and distinguishes original designer table and field hints from confirmed runtime queries. Launcher matches are candidates. Blank mapping cells indicate work still pending.

The `blocked` section of the [import manifest](tools/legacy-reports/legacy-report-import.json) lists 13 attempted imports that could not be adapted automatically, with the remaining dependency for each. Layouts with event handlers, subreports and other custom dependencies still require manual review. No imported layout is automatically exposed in the viewer.

The Sales Analysis Codes API at `GET /api/reports/sales-analysis-codes?from=001&to=002` ports the inclusive `tblsalesman.Code` range from the original `MaininterfaceERP.cs` launcher for `rpt_sales_code_report`. It uses the registered company connection, existing reporting permissions and licensing checks. Selector and viewer integration remain open. No schema migration is required.

Release builds passed for API, Web and the regression project. All 111 bulk-imported classes instantiated with report bands and no legacy connection. The existing DevExpress viewer regression suite passed. These checks establish designer compatibility. They do not establish data or layout equivalence with the original application.


## Bulk designer import and first Inventory workflow

The manifest at `tools/legacy-reports/legacy-report-import.json` lists each original class and designer under `ERP_Lite/Reports/` and maps each group to `LegendSystems.API/ReportsFiles/Layouts/Legacy/<group>/`. The import script normalizes designer filenames, removes the old designer SQL connection and schema, and binds the original fallback logo from the embedded BackOffice resource. It preserves original bands, controls, expressions and grouping. The one resource-backed customer-account expression is copied as its original string value. The original designer SQL schemas are unused because live data will be assigned at report resolution.

| Stage | This batch |
| --- | --- |
| Legacy declarations or layouts previously inventoried | 187, with 62 launch or API source candidates |
| Distinct user-accessible workflows | Still being mapped from the inventory |
| Original source pairs imported | 43, comprising 15 Inventory, 10 Sales, 13 Customers and 5 Suppliers |
| Designers compiled and instantiated | 43 |
| Original data provider, selector, viewer identifier and menu connected | 1, Inventory Category Listing |
| Generated from disposable MySQL | 1 new workflow |
| PDF, Excel and CSV generated in fixtures | 1 new workflow |
| Browser preview and physical print accepted | 0 new workflows |
| Reconciled against matched legacy output | 0 new workflows |
| User accepted | 0 new workflows. Previously accepted Customer Invoice remains unchanged |
| Remaining in the bulk cohort | 42 imported layouts still need individual data, selector, permissions and menu mapping. They remain unregistered |

The new workflow is **Reports → Inventory → Listing → Category**. Its source files are `ERP_Lite/Reports/rpt_item_cate_reporting.cs`, `rpt_item_cate_reporting.designer.cs`, and `rpt_item_cate_reporting.resx`. The original selector `Reports/Select/item_category_select.cs` selects output for the company-wide category list. Its web counterpart is `reportSelect/inventory_category_listing.html`. The original `GUI/MaininterfaceERP.cs::load_report_item_cat` reads `tblinventorycategory`. BackOffice retains the original category code and description bindings and uses the registered company connection. `InventoryCategoryListingReport` requires `ERPReports` and `ERPReportsInventory`. No schema migration is required.

Run `Import-LegacyReportLayouts.ps1 -ArchivePath <ERP_Lite.zip>` to reproduce the 43 file pairs. Add `-Audit` for dependency markers and candidate designer tables and columns across the archive. These candidates are starting points for tracing the runtime query. Event handlers, scripts, subreports and layouts with additional resource dependencies still require explicit mapping and validation before import or activation.

## Original General Ledger listing layouts

Both classes and their designer files were copied from `ERP_Lite.zip` into `LegendSystems.API/ReportsFiles/Layouts/GeneralLedger/`. The original shared image `ERP_Lite/Resources/LegendSystems.png` is embedded from that folder. The selected company's logo takes precedence, as in the old ERP. The two report `.resx` files contain only the designer SQL data source schema. That source was replaced with a DataTable loaded over the registered company connection, so its resource is unused. Bands, controls, styles, dimensions and original detail bindings are retained.

| Legacy declaration | Original layout and resource paths within ERP_Lite | Destination files within Layouts/GeneralLedger | Selector paths | Query, report ID and ERP menu |
| --- | --- | --- | --- | --- |
| LR-079 | `Reports/rpt_gl_list_report.cs`, `Reports/rpt_gl_list_report.designer.cs`, `Reports/rpt_gl_list_report.resx` | `rpt_gl_list_report.cs`, `rpt_gl_list_report.Designer.cs`, `LegendSystems.png` | `Reports/Select/general_ledger_listing_select.cs` → `reportSelect/account_listing.html` | `GUI/MaininterfaceERP.cs` → `load_report_gl_list_ledger` → `view_general_ledger_listing`; adapted in `Reports/LegacyLedgerListing.cs` with parameterized account/store ranges and assigned-store filtering. `LedgerAccountListingReport`. Reports → General Ledger → Listing → Accounts |
| LR-078 | `Reports/rpt_gl_cate_reporting.cs`, `Reports/rpt_gl_cate_reporting.designer.cs`, `Reports/rpt_gl_cate_reporting.resx` | `rpt_gl_cate_reporting.cs`, `rpt_gl_cate_reporting.Designer.cs`, `LegendSystems.png` | `Reports/Select/gl_category_select.cs` → `reportSelect/ledger_category_list.html` | `GUI/MaininterfaceERP.cs` → `tblentrytype`; adapted in `Reports/LegacyLedgerListing.cs`. `LedgerCategoryListingReport`. Reports → General Ledger → Listing → Category |

The Accounts selector uses the respective From/To store for each GL lookup and preserves the original account range defaults. The company query enforces the selected and authorized stores; the legacy launcher's view query applied only an account range. The Category report uses company-level category definitions. Both use the existing authenticated `/DXXRDV` viewer. Legacy selector preset persistence and Category email output are outstanding. Application preview, physical print and matched legacy output comparison remain pending. No schema migration is needed.

Release API and Web builds and JavaScript syntax checks passed. The disposable MySQL harness (`-SupplierReportCheck`) instantiated each imported class, verified the legacy detail fields and Accounts store isolation, and generated PDFs, CSV containing the bound text and Excel worksheets. The viewer regression suite independently passed page retrieval and authenticated PDF callbacks. These checks do not establish Visual Studio acceptance or legacy output equivalence.

## Visual Studio feedback and General Ledger batch

The owner verified Customer Invoice preview, document pages and PDF output at commit `74b97d5`. Supplier Invoice failed in that environment. The exact request and API diagnostic for the owner's attempt were unavailable. Source inspection reproduced two independent failure paths. A cleared date field sent an empty string to a nullable-date JSON parser, and an inner currency join excluded invoices with no matching currency row. The selector now submits optional dates without a preset day. The report accepts older blank-date payloads, retains historical invoices without currency metadata, and records supplier-report failures or zero rows with the company ID and request trace.

| Report | Exact ERP menu | Layout and data | Selector and lookups | Registration and generation | Preview, print and export | Legacy reconciliation |
| --- | --- | --- | --- | --- | --- | --- |
| Customer Invoice | Reports → Customers → Documents → Tax Invoice | Existing working layout and query preserved | Existing selector | Existing viewer registration preserved | Owner confirmed preview and PDF on `74b97d5` | Pending |
| Supplier Invoice | Reports → Suppliers → Documents → Supplier Invoice | Adapted legacy supplier designer and scoped invoice query | `supplier_doc.html`, supplier and invoice lookup API | Scoped registration; MySQL regression covers historical invoice without a currency record and empty browser dates | Fixture PDF; Visual Studio retest, physical print and non-PDF exports pending | Pending |
| Trial Balance | Reports → General Ledger → Financial Reports → Trial Balance | Existing BackOffice layout and transaction query; selected boundaries come from configured period dates | `trial_balance.html`, assigned stores and current/prior period APIs | Scoped registration; registered company connection; configured period 13 works with NULL StartYear | Fixture PDF; application preview, print and non-PDF exports pending | Pending, including comparison with legacy period-balance variants |
| Income Statement | Reports → General Ledger → Financial Reports → Income Statement | Existing BackOffice layout and category/period calculation; shows configured reporting dates | `income_statement.html`, assigned stores and current-year periods | Scoped registration and registered company connection | Fixture PDF; application preview, print and non-PDF exports pending | Pending, including prior-year and consolidated variants |
| Balance Sheet | Reports → General Ledger → Financial Reports → Balance Sheet | Existing BackOffice layout and opening-plus-movements calculation; shows configured reporting date | `balance_sheet.html`, assigned stores and current-year periods | Scoped registration and registered company connection | Fixture PDF; application preview, print and non-PDF exports pending | Pending, including prior-year and consolidated variants |

This batch activates existing BackOffice accounting layouts. It introduces no schema migration or new claim of legacy layout parity. Detailed Ledger, Cash Movement and the other outstanding report workflows remain open in this register.

## DevExpress viewer and supplier invoice milestone

`POST /DXXRDV` (DevExpress `openReport`) was rejected by company-scope middleware as a route outside operational scope. The authenticated JWT reached the API, but the callback endpoint had no company route rule and never reached the invoice report provider. Page requests and export downloads use the same endpoint. Download requests previously used browser navigation or form submission, outside the AJAX header setup.

The viewer now uses the workspace JWT and X-Company header on AJAX, page and export requests. The API validates the company assignment, reporting licence and ERP permissions on callbacks, and binds cached report, document and export IDs to company, user, parent login session, store access and report permissions. The operational viewer currently resolves customer documents and supplier invoices. Other report providers still need registered-company and report-specific authorization before they can be enabled in this viewer. DevExpress remains at 22.1.15. No schema migration is required for this milestone.

| Legacy menu or entry | Selector | Layout | Legacy SQL/API | BackOffice endpoint and page | Lookup | Generation | Print | Export | Numerical comparison and blockers |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Customer documents and invoice reprint | `customer_doc.html` | Viewer uses `Reports/InvoiceReportLayout.cs`; existing single-document PDF uses `Layouts/Customers/customer_invoice_report.cs` and its designer | `SelectionReportController` and `PrintingController` customer invoice paths | `POST /DXXRDV`, `reports.html?report=InvoiceDocumentsReport`; existing `GET /api/reports/customer-document-pdf` | Existing selector lookups still require browser verification | Real DevExpress callback fixture opens, builds and retrieves an invoice page; copied customer layout also generates a fixture PDF | Inline PDF callback passes; physical printing awaits browser verification | Sync and async PDF pass; Excel and CSV await verification | Live company rows, original layout comparison and numerical reconciliation pending |
| Supplier Documents → Supplier Invoices | `supplier_doc.html` | `Layouts/Suppliers/supplier_invoice_report.cs` and original adapted designer | `SelectionReportController.GenerateReportSupplier`, legacy invoice range and supplier print view | `POST /DXXRDV`, `reports.html?report=SupplierInvoiceDocumentsReport`; `GET /api/reports/supplier-invoice-lookup` | Company-scoped supplier and invoice lookup | Original adapted layout generates a fixture PDF | Uses authenticated viewer print transport; visual and physical checks pending | Shared PDF callbacks verified; supplier Excel and CSV pending | The batch selector is wired for supplier invoices. Other supplier document variants remain on their existing single-document paths or await a range workflow. Legacy output reconciliation pending |

Run the viewer callback and layout tests with `dotnet run --project LegendSystems.API.CentralAuth.Tests -c Release -- --report-checks-only`. Run the supplier invoice data and lookup check with `./LegendSystems.API.CentralAuth.Tests/Invoke-DisposableMySqlTests.ps1 -Configuration Release -SupplierReportCheck` after building the Release test project.

The disposable MySQL test returned one allowed line, excluding a same-number invoice in another store and an invoice outside the period. It verified gross 115.00, VAT 15.00, line net 100.00 and weight 3 against the seeded records, then produced a supplier PDF. Both lookup kinds returned the expected codes and descriptions and rejected an unassigned store. These are fixture results, with legacy output comparison still pending.

## Source inventory

The source scan found 187 report declarations or REPX layouts and 62 launch or API-source candidates. These are evidence counts, not a count of distinct user-accessible reports. Shared layouts can serve multiple variants. Constructor references identify candidate launchers; menu labels, selectors, query bindings and settings must still be reviewed.

All outstanding migration fields are unverified unless noted. No individual report is marked fully migrated or reconciled. Legacy configuration and binaries were excluded from Git.

## Trial Balance selector correction

ERP_Lite/Reports/Select/trialbalance_select.cs loads current periods through /api/selector/ledger/period and previous periods through /api/ledger/period-last. It restores report settings for trial_balance3566; the legacy type combo and opening balance and exclusion options still need full parity review. The legacy calculation uses tblledger period balances.

BackOffice paths are reportSelect/trial_balance.html, /api/periods/current-year, /api/periods/last-year and BackOfficeReportProvider. This increment uses the configured dates when StartYear is NULL and avoids stale ranges during selector reload. It preserves the selected store code and uses the first nonblank alias or description. Calculations and layout remain unreconciled.

## Validation and remaining work

- LegendSystems.API, LegendSystems.Web and LegendSystems.API.CentralAuth.Tests built in Release. The inline Trial Balance script passed Node syntax validation.
- The disposable MySQL suite run with `-Configuration Release -IntelligenceChecksOnly` passed, including the financial-period regression. The regression covers NULL year and period counts, period 13, and independent prior-year dates.
- No database migration is required for this increment. No new reports or lookup selectors were delivered. One existing selector was corrected. Zero report documents were generated or reconciled.
- The BackOffice and legacy report providers, selector variants, report permissions, exports and menus still require per-report mapping and testing. In particular, the existing BackOffice report providers derive some report connections from DefaultConnection and the company header. Report generation against the selected registered company must be verified across distinct database hosts before those entries can be accepted.
- Numerical reconciliation requires a matching sanitized company data set and legacy outputs generated from it with recorded parameters. The archive source inventory alone provides no observed legacy totals or print/export results.

## Layout declarations

| ID | Legacy class or layout | Source | Candidate constructor references | Migration | Test |
| --- | --- | --- | --- | --- | --- |
| LR-001 | `customer_activity_report` | `ERP_Lite/PROCUREMENT/PROCUREMENTREPORTS/customer_activity_report.cs` | ERP_Lite/PROCUREMENT/ProcurementCustomers.cs<br>ERP_Lite/PROCUREMENT/ProcurementReportView.cs | Trace pending | Unreconciled |
| LR-002 | `global_customer_performance_report` | `ERP_Lite/PROCUREMENT/PROCUREMENTREPORTS/global_customer_performance_report.cs` | ERP_Lite/PROCUREMENT/ProcurementReportView.cs | Trace pending | Unreconciled |
| LR-003 | `actual_vs_budget_report` | `ERP_Lite/Reports/actual_vs_budget_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original FinancialStatements designer imported | Runtime provider and reconciliation pending |
| LR-004 | `BalanceSheetReport` | `ERP_Lite/Reports/BalanceSheetReport.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-005 | `BC100x100` | `ERP_Lite/Reports/BC100x100.cs` | ERP_Lite/GUI/BarcodePrint.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-006 | `BC40x30` | `ERP_Lite/Reports/BC40x30.cs` | ERP_Lite/GUI/BarcodePrint.cs | Trace pending | Unreconciled |
| LR-007 | `bom_listing` | `ERP_Lite/Reports/bom_listing.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Manufacturing designer imported | Runtime provider and reconciliation pending |
| LR-008 | `bom_report_print_view` | `ERP_Lite/Reports/bom_report_print_view.cs` | ERP_Lite/GUI/EditBOM.cs<br>ERP_Lite/GUI/MaininterfaceERP.cs<br>ERP_Lite/GUI/MakeBOM.cs<br>ERP_Lite/GUI/UnmakeBOM.cs | Original Manufacturing designer imported | Runtime provider and reconciliation pending |
| LR-009 | `bom_report_print` | `ERP_Lite/Reports/bom_report_print.cs` | Unresolved | Original Manufacturing designer imported | Runtime provider and reconciliation pending |
| LR-010 | `cashup_document` | `ERP_Lite/Reports/cashup_document.cs` | Unresolved | Trace pending | Unreconciled |
| LR-011 | `cashup_report` | `ERP_Lite/Reports/cashup_report.cs` | Unresolved | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-012 | `cashup_reporting` | `ERP_Lite/Reports/cashup_reporting.cs` | ERP_Lite/GUI/CashingUp.cs<br>ERP_Lite/GUI/MaininterfaceERP.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-013 | `CashupResultsReport` | `ERP_Lite/Reports/CashupResultsReport.cs` | Unresolved | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-014 | `cgic_costing_report` | `ERP_Lite/Reports/cgic_costing_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-015 | `commission_report` | `ERP_Lite/Reports/commission_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-016 | `ConsolidatedIncomeStatementReport` | `ERP_Lite/Reports/ConsolidatedIncomeStatementReport.cs` | Unresolved | Trace pending | Unreconciled |
| LR-017 | `container_received_report` | `ERP_Lite/Reports/container_received_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Procurement designer imported | Runtime provider and reconciliation pending |
| LR-018 | `credit_limit_balance_report` | `ERP_Lite/Reports/credit_limit_balance_report.cs` | Unresolved | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-019 | `credit_limit_report` | `ERP_Lite/Reports/credit_limit_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-020 | `customer_age` | `ERP_Lite/Reports/customer_age.cs` | Unresolved | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-021 | `customer_by_category_reporting` | `ERP_Lite/Reports/customer_by_category_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-022 | `customer_invoice_report_port` | `ERP_Lite/Reports/customer_invoice_report_port.cs` | Unresolved | Original Customers designer imported | Runtime provider and reconciliation pending |
| LR-023 | `customer_invoice_report` | `ERP_Lite/Reports/customer_invoice_report.cs` | ERP_Lite/GUI/InvoicePrint.cs<br>ERP_Lite/GUI/MaininterfaceERP.cs<br>ERP_Lite/GUI/Memorized.cs<br>ERP_Lite/GUI/SendEmailTransaction.cs<br>ERP_Lite/GUI/TransactionListing.cs<br>ERP_Lite/Reports/rpt_customer_detailed_ledger.cs<br>ERP_Lite/Reports/rpt_supplier_detailed_ledger.cs | Trace pending | Unreconciled |
| LR-024 | `customer_last_buy_report` | `ERP_Lite/Reports/customer_last_buy_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-025 | `customers_history_report` | `ERP_Lite/Reports/customers_history_report.cs` | ERP_Lite/GUI/EditCustomer.cs | Trace pending | Unreconciled |
| LR-026 | `dashboardtesting` | `ERP_Lite/Reports/dashboardtesting.cs` | Unresolved | Trace pending | Unreconciled |
| LR-027 | `DayEndReport` | `ERP_Lite/Reports/DayEndReport.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-028 | `DayEndReportTill` | `ERP_Lite/Reports/DayEndReportTill.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-029 | `delivery_note_report` | `ERP_Lite/Reports/delivery_note_report.cs` | ERP_Lite/GUI/DeliveryModule.cs<br>ERP_Lite/GUI/InvoicePrint.cs<br>ERP_Lite/GUI/MaininterfaceERP.cs<br>ERP_Lite/GUI/SendEmailTransaction.cs<br>ERP_Lite/GUI/TransactionListing.cs<br>ERP_Lite/GUI/WebOrdering.cs | Trace pending | Unreconciled |
| LR-030 | `DeliveryNoteReport` | `ERP_Lite/Reports/DeliveryNoteReport.cs` | ERP_Lite/GUI/DeliveryModule.cs<br>ERP_Lite/GUI/WebOrdering.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-031 | `detailed_ledger_by_customer_report` | `ERP_Lite/Reports/detailed_ledger_by_customer_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-032 | `detailed_ledger_reporting` | `ERP_Lite/Reports/detailed_ledger_reporting.cs` | Unresolved | Trace pending | Unreconciled |
| LR-033 | `details_quote_customer_report` | `ERP_Lite/Reports/details_quote_customer_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-034 | `ibt_reporting` | `ERP_Lite/Reports/ibt_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported | Runtime provider and reconciliation pending |
| LR-035 | `ibt_viewing_report_cost` | `ERP_Lite/Reports/ibt_viewing_report_cost.cs` | Unresolved | Trace pending | Unreconciled |
| LR-036 | `ibt_viewing_report` | `ERP_Lite/Reports/ibt_viewing_report.cs` | ERP_Lite/GUI/ibt_print.cs | Trace pending | Unreconciled |
| LR-037 | `inactive_customers_report` | `ERP_Lite/Reports/inactive_customers_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-038 | `IncomeStatementReport` | `ERP_Lite/Reports/IncomeStatementReport.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-039 | `IncomeStatementReportNew` | `ERP_Lite/Reports/IncomeStatementReportNew.cs` | Unresolved | Trace pending | Unreconciled |
| LR-040 | `IncomeStatementReport` | `ERP_Lite/Reports/IncomeStatementReportold.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-041 | `integrity_check_report_purch` | `ERP_Lite/Reports/integrity_check_report_purch.cs` | ERP_Lite/GUI/inventory_integrity_check.cs | Original Purchasing designer imported | Runtime provider and reconciliation pending |
| LR-042 | `integrity_check_report` | `ERP_Lite/Reports/integrity_check_report.cs` | ERP_Lite/GUI/inventory_integrity_check.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-043 | `inventory_journal_report` | `ERP_Lite/Reports/inventory_journal_report.cs` | ERP_Lite/GUI/InventoryJournalNew.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-044 | `issue_float_document` | `ERP_Lite/Reports/issue_float_document.cs` | Unresolved | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-045 | `IssueFloatDocument` | `ERP_Lite/Reports/IssueFloatDocument.cs` | ERP_Lite/GUI/FloatAmount.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-046 | `item_history_report` | `ERP_Lite/Reports/item_history_report.cs` | ERP_Lite/GUI/EditItemFile.cs | Trace pending | Unreconciled |
| LR-047 | `item_history_reporting` | `ERP_Lite/Reports/item_history_reporting.cs` | Unresolved | Trace pending | Unreconciled |
| LR-048 | `items_ibt_report` | `ERP_Lite/Reports/items_ibt_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported | Runtime provider and reconciliation pending |
| LR-049 | `journal_entry_report` | `ERP_Lite/Reports/journal_entry_report.cs` | ERP_Lite/GUI/JournalEntry.cs | Original GeneralLedger designer imported | Runtime provider and reconciliation pending |
| LR-050 | `lb40x30` | `ERP_Lite/Reports/lb40x30.cs` | ERP_Lite/GUI/alternative_barcodes.cs<br>ERP_Lite/GUI/BarcodePrint.cs | Trace pending | Unreconciled |
| LR-051 | `man_item_reporting` | `ERP_Lite/Reports/man_item_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Manufacturing designer imported | Runtime provider and reconciliation pending |
| LR-052 | `marketingLeadsReport` | `ERP_Lite/Reports/marketingLeadsReport2.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-053 | `monthly_turnover_reporting_new` | `ERP_Lite/Reports/monthly_turnover_reporting_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-054 | `monthly_turnover_reporting` | `ERP_Lite/Reports/monthly_turnover_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-055 | `payout_summary_reporting` | `ERP_Lite/Reports/payout_summary_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-056 | `purchase_note_report` | `ERP_Lite/Reports/purchase_note_report.cs` | ERP_Lite/GUI/InvoicePrint.cs | Trace pending | Unreconciled |
| LR-057 | `rental_value` | `ERP_Lite/Reports/rental_value.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-058 | `reorder_report` | `ERP_Lite/Reports/reorder_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-059 | `rpt_cash_movement_reporting` | `ERP_Lite/Reports/rpt_cash_movement_reporting.cs` | Unresolved | Original Cashbook designer imported | Runtime provider and reconciliation pending |
| LR-060 | `rpt_cash_movement` | `ERP_Lite/Reports/rpt_cash_movement.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Cashbook designer imported | Runtime provider and reconciliation pending |
| LR-061 | `rpt_cashbook_report` | `ERP_Lite/Reports/rpt_cashbook_report.cs` | Unresolved | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-062 | `rpt_cost_higher_than_selling` | `ERP_Lite/Reports/rpt_cost_higher_than_selling.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported | Runtime provider and reconciliation pending |
| LR-063 | `rpt_customer_account_report_new` | `ERP_Lite/Reports/rpt_customer_account_report_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-064 | `rpt_customer_account_report` | `ERP_Lite/Reports/rpt_customer_account_report.cs` | Unresolved | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-065 | `rpt_customer_account_report1` | `ERP_Lite/Reports/rpt_customer_account_report1.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-066 | `rpt_customer_age_reporting` | `ERP_Lite/Reports/rpt_customer_age_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-067 | `rpt_customer_balance` | `ERP_Lite/Reports/rpt_customer_balance.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-068 | `rpt_customer_detailed_ledger` | `ERP_Lite/Reports/rpt_customer_detailed_ledger.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-069 | `rpt_customer_statement` | `ERP_Lite/Reports/rpt_customer_statement.cs` | ERP_Lite/GUI/MaininterfaceERP.cs<br>ERP_Lite/Reports/Select/customer_statement_select.cs | Trace pending | Unreconciled |
| LR-070 | `rpt_daily_turn_over_listing_new` | `ERP_Lite/Reports/rpt_daily_turn_over_listing_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-071 | `rpt_daily_turn_over_listing` | `ERP_Lite/Reports/rpt_daily_turn_over_listing.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-072 | `rpt_dep_totals_per_day` | `ERP_Lite/Reports/rpt_dep_totals_per_day.cs` | Unresolved | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-073 | `rpt_detailed_ledger_by_gl_report` | `ERP_Lite/Reports/rpt_detailed_ledger_by_gl_report.cs` | ERP_Lite/GUI/EditLedgerAccount.cs<br>ERP_Lite/GUI/frmIncomeStatement.cs<br>ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-074 | `rpt_detailed_ledger_test` | `ERP_Lite/Reports/rpt_detailed_ledger_test.cs` | Unresolved | Trace pending | Unreconciled |
| LR-075 | `rpt_discount_report` | `ERP_Lite/Reports/rpt_discount_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-076 | `rpt_exclusive_after_dis` | `ERP_Lite/Reports/rpt_exclusive_after_dis.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-077 | `rpt_gl_balances_reporting` | `ERP_Lite/Reports/rpt_gl_balances_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original GeneralLedger designer imported | Runtime provider and reconciliation pending |
| LR-078 | `rpt_gl_cate_reporting` | `ERP_Lite/Reports/rpt_gl_cate_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original layout imported and wired | Application and legacy comparison pending |
| LR-079 | `rpt_gl_list_report` | `ERP_Lite/Reports/rpt_gl_list_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original layout imported and wired | Application and legacy comparison pending |
| LR-080 | `rpt_inventory_valuation_reporting` | `ERP_Lite/Reports/rpt_inventory_valuation_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-081 | `rpt_item_cate_reporting` | `ERP_Lite/Reports/rpt_item_cate_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original layout imported and workflow wired | Fixture exports verified, application and reconciliation pending |
| LR-082 | `rpt_item_list_reporting` | `ERP_Lite/Reports/rpt_item_list_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-083 | `rpt_item_price_reporting` | `ERP_Lite/Reports/rpt_item_price_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-084 | `rpt_item_sequence_reporting_new1` | `ERP_Lite/Reports/rpt_item_sequence_reporting_new1.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-085 | `rpt_item_sequence_reporting` | `ERP_Lite/Reports/rpt_item_sequence_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-086 | `rpt_item_summary_reporting` | `ERP_Lite/Reports/rpt_item_summary_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-087 | `rpt_line_discounts` | `ERP_Lite/Reports/rpt_line_discounts.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-088 | `rpt_no_seller_purchaser` | `ERP_Lite/Reports/rpt_no_seller_purchaser.cs` | Unresolved | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-089 | `rpt_open_item_customer_statement` | `ERP_Lite/Reports/rpt_open_item_customer_statement.cs` | ERP_Lite/GUI/MaininterfaceERP.cs<br>ERP_Lite/Reports/Select/customer_statement_select.cs | Trace pending | Unreconciled |
| LR-090 | `rpt_recipe_list` | `ERP_Lite/Reports/rpt_recipe_list.cs` | Unresolved | Original Manufacturing designer imported | Runtime provider and reconciliation pending |
| LR-091 | `rpt_returned_items_report` | `ERP_Lite/Reports/rpt_returned_items_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-092 | `rpt_sales_by_cashier_report` | `ERP_Lite/Reports/rpt_sales_by_cashier_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-093 | `rpt_sales_by_customer_report_invoice` | `ERP_Lite/Reports/rpt_sales_by_customer_report_invoice.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-094 | `rpt_sales_by_customer_report_new` | `ERP_Lite/Reports/rpt_sales_by_customer_report_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-095 | `rpt_sales_by_customer_report` | `ERP_Lite/Reports/rpt_sales_by_customer_report.cs` | Unresolved | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-096 | `rpt_sales_by_item_by_customer_cat` | `ERP_Lite/Reports/rpt_sales_by_item_by_customer_cat.cs` | Unresolved | Trace pending | Unreconciled |
| LR-097 | `rpt_sales_by_item_customer_cat` | `ERP_Lite/Reports/rpt_sales_by_item_customer_cat.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported | Runtime provider and reconciliation pending |
| LR-098 | `rpt_sales_by_items_cat_gp_report` | `ERP_Lite/Reports/rpt_sales_by_items_cat_gp_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-099 | `rpt_sales_by_items_report` | `ERP_Lite/Reports/rpt_sales_by_items_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original layout bound to the company-scoped Sales by Item provider | Visual Studio and legacy reconciliation pending |
| LR-100 | `rpt_sales_by_sales_code_report_gp_sum1` | `ERP_Lite/Reports/rpt_sales_by_sales_code_report_gp_sum1.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-101 | `rpt_sales_by_sales_code_report_gp` | `ERP_Lite/Reports/rpt_sales_by_sales_code_report_gp.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-102 | `rpt_sales_by_sales_code_report` | `ERP_Lite/Reports/rpt_sales_by_sales_code_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-103 | `rpt_sales_by_supplier` | `ERP_Lite/Reports/rpt_sales_by_supplier.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Suppliers designer imported | Runtime provider and reconciliation pending |
| LR-104 | `rpt_sales_code_report` | `ERP_Lite/Reports/rpt_sales_code_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-105 | `rpt_sales_journals` | `ERP_Lite/Reports/rpt_sales_journals.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer bound to company-scoped provider and compact selector | Visual Studio acceptance and legacy reconciliation pending |
| LR-106 | `rpt_stock_count_supplier1` | `ERP_Lite/Reports/rpt_stock_count_supplier1.cs` | ERP_Lite/GUI/StockTake.cs | Original Suppliers designer imported | Runtime provider and reconciliation pending |
| LR-107 | `rpt_stock_count_variances` | `ERP_Lite/Reports/rpt_stock_count_variances.cs` | ERP_Lite/GUI/StockTake.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-108 | `rpt_stock_count` | `ERP_Lite/Reports/rpt_stock_count.cs` | ERP_Lite/GUI/StockTake.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-109 | `rpt_stock_on_hand_reporting_count_new` | `ERP_Lite/Reports/rpt_stock_on_hand_reporting_count_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-110 | `rpt_stock_on_hand_reporting_new` | `ERP_Lite/Reports/rpt_stock_on_hand_reporting_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-111 | `rpt_stock_on_hand_reporting` | `ERP_Lite/Reports/rpt_stock_on_hand_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-112 | `rpt_supplier_balance_report` | `ERP_Lite/Reports/rpt_supplier_balance_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Suppliers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-113 | `rpt_supplier_detailed_ledger` | `ERP_Lite/Reports/rpt_supplier_detailed_ledger.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-114 | `rpt_supplier_list_report1` | `ERP_Lite/Reports/rpt_supplier_list_report1.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Suppliers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-115 | `rpt_supplier_out_report` | `ERP_Lite/Reports/rpt_supplier_out_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Suppliers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-116 | `rpt_supplier_out_supplier` | `ERP_Lite/Reports/rpt_supplier_out_supplier.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Suppliers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-117 | `rpt_suppliers_age` | `ERP_Lite/Reports/rpt_suppliers_age.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Suppliers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-118 | `rpt_totals_per_hour` | `ERP_Lite/Reports/rpt_totals_per_hour.cs` | Unresolved | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-119 | `rpt_trans_audit_trail` | `ERP_Lite/Reports/rpt_trans_audit_trail.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-120 | `rpt_transtion_summary_gp` | `ERP_Lite/Reports/rpt_transtion_summary_gp.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-121 | `rpt_transtion_summary` | `ERP_Lite/Reports/rpt_transtion_summary.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-122 | `rpt_trial_balance_basic` | `ERP_Lite/Reports/rpt_trial_balance_basic.cs` | Unresolved | Selector correction only; layout and report parity pending | Unreconciled |
| LR-123 | `rpt_user_list_reporting` | `ERP_Lite/Reports/rpt_user_list_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-124 | `rpt_vat_reporting` | `ERP_Lite/Reports/rpt_vat_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-125 | `rptA4GRV` | `ERP_Lite/Reports/rptA4GRV.cs` | ERP_Lite/GUI/InvoicePrint.cs | Trace pending | Unreconciled |
| LR-126 | `rptaccounlistedgrouped` | `ERP_Lite/Reports/rptaccounlistedgrouped.cs` | Unresolved | Trace pending | Unreconciled |
| LR-127 | `rptAssets` | `ERP_Lite/Reports/rptAssets.cs` | ERP_Lite/GUI/frmBalanceSheet.cs | Trace pending | Unreconciled |
| LR-128 | `rptBalanceSheet` | `ERP_Lite/Reports/rptBalanceSheet.cs` | ERP_Lite/GUI/frmBalanceSheet.cs | Trace pending | Unreconciled |
| LR-129 | `rptBalanceSheetSubReport` | `ERP_Lite/Reports/rptBalanceSheetSubReport.cs` | ERP_Lite/GUI/frmBalanceSheet.cs | Trace pending | Unreconciled |
| LR-130 | `rptBankRecon` | `ERP_Lite/Reports/rptBankRecon.cs` | Unresolved | Trace pending | Unreconciled |
| LR-131 | `rptbankreconnew` | `ERP_Lite/Reports/rptbankreconnew.cs` | ERP_Lite/GUI/frmBankRecon.cs | Original Cashbook designer imported | Runtime provider and reconciliation pending |
| LR-132 | `rptConsBalanceSheet` | `ERP_Lite/Reports/rptConsBalanceSheet.cs` | ERP_Lite/Reports/Select/consbalancesheetselect.cs | Trace pending | Unreconciled |
| LR-133 | `rptconsbalancesheetfull` | `ERP_Lite/Reports/rptconsbalancesheetfull.cs` | ERP_Lite/Reports/Select/consbalancesheetselect.cs | Trace pending | Unreconciled |
| LR-134 | `rptConsIncomeStatement` | `ERP_Lite/Reports/rptConsIncomeStatement.cs` | ERP_Lite/GUI/ConsIncomeStatement.cs<br>ERP_Lite/GUI/frmConsIncomeStatement.cs<br>ERP_Lite/Reports/Select/consincomestatement_select.cs | Trace pending | Unreconciled |
| LR-135 | `rptConsIncomeStatementFull` | `ERP_Lite/Reports/rptConsIncomeStatementFull.cs` | ERP_Lite/GUI/ConsIncomeStatement.cs<br>ERP_Lite/GUI/frmConsIncomeStatement.cs | Trace pending | Unreconciled |
| LR-136 | `rptconsincomestatementpartial` | `ERP_Lite/Reports/rptconsincomestatementpartial.cs` | ERP_Lite/Reports/Select/consincomestatement_select.cs | Trace pending | Unreconciled |
| LR-137 | `rptcustageverify` | `ERP_Lite/Reports/rptcustageverify.cs` | Unresolved | Original Customers designer imported | Runtime provider and reconciliation pending |
| LR-138 | `rptCustomerInfo` | `ERP_Lite/Reports/rptCustomerInfo.cs` | Unresolved | Original Customers designer imported | Runtime provider and reconciliation pending |
| LR-139 | `rptIncomeStatementBottomMtM` | `ERP_Lite/Reports/rptIncomeStatementBottomMtM.cs` | Unresolved | Trace pending | Unreconciled |
| LR-140 | `rptIncomeStatementBotton` | `ERP_Lite/Reports/rptIncomeStatementBotton.cs` | ERP_Lite/GUI/frmIncomeStatement.cs | Trace pending | Unreconciled |
| LR-141 | `rptIncomeStatementFull` | `ERP_Lite/Reports/rptIncomeStatementFull.cs` | ERP_Lite/GUI/frmIncomeStatement.cs | Trace pending | Unreconciled |
| LR-142 | `rptincomestatementtest` | `ERP_Lite/Reports/rptincomestatementtest.cs` | Unresolved | Trace pending | Unreconciled |
| LR-143 | `rptIncomeStatementTopMtM` | `ERP_Lite/Reports/rptIncomeStatementTopMtM.cs` | ERP_Lite/Reports/rptConsIncomeStatementFull.designer.cs<br>ERP_Lite/Reports/rptconsincomestatementpartial.Designer.cs | Trace pending | Unreconciled |
| LR-144 | `rptIncomeStatmentTop` | `ERP_Lite/Reports/rptIncomeStatmentTop.cs` | ERP_Lite/GUI/frmIncomeStatement.cs | Trace pending | Unreconciled |
| LR-145 | `rptM2Listing` | `ERP_Lite/Reports/rptM2Listing.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-146 | `rptSales_per_month` | `ERP_Lite/Reports/rptSales_per_month.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-147 | `rptsalespurchasespermonthperstore` | `ERP_Lite/Reports/rptsalespurchasespermonthperstore.cs` | Unresolved | Trace pending | Unreconciled |
| LR-148 | `rptSalestoCost` | `ERP_Lite/Reports/rptSalestoCost.cs` | Unresolved | Trace pending | Unreconciled |
| LR-149 | `rptSupplier_doc_Analysis` | `ERP_Lite/Reports/rptSupplier_doc_Analysis.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-150 | `rptSupplierPurchasesPerSupplier` | `ERP_Lite/Reports/rptSupplierPurchasesPerSupplier.cs` | ERP_Lite/Reports/IncomeStatementReport.cs<br>ERP_Lite/Reports/IncomeStatementReportold.cs | Original Suppliers designer imported | Runtime provider and reconciliation pending |
| LR-151 | `rptUnallocatedInvoices` | `ERP_Lite/Reports/rptUnallocatedInvoices.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-152 | `rptVatNonVatItems` | `ERP_Lite/Reports/rptVatNonVatItems.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-153 | `safe_stock_reporting` | `ERP_Lite/Reports/safe_stock_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-154 | `sales_by_inventory_category` | `ERP_Lite/Reports/sales_by_inventory_category.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original layout bound to the company-scoped Sales by Item provider | Visual Studio and legacy reconciliation pending |
| LR-155 | `sales_by_stores_gp_report_p` | `ERP_Lite/Reports/sales_by_stores_gp_report_p.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-156 | `sales_by_stores_gp_report` | `ERP_Lite/Reports/sales_by_stores_gp_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-157 | `sales_drill_down_adjust` | `ERP_Lite/Reports/sales_drill_down_adjust.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-158 | `sales_drill_down_adjustments` | `ERP_Lite/Reports/sales_drill_down_adjustments.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-159 | `sales_drill_down` | `ERP_Lite/Reports/sales_drill_down.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-160 | `sales_items_sales_rep_report_new_comm` | `ERP_Lite/Reports/sales_items_sales_rep_report_new_comm.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-161 | `sales_items_sales_rep_report_new` | `ERP_Lite/Reports/sales_items_sales_rep_report_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-162 | `sales_items_sales_rep_report` | `ERP_Lite/Reports/sales_items_sales_rep_report.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-163 | `sales_items_sales_rep_summary_report_com_nw` | `ERP_Lite/Reports/sales_items_sales_rep_summary_report_com_nw.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-164 | `sales_items_sales_rep_summary_report_com` | `ERP_Lite/Reports/sales_items_sales_rep_summary_report_com.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-165 | `sales_items_sales_rep_summary_report_new` | `ERP_Lite/Reports/sales_items_sales_rep_summary_report_new.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-166 | `sales_items_sales_rep_summary_report_newr` | `ERP_Lite/Reports/sales_items_sales_rep_summary_report_newr.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-167 | `sales_items_sales_rep_summary_report` | `ERP_Lite/Reports/sales_items_sales_rep_summary_report.cs` | Unresolved | Original Sales designer imported | Runtime provider and reconciliation pending |
| LR-168 | `slow_moving_item_report` | `ERP_Lite/Reports/slow_moving_item_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-169 | `stock_on_hand_supplier` | `ERP_Lite/Reports/stock_on_hand_supplier.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-170 | `StockTakeVarReport` | `ERP_Lite/Reports/StockTakeVarReport.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Inventory designer imported | Runtime provider and reconciliation pending |
| LR-171 | `summary_quote_report` | `ERP_Lite/Reports/summary_quote_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-172 | `summary_quotes_details_reporting` | `ERP_Lite/Reports/summary_quotes_details_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Customers designer imported and instantiated | Provider, selector and reconciliation pending |
| LR-173 | `supplier_invoice_doc` | `ERP_Lite/Reports/supplier_invoice_doc.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-174 | `supplier_invoice_report_new` | `ERP_Lite/Reports/supplier_invoice_report_new.cs` | Unresolved | Trace pending | Unreconciled |
| LR-175 | `supplier_invoice_report` | `ERP_Lite/Reports/supplier_invoice_report.cs` | ERP_Lite/GUI/CreatePurchaseOrder.cs<br>ERP_Lite/GUI/InvoicePrint.cs<br>ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-176 | `supplier_trans_summary_report` | `ERP_Lite/Reports/supplier_trans_summary_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-177 | `tax_report` | `ERP_Lite/Reports/tax_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-178 | `Tax_Reporting` | `ERP_Lite/Reports/Tax_Reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original Other designer imported | Runtime provider and reconciliation pending |
| LR-179 | `test` | `ERP_Lite/Reports/test.cs` | Unresolved | Trace pending | Unreconciled |
| LR-180 | `trial_balance_bottom` | `ERP_Lite/Reports/trial_balance_bottom.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Selector correction only; layout and report parity pending | Unreconciled |
| LR-181 | `trial_balance_report_new` | `ERP_Lite/Reports/trial_balance_report_new.cs` | Unresolved | Selector correction only; layout and report parity pending | Unreconciled |
| LR-182 | `trial_balance_report` | `ERP_Lite/Reports/trial_balance_report.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Selector correction only; layout and report parity pending | Unreconciled |
| LR-183 | `trial_balance_top` | `ERP_Lite/Reports/trial_balance_top.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Selector correction only; layout and report parity pending | Unreconciled |
| LR-184 | `turnoverTYD` | `ERP_Lite/Reports/turnoverTYD.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-185 | `turnoverYTDReport` | `ERP_Lite/Reports/turnoverYTDReport.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |
| LR-186 | `void_reporting` | `ERP_Lite/Reports/void_reporting.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Original POS designer imported | Runtime provider and reconciliation pending |
| LR-187 | `XtraReport1` | `ERP_Lite/Reports/XtraReport1.cs` | ERP_Lite/GUI/MaininterfaceERP.cs | Trace pending | Unreconciled |

## Launch and API tracing queue

| Evidence | File | Route and DB identifier candidates |
| --- | --- | --- |
| API | `LEGENDAPI/Controllers/CompanyReportController.cs` | list, update-viewstore, tblcompanies |
| API | `LEGENDAPI/Controllers/CustomerReportsController.cs` | history, view_customer_history |
| API | `LEGENDAPI/Controllers/CustomReportsController.cs` | favorite/list, favorite/save, run-ai-query, tblaireportfavorites |
| API | `LEGENDAPI/Controllers/PrintingController.cs` | create-invoice-tables, create-supplier-tables, customer-invoice/{docNumber}, invoice-settings, prepare-invoice-print, save-printer, supplier-invoice/{docNumber}, tblcustomers, tblledgerparameters, tblmulticurrency, tblmultistore, tblparameters, tblparameters2, tblprinters, tblsalesheader, tblsaleslines, tblsalesman, tblsuppliers, tblusers, view_customer_invoice, view_invoice_supplier_print |
| API | `LEGENDAPI/Controllers/ProcurementReportController.cs` | company-logo, customer-activity-list, global-customer-performance, tblcompanies, tblforex_history, tblparameters, view_customer_activity, view_customer_performance |
| API | `LEGENDAPI/Controllers/ReportJobsController.cs` | progress, result |
| API | `LEGENDAPI/Controllers/ReportsController.cs` | build-report-data, cgic-costing, company-logo, cost-higher-than-selling, create-cost-view, create-customer-age-view, create-customer-detailed-ledger-view, create-customer-ledger-view, create-customer-statement-view, create-turnover-ytd-view, customer-accounts, customer-age, customer-balances, customer-by-category, customer-create-date, customer-credit-limit, customer-invoice, customer-invoice-drilldown, customer-invoice-full, customer-last-buy, customer-ledger-detailed, customer-open-statement, customer-proforma-full, customer-statement, day-end, delivery-note, details-quote-items, details-quotes, drop-turnover-ytd-view, exclusive-sales-after-discount, ibt-report, inactive-customers, inventory-journal, invoice-drill, logo, manufacturing-history, returned-items, safe-stock, sales-by_item_individual, sales-by-cashier, sales-by-cashier-all, sales-by-category-detail, sales-by-category-detail-all, sales-by-category-gp, sales-by-category-gp-all, sales-by-customer, sales-by-customer-all, sales-by-item, sales-by-salesrep-gp, sales-by-salesrep-gp-all, sales-by-salesrep-gp-summary, sales-by-salesrep-gp-summary-all, sales-by-store-gp, sales-category, sales-codes, sales-journal, sales-journal-all, sales-rep-commission-monthly, sales-rep-item-commission, sales-rep-item-commission-monthly, sales-summary, stock-on-hand, stocktake-variance, summary-quotes, supplier-invoice-drilldown, transaction-summary, transaction-summary-all, turnover-ytd, users-report, tblcurrencyrates, tblcustomercategories, tblcustomers, tblinventory, tblinventorycategory, tblledgerparameters, tblledgertrn, tblmultistore, tblmultistoretrn, tblparameters, tblreportcustomercategory, tblsalesheader, tblsaleslines, tblsalesman, tblusers, view_cost_higher_than_selling, view_credit_balance_customer, view_customer_accounts, view_customer_balances, view_customer_by_category, view_customer_create, view_customer_detailed_ledger, view_customer_invoice, view_customer_last_buy, view_day_end, view_details_quotes, view_ibt_reports, view_inventory_journal, view_inventory_safety_stock, view_invoice_supplier_print, view_man_journal, view_open_item_statement, view_returned_items, view_sales_by_cashier, view_sales_by_customer, view_sales_by_sales_code_gp, view_sales_exclusive_after_discount, view_sales_journals, view_sales_store_gp, view_sales_summary_by_item, view_sales_summary_by_item_category, view_sales_summary_by_item_customer, view_stock_on_hand_detailed, view_stocktake_var, view_summary_quotes, view_supplier_invoice, view_transaction_summary, view_turnover_ytd |
| API | `LEGENDAPI/Controllers/ReportSelectorController.cs` | customers/categories, customers/categories-range, inventory/categories, inventory/create-safety-stock-view, inventory/get_inventory, ledger/accounts, ledger/cashbook-accounts, ledger/period, ledger/period-last, ledger/periods, price-list, reports/insert-data, reports/settings, reports/settings/save, tblcustomercategories, tblinventory, tblinventorycategory, tblledger, tblledgerparameters, tblmultistore, tblmultistoretrn, tblpricelist, tblreportsettings, tblsalesheader, tblsaleslines, tblsuppliers |
| API | `LEGENDAPI/Controllers/ReportTasksController.cs` | progress, result |
| API | `LEGENDAPI/Controllers/SaveReportSettingsController.cs` | report-settings/save, tblreportsettings |
| API | `LEGENDAPI/Controllers/SelectionReportController.cs` | document-type, generateDrillDown, generateReport, generateReportSupplier, invoice-drill, InvoiceReportSettings, item-history-document-type, load-document-report, tblreportsettings, tblsalesheader, tblsaleslines, view_customer_invoice, view_invoice_supplier_print |
| API | `LEGENDAPI/Controllers/SettingsController.cs` | print-settings, settings, tblledgerparameters, tblparameters, tblparameters2, tblprinters |
| Launch | `ERP_Lite/GUI/alternative_barcodes.cs` | tblmultibarcodes, view_barcodes_print |
| Launch | `ERP_Lite/GUI/BarcodePrint.cs` | tblbarcodelabels, tblbarcodeprint, tblinventory, tblmultistoretrn, tblpricelist, view_barcodes_print |
| Launch | `ERP_Lite/GUI/CashingUp.cs` | tblcashup, tbldenominators, tblparameters, tblparameters2, tblsalesheader, view_cashup_tills |
| Launch | `ERP_Lite/GUI/ConsIncomeStatement.cs` | tblmultistore |
| Launch | `ERP_Lite/GUI/CreatePurchaseOrder.cs` | tblsuppliers, view_invoice_supplier_print |
| Launch | `ERP_Lite/GUI/DeliveryModule.cs` | tblcustomers, tblparameters, tblsalesheader, tblsaleslines, tblusers, view_customer_invoice, view_delivery_note |
| Launch | `ERP_Lite/GUI/EditBOM.cs` | tblbomheader, tblbomlines, tblgroups, tblinventory, tblledgerparameters, tblmultistore, tblmultistoretrn, tblpricelist, tbltaxtypes, view_bom_reporting |
| Launch | `ERP_Lite/GUI/EditCustomer.cs` | tblapplications, tblbranch, tblbrazil_states, tblcrm_auth, tblcustomers, tbldbcredentials, tbldivisions, tblledgerparameters, tbllegend_loyalty_parameters, tblmarketing_types, tblmonthlycharges, tblpackages, tblsalesman, view_customer_history |
| Launch | `ERP_Lite/GUI/EditItemFile.cs` | tblinventory, tblitemsuppliers, tblledgerparameters |
| Launch | `ERP_Lite/GUI/EditLedgerAccount.cs` | tblentrytypecat, tblentrytypesub, tblledger, tblledgerparameters, view_gl_detailed_ledger |
| Launch | `ERP_Lite/GUI/FloatAmount.cs` | tblparameters, tblprinters, view_cashup_tills |
| Launch | `ERP_Lite/GUI/frmBalanceSheet.cs` | tblacc, tblfinancialaccounts, tblfinancialcategories, tblgroups, tblledger, tblmultistore, tblparameters, tbltransactions |
| Launch | `ERP_Lite/GUI/frmBankRecon.cs` | tblbankrecon, tblledger, tblledgerparameters, tblledgertrn, tblmultistore, tblparameters |
| Launch | `ERP_Lite/GUI/frmChartofAccounts.cs` | tblfinancialaccounts, tblfinancialcategories, tblledger, tbltransactions |
| Launch | `ERP_Lite/GUI/frmConsIncomeStatement.cs` | tblmultistore |
| Launch | `ERP_Lite/GUI/frmIncomeStatement.cs` | tblgroups, tblledger, tblledgerparameters, tblledgertrn, tblmultistore, tblparameters, view_gl_detailed_ledger |
| Launch | `ERP_Lite/GUI/ibt_print.cs` |  |
| Launch | `ERP_Lite/GUI/inventory_integrity_check.cs` | tblintergritycheck, tblledgerparameters, tblmultistore, tblmultistoretrn, tblparameters, tblsaleslines, view_inteegrity_check |
| Launch | `ERP_Lite/GUI/InventoryJournalNew.cs` | tblibt, tblibtnumbers, tblinventory, tbljournals, tblmultistoretrn, tblparameters, view_inventory_journal |
| Launch | `ERP_Lite/GUI/InvoicePrint.cs` | tblcustomerreceiptdb, tblcustomers, tblledgerparameters, tblparameters, tblparameters2, tblprinters, tblsalesheader, tblsaleslines, tblsuppliers, tblusers, view_invoice_supplier_print |
| Launch | `ERP_Lite/GUI/JournalEntry.cs` | tblcustomers, tblgroups, tblhrsetup, tblhrtotals, tbljournalentryparameters, tblledger, tblledgerparameters, tblmultistore, tblparameters, tblsuppliers, tbltaxtypes, view_journal_printing |
| Launch | `ERP_Lite/GUI/MaininterfaceERP.cs` | tblbomheader, tblbomlines, tblcompanies, tblcurrencyrates, tblcustomercategories, tblcustomers, tblentrytype, tblforex_history, tblinventory, tblinventorycategory, tblledger, tblledgerparameters, tblledgertrn, tblmarketing_history, tblmarketing_types, tblmultistore, tblmultistoretrn, tblparameters, tblparameters2, tblrental, tblreport_email_list, tblreportcustomercategory, tblsalesheader, tblsaleslines, tblsalesman, tblsuppliers, tbltaxtypes, tblusers, tblyearends, view_actual_vs_budget, view_bom_reporting, view_cash_movement, view_cashup_tills, view_containers, view_cost_higher_than_selling, view_credit_balance_customer, view_customer_accounts, view_customer_by_category, view_customer_create, view_customer_detailed_ledger, view_customer_detailed_ledger_new, view_customer_invoice, view_customer_last_buy, view_daily_turn_over_listing, view_day_end, view_day_end_till, view_detailed_transaction_audit_trail, view_details_quotes, view_general_ledger_listing, view_gl_balances, view_gl_detailed_ledger, view_ibt_reports, view_ibt_transfers, view_inactive_customers, view_income_statement_reporting, view_inventory_safety_stock, view_inventory_sequence, view_inventory_summary, view_inventory_valuation, view_invoice_supplier_print, view_item_drill, view_item_listing, view_item_reorder, view_man_journal, view_marketing_leads, view_new_daily_turn_over, view_open_item, view_open_item_statement, view_out_supplier_by_supplier_item, view_out_supplier_doc, view_payout_summary, view_rental_value, view_returned_items, view_sale_by_sale_rep_items, view_sales_by_cashier, view_sales_by_customer, view_sales_by_sales_code, view_sales_by_sales_code_gp, view_sales_exclusive_after_discount, view_sales_store_gp, view_sales_summary_by_item, view_sales_summary_by_item_category, view_sales_summary_by_item_customer, view_slow_moving_items, view_stock_aging, view_stock_on_hand, view_stock_on_hand_detailed, view_stock_price, view_stocktake_var, view_summary_quotes, view_supplier_accounts, view_supplier_detailed_ledger, view_supplier_trans_summary, view_tax_box, view_tax_report_new, view_transaction_summary, view_transaction_summary_by_customer, view_trial_balance, view_turnover_monthly, view_turnover_monthly_new, view_turnover_ytd, view_vat_report, view_void_items |
| Launch | `ERP_Lite/GUI/MakeBOM.cs` | view_bom_reporting |
| Launch | `ERP_Lite/GUI/Memorized.cs` | tblcustomers, tbldbcredentials, tblemployees, tblinventory, tblinventorycategory, tblmemorizedemails, tblmonthlycharges, tblmulticurrency, tblmultistore, tblmultistoretrn, tblpackages, tblparameters, tblsalesheader, tblsaleslines, tblsalesman, tbltaxtypes, tblusers, view_customer_invoice |
| Launch | `ERP_Lite/GUI/NewCompany.cs` |  |
| Launch | `ERP_Lite/GUI/pay_out.cs` | tblledger, tblmultistore, tblsalesheader, tblsuppliers |
| Launch | `ERP_Lite/GUI/ProcessCustomer.cs` | tblcustomers, tblinventory, tblmultistoretrn, tblparameters2, tblsalesheader, tblsaleslines, tblsalesman, tbltaxtypes, tblunposted |
| Launch | `ERP_Lite/GUI/ProcessSuplier.cs` | tblinventory, tblledgerparameters, tblmultistoretrn, tblsalesheader |
| Launch | `ERP_Lite/GUI/PropertyListings.cs` | tblrental |
| Launch | `ERP_Lite/GUI/SendEmailDocument.cs` | tblparameters |
| Launch | `ERP_Lite/GUI/SendEmailTransaction.cs` | tblparameters, tblsalesheader, tblsaleslines, view_customer_invoice |
| Launch | `ERP_Lite/GUI/smart_invoice.cs` | tblcustomerreceiptdb |
| Launch | `ERP_Lite/GUI/StockTake.cs` | tblgroups, tblinventory, tblinventorycategory, tblledgerparameters, tblmultistore, tblmultistoretrn, tblparameters, tblstocktakecat, tblstocktakeerp, tblstocktakeparameters, tblsuppliers, view_stock_count, view_stock_count_supplier, view_stock_count_variance |
| Launch | `ERP_Lite/GUI/TransactionListing.cs` | tblcustomers, tblsalesheader, tblsaleslines, view_customer_invoice |
| Launch | `ERP_Lite/GUI/UnmakeBOM.cs` | tblbomheader, tblgroups, tblinventory, tblledgerparameters, tblmadebom, tblmultistore, tblmultistoretrn, view_bom_reporting |
| Launch | `ERP_Lite/GUI/WebOrdering.cs` | tblcustomers, tblparameters, tblsalesheader, tblsaleslines, tblusers, view_customer_invoice, view_delivery_note |
| Launch | `ERP_Lite/PROCUREMENT/ProcurementContainer.cs` | tblcontainerheaders, tblcontaineritems, tblcontainerparameters, tblincoterms, tblinventory, tblmultistoretrn, tblparameters2, tblportdestination, tblportorigin, tblsaleslines, tblsuppliers, tbltaxtypes |
| Launch | `ERP_Lite/PROCUREMENT/ProcurementCustomers.cs` | tblcompanies |
| Launch | `ERP_Lite/PROCUREMENT/ProcurementLandedCost.cs` | tblaccounttspayable, tblcontainerheaders, tblcontaineritems, tblincoterms, tblinventory, tblmultistoretrn, tblsuppliers, tbltaxtypes |
| Launch | `ERP_Lite/PROCUREMENT/ProcurementReportView.cs` |  |
| Launch | `ERP_Lite/Reports/IncomeStatementReport.cs` | tblmultistore, tblparameters, tblparameters2, tblsuppliers |
| Launch | `ERP_Lite/Reports/IncomeStatementReportold.cs` | tblmultistore, tblparameters, tblparameters2, tblsuppliers |
| Launch | `ERP_Lite/Reports/rpt_customer_detailed_ledger.cs` | tblsalesheader, tblsaleslines |
| Launch | `ERP_Lite/Reports/rpt_supplier_detailed_ledger.cs` |  |
| Launch | `ERP_Lite/Reports/rptConsIncomeStatementFull.designer.cs` |  |
| Launch | `ERP_Lite/Reports/rptconsincomestatementpartial.Designer.cs` |  |
| Launch | `ERP_Lite/Reports/Select/consbalancesheetselect.cs` | tblledger, tblmultistore |
| Launch | `ERP_Lite/Reports/Select/consincomestatement_select.cs` | tblledger |
| Launch | `ERP_Lite/Reports/Select/customer_statement_select.cs` | tblcustomers, tblledgertrn, tblmultistore, tblparameters, tblreportcustomercategory, view_open_item_statement |
| Launch | `ERP_Lite/Reports/View/report_viewer.cs` |  |


### LR-099 and LR-154 Sales by Item

Open **Reports → Customers → Analyse Sales → Sales by Item**. The original
`salesByItemToolStripMenuItem1_Click` launches `sales_by_item_select`.
Unchecked Detailed Summary calls `load_report` and opens
`rpt_sales_by_items_report`. Its `view_sales_summary_by_item` query groups by
store, item and inventory category for Category. The legacy Inventory Item
variant groups by store and item. The existing web selector's Store option
uses the selected store range and shows a subtotal by store.

Checked Detailed Summary calls `load_report_gp_category` and opens
`sales_by_inventory_category`. This path uses
`view_sales_summary_by_item_category` and retains source transaction rows.
The original WinForms document preview action uses a shared work table.
The web layout sends the clicked document through the existing authorized
invoice tab instead. Both layouts use the view's signed sales, VAT, quantity
and cost values. GP totals use summed sales less summed costs, with a
zero-denominator guard.

The original customer category selector posted descriptions to LEGENDAPI
`/api/customers/customer-categories/save`, which truncated and repopulated
`tblreportcustomercategory` for the entire company. BackOffice accepts the
selected descriptions with each report request. No selection means all customer
categories. The selector reads existing valid dates from the signed-in ERP
user's `sales_by_itemvx` settings through `GET /api/reports/sales-by-item/options`.
Both layouts open through `SalesByItemReport~<criteria>` under company and store
authorization. No database migration is required.

Disposable MySQL benchmarks cover 1, 31, 73, 182, 365 and 730 days across two
assigned stores and all fixture categories. At 10,000, 50,000 and 100,000
source lines, summary mode returned 100 rows and detailed mode returned every
source line. The two-year fixture generated a two-page summary. Detailed mode
loaded about 154 MiB of managed allocations at 100,000 lines in one run.
That measure is cumulative allocation during data loading, not peak process
memory. The full 100,000-line detailed document and the live view's execution
plan still require acceptance on a representative company database. The
provider uses the registered connection's existing command timeout and adds no
report row limit.

#### Visual Studio routing retest

The primary Visual Studio checkout was on `fix/report-sales-journals` at
`38c492b`. Its Debug DLL contained `LegacySalesJournals` and lacked
`LegacySalesByItem`. The two branches have the same fallback line number
because each branch registers a different report above that line. PR #16
already recognizes the exact `SalesByItemReport~` prefix emitted by the UI.

Stop both projects in Visual Studio, then open `LegendSystems.sln` from the
linked `sales-by-item/BackOffice-ERP` checkout on `fix/report-sales-by-item`.
Pull the branch with `git pull --ff-only` in that checkout, then clean and
rebuild the solution in Debug. Launch the API and Web HTTPS profiles from
that solution. In the API output, a Sales by Item request now logs the
selected provider, build version and trace ID. Leave the other checkout's
uncommitted work in place. Use the same company and date range to open
Sales by Item with Detailed Summary off and then on.

The viewer's font URLs also lacked files. The three icon fonts now come from
the same DevExtreme 22.1.15 release as the checked-in JavaScript and CSS.
### LR-105 Sales Journals

Open **Reports → Customers → Analyse Sales → Sales Journals**. The legacy BT launcher
`load_report_sales_journal` uses `sales_journal_select` and
`LEGENDAPI ReportsController.GetSalesJournalAll`. The original query is:

```sql
SELECT * FROM view_sales_journals
WHERE sale_date BETWEEN {0} AND {1}
  AND doc_type IN (1, 2, 7)
  AND Store_Code BETWEEN {2} AND {3}
```

The API endpoint `GET /api/reports/sales-journal-all` and viewer
`SalesJournalsReport~<criteria>` share `LegacySalesJournals`. The query uses typed
parameters, includes the entire ending day and limits rows to assigned stores.
The original designer supplies grouping and totals. The report uses the selected
company's logo when available, displays the current ERP username and removes
restricted costs from both data and grouped totals. The selector reads existing
dates for the signed-in ERP user's legacy `sales_journalr` settings when available.
No database migration is required. The separate legacy non-BT query remains outside
the all-journal workflow.

The first Visual Studio test returned HTTP 200 with a failed `openReport`
envelope and no pages. The callback fixture reproduced the failure by storing a
truncated logo. The journal query returned 1,000 rows, then image decoding threw
before the layout was bound. Sales Journals now logs the logo error and renders
with an empty picture box. The view and original financial expressions are
unchanged. Server logs record each provider stage, loaded column types and page
count. Failed viewer requests return a support reference while exception details
stay in the API logs. The fixture confirms this failure mode. The live company
cause remains subject to its API logs and a Visual Studio retest.
