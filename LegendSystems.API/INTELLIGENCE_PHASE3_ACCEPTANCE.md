# Intelligence Phase 3 findings and acceptance

This is the first Priority 1 increment for draft PR #11. The report catalogue and query-plan changes are in IntelligenceQuestionParts, IntelligenceCustomerQuestions, IntelligenceCapability, IntelligenceController and IntelligenceQuery. The shared ledger expressions are in LedgerAccountBalances and are consumed by both GeneralLedgerController and Intelligence. The renderer changes are in intelligence.js. Regression evidence comes from IntelligenceChecks, the Central Auth disposable MySQL tests, and synthetic Chrome checks. Synthetic browser checks do not exercise central login or actual ERP navigation.

| Finding | Reported problem and cause | Change and regression coverage | Remaining limitation |
| --- | --- | --- | --- |
| A03 | Negative stock included positive and zero values in the earlier release because comparisons were ignored | Retained the typed SQL stock comparison. Parser and disposable MySQL checks exercise negative stock, store scoping and duplicate inventory records | Full-result export and verified overstock rules remain open |
| A04 | Several results showed codes only | Scoped customer and invoice names, supplier descriptions, ledger descriptions/categories and alias-first store names. SQL descriptions use single-value lookups to avoid multiplying rows | Unimplemented entities still lack projections |
| A05 | Customer questions with store suffixes missed the anchored grammar | Extracted store and calendar period independently. Added combined buyer and master scope checks | Credit limits, active/blocked master filters, purchase inactivity and ranking remain open |
| A06 | User listing failed before Phase 2 | Kept the authorized directory. Disposable tests cover blocked users and authorization denial after permission removal | Store, specific permission and activity filters remain open |
| A07 | Graph words did not affect output | Typed visualization, period comparison labels and difference, suitable chart or message. Parser, zero-prior SQL and synthetic browser checks cover the change | Arbitrary output instructions and full export remain open |
| A08 | Last six months was outside the date vocabulary | Central calendar parser, completed/rolling periods, monthly series. Date-bound and parser tests cover the defaults | Fiscal calendar and complete prior-year period comparisons remain open |
| A09 | Supplier master search lacked a handler | Supplier directory with a standalone ERP permission and scoped master lookup. A disposable test verifies the store and column projection | Supplier activity, contacts, categories and aging remain open |
| A10–11 | Credit notes and tax invoices lacked dedicated report types | Separate authorized templates use final ERP type 2 and 1. Disposable fixture covers a pending invoice, signed credit and store separation | No amount, cancellation or account filters yet |
| A12 | Ledger account balances lacked a handler | Chart of Accounts uses the existing periods 1–13 expressions for both years. Parser and fixture cover stored balances, requested store and permission | As-of balances, trial balance and statements remain open |
| A13 | Reported large AR balances lacked reconciliation against the same company and filters | Traced existing AR shared definitions and preserved them. No live values were assumed incorrect or adjusted | Reconcile the reported accounts with aging, opening balances, allocations and reversed/cancelled documents on an approved backup |

## Functional cases

"Parser" indicates plan construction or rejection only. "Fixture" indicates an executed disposable database check. These statuses are not a claim of authenticated end-to-end acceptance.

| ID | Question or capability | Status |
| --- | --- | --- |
| 01 | How much did we sell today? | Existing sales; date parser and fixture sales formula |
| 02 | Show the top 10 products | Existing ranking and duplicate-safe fixture |
| 03 | Compare with the previous month with a graphs | Parser; comparison fixture and synthetic chart |
| 04 | Give me all the sales for the last 6 months | Parser; completed calendar months, monthly totals |
| 05 | List customers who bought last month in store 001 | Combined parser; buyer and store fixture checks |
| 06 | I want a list of all my customers for store 002 | Scoped master-plan parser |
| 07 | List all customer that bought last month | Parser and buyer fixture |
| 08 | List of my suppliers | Parser and supplier fixture |
| 09 | Give me the credit notes for the laste 6 months | Parser and signed credit fixture |
| 10 | Give me only Tax Invoices for that last 6 months | Parser and final invoice fixture |
| 11 | Give me all the ledger accounts and there balances for store 002 | Parser and ledger fixture |
| 12 | Give me all inventory items which are below zero on stock on hand | Parser and negative-stock fixture |
| 13 | Show stock between 10 and 50 | Parser; inclusive filter |
| 14 | Show products below reorder minimum | Existing validated stock plan; parser |
| 15 | Show all items with no stock | Zero-stock parser; no fresh zero-stock result fixture |
| 16 | List me all the users in the system | Parser, directory fixture and permission checks |
| 17 | Show outstanding customer balances | Existing AR invoices; reported balances not reconciled |
| 18 | Show overdue supplier accounts | Unsupported; existing due-this-week report is separate |
| 19 | Show sales by branch with a graph | Existing branch query with visualization output; synthetic render |
| 20 | Show the trial balance for store 002 | Unsupported; parser verifies no substituted ledger report |
| 21 | Show the income statement for the previous financial year | Unsupported |
| 22 | Show products with no sales in 90 days | Existing inventory activity template; no fresh database acceptance |
| 23 | Show the top 10 customers by sales | Unsupported |
| 24 | Show supplier invoices due this week | Existing AP due-week plan; parser |
| 25 | Show stock valuation for store 002 | Scoped parser and existing valuation fixture |
| 26 | Show tax invoices above R10,000 for store 001 | Unsupported amount filter; parser rejects |
| 27 | Show credit notes and exclude cancelled documents | Unsupported cancellation condition |
| 28 | Compare monthly sales for this year and last year | Unsupported historical series comparison |
| 29 | Show sales excluding VAT | Existing tax-exclusive definition; supply a period |
| 30 | Now show the same results as a graph | Parser preserves report; synthetic chart |
| 31 | Export all matching results | Unsupported; existing CSV exports the displayed page |
| 32 | Which products should we reorder? | Below-reorder report requires an explicit quantity/minimum question; recommendation pending |
| 33 | Show all ledger accounts with zero balances | Zero current-year balance plan; parser |
| 34 | Show customer purchases for the last financial period | Unsupported until fiscal period resolution |
| 35 | Give me a detailed report on store 002 | Unsupported multi-report overview |

## Pending acceptance

Authenticated Visual Studio checks with the local Demo company remain pending. Financial acceptance also needs fixtures or approved backup records for reversals, cancellation states, multi-currency, customer and supplier aging, opening balances and trial balance. Security acceptance still needs dedicated authenticated tests for company switching, expired licences, stale export links and provider outputs with unexpected fields. Existing scoped permission and company-target fixtures and strict provider allowlist tests remain in place. Durable history, expanded documents, knowledge retrieval, orchestration, exports and administration will need separate increments.
