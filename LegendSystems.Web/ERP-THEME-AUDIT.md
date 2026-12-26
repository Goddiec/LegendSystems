# ERP theme audit

The original register below documents the previous audit at commit `54f1b65`. The latest template and renderer-state results follow it.

## Method and scope

Headless Chrome loaded 149 LegendSystems.Web HTML templates from an isolated local HTTP fixture. It served original markup and CSS and ran the theme bootstrap. Business scripts, API calls and external resources were disabled. The baseline is PR #8 commit `10e70bf`. The scan examined visible text and enabled form controls at 1024 × 768. It resolved CSS foreground colours and composited transparent ancestor backgrounds. It flagged contrast below 4.5:1 for normal text and 3:1 for large text. Gradients, images, reduced-opacity content and visual control boundaries need manual review. A zero-flag result is limited to the elements sampled.

- White Mode templates with at least one contrast flag: **82 before, 65 after**.
- Dark Mode templates with at least one contrast flag: **128 before, 128 after**.
- Shell horizontal bounds passed at 1024 × 768, 1280 × 720, 1366 × 768, 1440 × 900, 1920 × 1080 and 2560 × 1440.
- Native Windows scaling, live tabs, company switching, sign-in/out, role-dependent flows, chart data and report output require Visual Studio testing.
- The populated rows below are synthetic DOM fixtures. The original renderer, API results and posting actions require live verification. The opened dialogs were visual fixtures.
- Before-and-after screenshots were captured for the reported default views in both themes, with additional captures of General Ledger, customer processing, employee self-service and job card maintenance.

## Reported HTTP 403 responses

The reported authorization failures were outside the theme changes. Financial Statements calls `GET /api/stores`, `GET /api/financialstatements/periods`, and `GET /api/financialstatements/report`. Job Card Register calls `GET /api/job-cards/lookups` and the paginated `GET /api/job-cards` list. These are candidates to check in the browser Network panel. The reported responses were not reproduced offline, and permissions were left in force.

## Page register

“Flags” counts visible contrast candidates for review. “Template bounds” means a document-width measurement, with vertical layout and hidden content still requiring manual checks.

| Page | White Mode | Dark Mode | Dynamic Content | Dialogs | Responsive | Result |
|---|---|---|---|---|---|---|
| `accountspayable.html` | 40 sampled; 21 → 0 flags | 40 sampled; 3 → 3 flags | Synthetic row visible in both modes | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `accountsreceivable.html` | 45 sampled; 20 → 0 flags | 45 sampled; 2 → 2 flags | Synthetic row visible in both modes | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `addsupplierinvoice.html` | 31 sampled; 3 → 3 flags | 31 sampled; 5 → 5 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `approvalcenter.html` | 56 sampled; 25 → 0 flags | 56 sampled; 2 → 2 flags | Synthetic row visible in both modes | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `bom.html` | 52 sampled; 20 → 2 flags | 52 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `booking.html` | 81 sampled; 13 → 3 flags | 81 sampled; 17 → 17 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `cashbook.html` | 61 sampled; 34 → 1 flags | 61 sampled; 2 → 2 flags | Synthetic row visible in both modes | One open-state fixture in both modes | Template bounds at 1024 × 768 | Contrast review required |
| `cashbookdescriptions.html` | 15 sampled; 3 → 1 flags | 15 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `central-account.html` | 4 sampled; 0 → 1 flags | 4 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `central-admin-login.html` | 8 sampled; 0 → 1 flags | 8 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `central-admin.html` | 1 sampled; 0 → 0 flags | 1 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `central-login.html` | 12 sampled; 0 → 1 flags | 12 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `companysettings.html` | 31 sampled; 1 → 0 flags | 31 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `containerplanner.html` | 74 sampled; 6 → 6 flags | 74 sampled; 19 → 19 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `create_company.html` | 42 sampled; 1 → 0 flags | 42 sampled; 8 → 8 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/accounts.html` | 80 sampled; 27 → 13 flags | 80 sampled; 22 → 22 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/activities.html` | 48 sampled; 20 → 10 flags | 48 sampled; 14 → 14 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/campaigns.html` | 31 sampled; 17 → 7 flags | 31 sampled; 11 → 11 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/cases.html` | 43 sampled; 15 → 2 flags | 43 sampled; 10 → 10 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/contacts.html` | 69 sampled; 23 → 10 flags | 69 sampled; 15 → 15 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/contracts-renewals.html` | 49 sampled; 18 → 4 flags | 49 sampled; 12 → 12 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/journey-builder.html` | 32 sampled; 17 → 7 flags | 32 sampled; 12 → 12 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/knowledge-base.html` | 45 sampled; 17 → 7 flags | 45 sampled; 11 → 11 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/leads.html` | 97 sampled; 31 → 16 flags | 97 sampled; 26 → 26 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/lifecycle.html` | 72 sampled; 33 → 21 flags | 72 sampled; 15 → 15 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/loyalty-rewards.html` | 51 sampled; 26 → 15 flags | 51 sampled; 18 → 18 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/opportunities.html` | 69 sampled; 5 → 4 flags | 69 sampled; 14 → 14 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/reports.html` | 46 sampled; 15 → 4 flags | 46 sampled; 11 → 11 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/settings.html` | 44 sampled; 16 → 3 flags | 44 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/surveys-feedback.html` | 54 sampled; 18 → 5 flags | 54 sampled; 13 → 13 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `crm/touchpoints.html` | 35 sampled; 16 → 6 flags | 35 sampled; 11 → 11 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `customer.html` | 56 sampled; 0 → 0 flags | 56 sampled; 9 → 9 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `customer_lookup.html` | 15 sampled; 3 → 1 flags | 15 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `customercategory.html` | 19 sampled; 4 → 3 flags | 19 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `customerprice.html` | 42 sampled; 0 → 1 flags | 42 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `dashboard-management.html` | 59 sampled; 20 → 2 flags | 59 sampled; 14 → 14 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `dashboard.html` | 64 sampled; 3 → 0 flags | 64 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `dashboardnormal.html` | 40 sampled; 16 → 0 flags | 40 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `data-import-export.html` | 53 sampled; 19 → 19 flags | 53 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `database_backup_restore.html` | 42 sampled; 3 → 0 flags | 42 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `employeemanagement.html` | 48 sampled; 15 → 1 flags | 48 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `employeeselfservice.html` | 63 sampled; 36 → 0 flags | 63 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `financialstatements.html` | 43 sampled; 16 → 0 flags | 43 sampled; 3 → 3 flags | Synthetic row visible in both modes | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `forgot-password.html` | 7 sampled; 0 → 1 flags | 7 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `generalledger.html` | 40 sampled; 0 → 0 flags | 40 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `ibt.html` | 35 sampled; 2 → 2 flags | 35 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `index.html` | 45 sampled; 1 → 1 flags | 45 sampled; 0 → 0 flags | Requires live API verification | Not tested | Shell at six sizes | Contrast review required |
| `inventorycategory.html` | 19 sampled; 4 → 3 flags | 19 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `inventorycategory2.html` | 18 sampled; 4 → 3 flags | 18 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `inventorycategory3.html` | 18 sampled; 4 → 3 flags | 18 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `inventorycategory4.html` | 18 sampled; 4 → 3 flags | 18 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `invoice_link.html` | 36 sampled; 5 → 0 flags | 36 sampled; 10 → 10 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `itemdetails.html` | 18 sampled; 5 → 1 flags | 18 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `itemlist_lookup.html` | 15 sampled; 1 → 0 flags | 15 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `jobcard.html` | 91 sampled; 37 → 1 flags | 91 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `jobcard_register.html` | 42 sampled; 8 → 0 flags | 42 sampled; 0 → 0 flags | Synthetic row visible in both modes | One open-state fixture in both modes | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `jobcardcar.html` | 90 sampled; 13 → 0 flags | 90 sampled; 20 → 20 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `journalentry.html` | 29 sampled; 4 → 0 flags | 29 sampled; 4 → 4 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `leavemanagement.html` | 0 sampled; 0 → 0 flags | 0 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `ledger.html` | 48 sampled; 1 → 1 flags | 48 sampled; 5 → 5 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `ledgeraccount_lookup.html` | 12 sampled; 1 → 1 flags | 12 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `login.html` | 15 sampled; 3 → 2 flags | 15 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `manufacturingproductionplanning.html` | 42 sampled; 19 → 0 flags | 42 sampled; 0 → 0 flags | Synthetic row visible in both modes | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `mrp.html` | 57 sampled; 15 → 0 flags | 57 sampled; 8 → 8 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `payroll.html` | 46 sampled; 15 → 0 flags | 46 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `pendingdocuments.html` | 15 sampled; 0 → 0 flags | 15 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `printinvoice.html` | 33 sampled; 2 → 2 flags | 33 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `processcustomer.html` | 64 sampled; 9 → 0 flags | 64 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `processsupplier.html` | 65 sampled; 11 → 0 flags | 65 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `product.html` | 79 sampled; 0 → 0 flags | 79 sampled; 5 → 5 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `products-dashboard.html` | 58 sampled; 23 → 0 flags | 58 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `profile.html` | 34 sampled; 7 → 6 flags | 34 sampled; 5 → 5 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `purchase_order_listing.html` | 16 sampled; 0 → 0 flags | 16 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `qualitycontrol.html` | 73 sampled; 8 → 8 flags | 73 sampled; 10 → 10 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `quotation_list.html` | 18 sampled; 0 → 0 flags | 18 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `register.html` | 19 sampled; 0 → 1 flags | 19 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `report-designer.html` | 4 sampled; 0 → 0 flags | 4 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `report-library.html` | 5 sampled; 0 → 0 flags | 5 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `reportSelect/account_listing.html` | 15 sampled; 0 → 0 flags | 15 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/balance_sheet.html` | 14 sampled; 0 → 0 flags | 14 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/cash_movement.html` | 19 sampled; 0 → 0 flags | 19 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/cashbookSelect.html` | 21 sampled; 0 → 0 flags | 21 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/cashup_summary.html` | 13 sampled; 0 → 0 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_age_analysis.html` | 21 sampled; 0 → 0 flags | 21 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_balance.html` | 12 sampled; 0 → 0 flags | 12 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_credit_limit.html` | 17 sampled; 0 → 0 flags | 17 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_doc.html` | 16 sampled; 12 → 12 flags | 16 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_listing.html` | 12 sampled; 0 → 0 flags | 12 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_listing_by_category.html` | 13 sampled; 0 → 0 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/customer_monthly_statement.html` | 19 sampled; 0 → 0 flags | 19 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/daily_turnover_listing.html` | 14 sampled; 0 → 0 flags | 14 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/day_end.html` | 14 sampled; 0 → 0 flags | 14 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/detailed_ledger.html` | 21 sampled; 0 → 0 flags | 21 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/detailed_ledger_by_customer.html` | 17 sampled; 0 → 0 flags | 17 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/exclusive_sale_after_discount.html` | 13 sampled; 0 → 0 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/income_statement.html` | 12 sampled; 0 → 0 flags | 12 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/ledger_account_balances.html` | 21 sampled; 0 → 0 flags | 21 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/ledger_category_list.html` | 7 sampled; 0 → 0 flags | 7 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/line_discount.html` | 13 sampled; 0 → 0 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/monthly_turnover_listing.html` | 13 sampled; 0 → 0 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/payout_summary.html` | 13 sampled; 0 → 0 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/quotation_byItem.html` | 15 sampled; 0 → 0 flags | 15 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/quotation_summary.html` | 18 sampled; 0 → 0 flags | 18 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/returned_items.html` | 20 sampled; 0 → 0 flags | 20 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_by_cashier.html` | 16 sampled; 0 → 0 flags | 16 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_by_category_gp.html` | 16 sampled; 0 → 0 flags | 16 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_by_customer.html` | 16 sampled; 0 → 0 flags | 16 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_by_item.html` | 19 sampled; 0 → 0 flags | 19 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_by_item_sales_rep.html` | 12 sampled; 0 → 0 flags | 12 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_by_sales_rep.html` | 17 sampled; 0 → 0 flags | 17 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/sales_journals.html` | 12 sampled; 0 → 0 flags | 12 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_age.html` | 20 sampled; 0 → 0 flags | 20 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `reportSelect/supplier_balances.html` | 15 sampled; 0 → 0 flags | 15 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_category_list.html` | 6 sampled; 0 → 0 flags | 6 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_detailed_ledger.html` | 20 sampled; 0 → 0 flags | 20 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_doc.html` | 23 sampled; 0 → 0 flags | 23 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_document_summary.html` | 20 sampled; 0 → 0 flags | 20 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_listing.html` | 20 sampled; 0 → 0 flags | 20 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `reportSelect/supplier_purchases_journal.html` | 20 sampled; 0 → 0 flags | 20 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/supplier_remittance.html` | 21 sampled; 0 → 0 flags | 21 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/tax_report_select.html` | 18 sampled; 0 → 0 flags | 18 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/transaction_audit_trial.html` | 24 sampled; 0 → 0 flags | 24 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/transaction_summary.html` | 20 sampled; 0 → 0 flags | 20 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/transaction_summary_by_customer_pos.html` | 20 sampled; 0 → 0 flags | 20 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/trial_balance.html` | 16 sampled; 0 → 0 flags | 16 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reportSelect/user_listing.html` | 7 sampled; 0 → 0 flags | 7 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reports.html` | 4 sampled; 1 → 1 flags | 4 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `reset-password.html` | 13 sampled; 0 → 1 flags | 13 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `salesman.html` | 33 sampled; 1 → 1 flags | 33 sampled; 5 → 5 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `salesrep.html` | 12 sampled; 3 → 1 flags | 12 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `salesworkspace.html` | 56 sampled; 12 → 0 flags | 56 sampled; 13 → 13 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `setup_interview.html` | 11 sampled; 1 → 1 flags | 11 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `smartworkflow.html` | 70 sampled; 14 → 14 flags | 70 sampled; 12 → 12 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `stock-age-details.html` | 33 sampled; 5 → 0 flags | 33 sampled; 6 → 6 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `stockadjustment.html` | 36 sampled; 6 → 6 flags | 36 sampled; 4 → 4 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `store.html` | 56 sampled; 2 → 2 flags | 56 sampled; 5 → 5 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `store_list.html` | 12 sampled; 3 → 1 flags | 12 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `supplier.html` | 63 sampled; 37 → 15 flags | 63 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `supplier_document_link.html` | 34 sampled; 11 → 11 flags | 34 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `supplier_lookup.html` | 15 sampled; 3 → 1 flags | 15 sampled; 2 → 2 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `supplier_pending_documents.html` | 23 sampled; 0 → 0 flags | 23 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Sampled contrast clear; live review pending |
| `suppliercategory.html` | 19 sampled; 4 → 3 flags | 19 sampled; 3 → 3 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `treasury-dashboard.html` | 113 sampled; 2 → 4 flags | 113 sampled; 0 → 0 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `useraccount.html` | 45 sampled; 0 → 0 flags | 45 sampled; 2 → 2 flags | Requires live API verification | One open-state fixture in both modes | Template bounds at 1024 × 768 | Contrast review required |
| `usergroups.html` | 67 sampled; 1 → 0 flags | 67 sampled; 7 → 7 flags | Requires live API verification | One open-state fixture in both modes | Template bounds at 1024 × 768 | Contrast review required |
| `userlisting.html` | 16 sampled; 5 → 5 flags | 16 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `verify-email.html` | 10 sampled; 0 → 1 flags | 10 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `warehouses.html` | 50 sampled; 9 → 0 flags | 50 sampled; 13 → 13 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |
| `yearend.html` | 56 sampled; 23 → 23 flags | 58 sampled; 1 → 1 flags | Requires live API verification | Not tested | Template bounds at 1024 × 768 | Contrast review required |


## Semantic component follow-up

Baseline commit: 54f1b65. Offline Chrome exercised the existing event and render functions on isolated Sales Rep, Ledger, customer and supplier processing, and Manufacturing pages. The fixture intercepted requests and refused writes. It used synthetic identities and data. Treasury snapshots use its checked-in illustration. Source review also looked for hardcoded status and alert palettes in the other HTML templates and first-party stylesheets.

The comparison measured visible text and enabled controls on solid or transparent backgrounds. Gradients, opacity effects, keyboard-only interactions, essential control boundaries and icons require visual review. Numeric flags are candidates, not WCAG conformance results.

- 149 templates measured again. 64 have one or more White Mode candidates and 128 have one or more Dark Mode candidates in the current sampler.
- 58 after-state and theme combinations at 1440 × 900, with matching before capture attempts.
- 348 state, theme and viewport measurements across the six requested resolutions. 0 flagged a document overflow, clipped control or oversized visible dialog by the heuristic. The JSON detail retains all measurements.
- Renderer script exceptions recorded by Chrome: 0. Template-only script exceptions: 0.
- Live ERP data, authentication, permissions, native Windows scaling, payment/posting operations, unvisited module states and native dropdown rendering still need owner verification. The Financial Statements and Job Card Register 403 cases above remain separate.

### Latest template register

| Page | White sampled / flags | Dark sampled / flags | Width overflow White / Dark |
|---|---:|---:|---:|
| accountspayable.html | 40 / 0 | 40 / 3 | 0 / 0 |
| accountsreceivable.html | 45 / 0 | 45 / 2 | 0 / 0 |
| addsupplierinvoice.html | 31 / 3 | 31 / 5 | 0 / 0 |
| approvalcenter.html | 56 / 0 | 56 / 2 | 0 / 0 |
| bom.html | 52 / 2 | 52 / 3 | 0 / 0 |
| booking.html | 81 / 3 | 81 / 17 | 0 / 0 |
| cashbook.html | 61 / 1 | 61 / 2 | 0 / 0 |
| cashbookdescriptions.html | 15 / 1 | 15 / 2 | 0 / 0 |
| central-account.html | 4 / 1 | 4 / 0 | 0 / 0 |
| central-admin-login.html | 8 / 1 | 8 / 1 | 0 / 0 |
| central-admin.html | 1 / 0 | 1 / 0 | 0 / 0 |
| central-login.html | 12 / 1 | 12 / 1 | 0 / 0 |
| companysettings.html | 31 / 0 | 31 / 2 | 0 / 0 |
| containerplanner.html | 74 / 6 | 74 / 19 | 0 / 0 |
| create_company.html | 42 / 0 | 42 / 8 | 0 / 0 |
| crm/accounts.html | 80 / 13 | 80 / 22 | 0 / 0 |
| crm/activities.html | 48 / 10 | 48 / 14 | 0 / 0 |
| crm/campaigns.html | 31 / 7 | 31 / 11 | 0 / 0 |
| crm/cases.html | 43 / 2 | 43 / 10 | 0 / 0 |
| crm/contacts.html | 69 / 10 | 69 / 15 | 0 / 0 |
| crm/contracts-renewals.html | 49 / 4 | 49 / 12 | 0 / 0 |
| crm/journey-builder.html | 32 / 7 | 32 / 12 | 0 / 0 |
| crm/knowledge-base.html | 45 / 7 | 45 / 11 | 0 / 0 |
| crm/leads.html | 97 / 16 | 97 / 26 | 0 / 0 |
| crm/lifecycle.html | 72 / 21 | 72 / 15 | 0 / 0 |
| crm/loyalty-rewards.html | 51 / 15 | 51 / 18 | 0 / 0 |
| crm/opportunities.html | 69 / 4 | 69 / 14 | 0 / 0 |
| crm/reports.html | 46 / 4 | 46 / 11 | 0 / 0 |
| crm/settings.html | 44 / 3 | 44 / 3 | 0 / 0 |
| crm/surveys-feedback.html | 54 / 5 | 54 / 13 | 0 / 0 |
| crm/touchpoints.html | 35 / 6 | 35 / 11 | 0 / 0 |
| customer.html | 56 / 0 | 56 / 9 | 0 / 0 |
| customer_lookup.html | 15 / 1 | 15 / 2 | 0 / 0 |
| customercategory.html | 19 / 3 | 19 / 3 | 0 / 0 |
| customerprice.html | 42 / 1 | 42 / 1 | 0 / 0 |
| dashboard-management.html | 59 / 2 | 59 / 14 | 0 / 0 |
| dashboard.html | 64 / 0 | 64 / 2 | 0 / 0 |
| dashboardnormal.html | 40 / 0 | 40 / 2 | 0 / 0 |
| data-import-export.html | 53 / 19 | 53 / 2 | 0 / 0 |
| database_backup_restore.html | 42 / 0 | 42 / 2 | 0 / 0 |
| employeemanagement.html | 48 / 1 | 48 / 1 | 0 / 0 |
| employeeselfservice.html | 63 / 0 | 63 / 0 | 0 / 0 |
| financialstatements.html | 43 / 0 | 43 / 3 | 0 / 0 |
| forgot-password.html | 7 / 1 | 7 / 1 | 0 / 0 |
| generalledger.html | 40 / 0 | 40 / 3 | 0 / 0 |
| ibt.html | 35 / 2 | 35 / 1 | 0 / 0 |
| index.html | 45 / 1 | 45 / 0 | 0 / 0 |
| inventorycategory.html | 19 / 3 | 19 / 3 | 0 / 0 |
| inventorycategory2.html | 18 / 3 | 18 / 3 | 0 / 0 |
| inventorycategory3.html | 18 / 3 | 18 / 3 | 0 / 0 |
| inventorycategory4.html | 18 / 3 | 18 / 3 | 0 / 0 |
| invoice_link.html | 36 / 0 | 36 / 10 | 0 / 0 |
| itemdetails.html | 18 / 1 | 18 / 0 | 0 / 0 |
| itemlist_lookup.html | 15 / 0 | 15 / 0 | 0 / 0 |
| jobcard.html | 89 / 1 | 89 / 2 | 0 / 0 |
| jobcard_register.html | 42 / 0 | 42 / 0 | 0 / 0 |
| jobcardcar.html | 88 / 0 | 88 / 20 | 0 / 0 |
| journalentry.html | 29 / 0 | 29 / 4 | 0 / 0 |
| leavemanagement.html | 0 / 0 | 0 / 0 | 0 / 0 |
| ledger.html | 48 / 1 | 48 / 5 | 0 / 0 |
| ledgeraccount_lookup.html | 12 / 1 | 12 / 2 | 0 / 0 |
| login.html | 15 / 2 | 15 / 3 | 0 / 0 |
| manufacturingproductionplanning.html | 42 / 0 | 42 / 0 | 0 / 0 |
| mrp.html | 57 / 0 | 57 / 8 | 0 / 0 |
| payroll.html | 46 / 0 | 46 / 1 | 0 / 0 |
| pendingdocuments.html | 15 / 0 | 15 / 0 | 0 / 0 |
| printinvoice.html | 30 / 2 | 30 / 2 | 0 / 0 |
| processcustomer.html | 64 / 0 | 64 / 0 | 0 / 0 |
| processsupplier.html | 65 / 0 | 65 / 0 | 0 / 0 |
| product.html | 79 / 0 | 79 / 5 | 0 / 0 |
| products-dashboard.html | 58 / 0 | 58 / 2 | 0 / 0 |
| profile.html | 34 / 6 | 34 / 5 | 0 / 0 |
| purchase_order_listing.html | 16 / 0 | 16 / 2 | 0 / 0 |
| qualitycontrol.html | 73 / 8 | 73 / 10 | 0 / 0 |
| quotation_list.html | 18 / 0 | 18 / 2 | 0 / 0 |
| register.html | 19 / 1 | 19 / 1 | 0 / 0 |
| report-designer.html | 4 / 0 | 4 / 0 | 0 / 0 |
| report-library.html | 5 / 0 | 5 / 0 | 0 / 0 |
| reportSelect/account_listing.html | 15 / 0 | 15 / 1 | 0 / 0 |
| reportSelect/balance_sheet.html | 14 / 0 | 14 / 1 | 0 / 0 |
| reportSelect/cash_movement.html | 19 / 0 | 19 / 1 | 0 / 0 |
| reportSelect/cashbookSelect.html | 21 / 0 | 21 / 1 | 0 / 0 |
| reportSelect/cashup_summary.html | 13 / 0 | 13 / 1 | 0 / 0 |
| reportSelect/customer_age_analysis.html | 21 / 0 | 21 / 1 | 0 / 0 |
| reportSelect/customer_balance.html | 12 / 0 | 12 / 1 | 0 / 0 |
| reportSelect/customer_credit_limit.html | 17 / 0 | 17 / 1 | 0 / 0 |
| reportSelect/customer_doc.html | 16 / 12 | 16 / 1 | 0 / 0 |
| reportSelect/customer_listing.html | 12 / 0 | 12 / 1 | 0 / 0 |
| reportSelect/customer_listing_by_category.html | 13 / 0 | 13 / 1 | 0 / 0 |
| reportSelect/customer_monthly_statement.html | 19 / 0 | 19 / 1 | 0 / 0 |
| reportSelect/daily_turnover_listing.html | 14 / 0 | 14 / 1 | 0 / 0 |
| reportSelect/day_end.html | 14 / 0 | 14 / 1 | 0 / 0 |
| reportSelect/detailed_ledger.html | 21 / 0 | 21 / 1 | 0 / 0 |
| reportSelect/detailed_ledger_by_customer.html | 17 / 0 | 17 / 1 | 0 / 0 |
| reportSelect/exclusive_sale_after_discount.html | 13 / 0 | 13 / 1 | 0 / 0 |
| reportSelect/income_statement.html | 12 / 0 | 12 / 1 | 0 / 0 |
| reportSelect/ledger_account_balances.html | 21 / 0 | 21 / 1 | 0 / 0 |
| reportSelect/ledger_category_list.html | 7 / 0 | 7 / 1 | 0 / 0 |
| reportSelect/line_discount.html | 13 / 0 | 13 / 1 | 0 / 0 |
| reportSelect/monthly_turnover_listing.html | 13 / 0 | 13 / 1 | 0 / 0 |
| reportSelect/payout_summary.html | 13 / 0 | 13 / 1 | 0 / 0 |
| reportSelect/quotation_byItem.html | 15 / 0 | 15 / 1 | 0 / 0 |
| reportSelect/quotation_summary.html | 18 / 0 | 18 / 1 | 0 / 0 |
| reportSelect/returned_items.html | 20 / 0 | 20 / 1 | 0 / 0 |
| reportSelect/sales_by_cashier.html | 16 / 0 | 16 / 1 | 0 / 0 |
| reportSelect/sales_by_category_gp.html | 16 / 0 | 16 / 1 | 0 / 0 |
| reportSelect/sales_by_customer.html | 16 / 0 | 16 / 1 | 0 / 0 |
| reportSelect/sales_by_item.html | 19 / 0 | 19 / 1 | 0 / 0 |
| reportSelect/sales_by_item_sales_rep.html | 12 / 0 | 12 / 1 | 0 / 0 |
| reportSelect/sales_by_sales_rep.html | 17 / 0 | 17 / 1 | 0 / 0 |
| reportSelect/sales_journals.html | 12 / 0 | 12 / 1 | 0 / 0 |
| reportSelect/supplier_age.html | 20 / 0 | 20 / 0 | 0 / 0 |
| reportSelect/supplier_balances.html | 15 / 0 | 15 / 1 | 0 / 0 |
| reportSelect/supplier_category_list.html | 6 / 0 | 6 / 1 | 0 / 0 |
| reportSelect/supplier_detailed_ledger.html | 20 / 0 | 20 / 1 | 0 / 0 |
| reportSelect/supplier_doc.html | 23 / 0 | 23 / 1 | 0 / 0 |
| reportSelect/supplier_document_summary.html | 20 / 0 | 20 / 1 | 0 / 0 |
| reportSelect/supplier_listing.html | 20 / 0 | 20 / 0 | 0 / 0 |
| reportSelect/supplier_purchases_journal.html | 20 / 0 | 20 / 1 | 0 / 0 |
| reportSelect/supplier_remittance.html | 21 / 0 | 21 / 1 | 0 / 0 |
| reportSelect/tax_report_select.html | 18 / 0 | 18 / 1 | 0 / 0 |
| reportSelect/transaction_audit_trial.html | 24 / 0 | 24 / 1 | 0 / 0 |
| reportSelect/transaction_summary.html | 20 / 0 | 20 / 1 | 0 / 0 |
| reportSelect/transaction_summary_by_customer_pos.html | 20 / 0 | 20 / 1 | 0 / 0 |
| reportSelect/trial_balance.html | 16 / 0 | 16 / 1 | 0 / 0 |
| reportSelect/user_listing.html | 7 / 0 | 7 / 1 | 0 / 0 |
| reports.html | 4 / 1 | 4 / 0 | 0 / 0 |
| reset-password.html | 13 / 1 | 13 / 1 | 0 / 0 |
| salesman.html | 33 / 1 | 33 / 5 | 0 / 0 |
| salesrep.html | 12 / 1 | 12 / 2 | 0 / 0 |
| salesworkspace.html | 56 / 0 | 56 / 13 | 0 / 0 |
| setup_interview.html | 11 / 1 | 11 / 2 | 0 / 0 |
| smartworkflow.html | 70 / 14 | 70 / 12 | 0 / 0 |
| stock-age-details.html | 33 / 0 | 33 / 6 | 0 / 0 |
| stockadjustment.html | 36 / 6 | 36 / 4 | 0 / 0 |
| store.html | 56 / 2 | 56 / 5 | 0 / 0 |
| store_list.html | 12 / 1 | 12 / 2 | 0 / 0 |
| supplier.html | 63 / 15 | 63 / 0 | 0 / 0 |
| supplier_document_link.html | 34 / 11 | 34 / 0 | 0 / 0 |
| supplier_lookup.html | 15 / 1 | 15 / 2 | 0 / 0 |
| supplier_pending_documents.html | 23 / 0 | 23 / 0 | 0 / 0 |
| suppliercategory.html | 19 / 3 | 19 / 3 | 0 / 0 |
| treasury-dashboard.html | 113 / 0 | 113 / 0 | 0 / 0 |
| useraccount.html | 45 / 0 | 45 / 2 | 0 / 0 |
| usergroups.html | 67 / 0 | 67 / 7 | 0 / 0 |
| userlisting.html | 16 / 5 | 16 / 1 | 0 / 0 |
| verify-email.html | 10 / 1 | 10 / 1 | 0 / 0 |
| warehouses.html | 50 / 0 | 50 / 13 | 0 / 0 |
| yearend.html | 56 / 23 | 58 / 1 | 0 / 0 |

### Renderer and visual states

| Page | State | Mode | Before flags | After flags | Rows or lookups sampled | Layout flags across sizes | Fixture note |
|---|---|---|---:|---:|---|---:|---|
| salesman.html | details | light | 1 | 1 | — | 0 | Offline |
| salesman.html | details | dark | 5 | 5 | — | 0 | Offline |
| salesman.html | balances | light | 1 | 1 | — | 0 | Offline |
| salesman.html | balances | dark | 5 | 5 | — | 0 | Offline |
| salesman.html | user-fields | light | 1 | 1 | — | 0 | Offline |
| salesman.html | user-fields | dark | 5 | 5 | — | 0 | Offline |
| generalledger.html | Ledger Activity | light | 0 | 0 | — | 0 | Offline |
| generalledger.html | Ledger Activity | dark | 3 | 3 | — | 0 | Offline |
| generalledger.html | Chart of Accounts | light | 0 | 0 | — | 0 | Offline |
| generalledger.html | Chart of Accounts | dark | 3 | 3 | — | 0 | Offline |
| generalledger.html | Trial Balance | light | 0 | 0 | — | 0 | Offline |
| generalledger.html | Trial Balance | dark | 3 | 3 | — | 0 | Offline |
| generalledger.html | Trial balance warning | light | 4 | 0 | — | 0 | Offline |
| generalledger.html | Trial balance warning | dark | 3 | 3 | — | 0 | Offline |
| generalledger.html | Trial balance balanced | light | 0 | 0 | — | 0 | Offline |
| generalledger.html | Trial balance balanced | dark | 3 | 3 | — | 0 | Offline |
| processcustomer.html | Tax Invoice | light | 1 | 0 | 3 | 0 | Offline |
| processcustomer.html | Tax Invoice | dark | 0 | 0 | 3 | 0 | Offline |
| processcustomer.html | Credit Note | light | 1 | 0 | 3 | 0 | Offline |
| processcustomer.html | Credit Note | dark | 0 | 0 | 3 | 0 | Offline |
| processcustomer.html | Quotation | light | 1 | 0 | 3 | 0 | Offline |
| processcustomer.html | Quotation | dark | 0 | 0 | 3 | 0 | Offline |
| processcustomer.html | Sales Order | light | 1 | 0 | 3 | 0 | Offline |
| processcustomer.html | Sales Order | dark | 0 | 0 | 3 | 0 | Offline |
| processcustomer.html | open-lookup | light | 1 | 0 | — | 0 | Offline |
| processcustomer.html | open-lookup | dark | 0 | 0 | — | 0 | Offline |
| processsupplier.html | Supplier Invoice | light | 1 | 0 | 3 | 0 | Offline |
| processsupplier.html | Supplier Invoice | dark | 1 | 1 | 3 | 0 | Offline |
| processsupplier.html | Supplier Credit Note | light | 1 | 0 | 3 | 0 | Offline |
| processsupplier.html | Supplier Credit Note | dark | 1 | 1 | 3 | 0 | Offline |
| processsupplier.html | Purchase Order | light | 1 | 0 | 3 | 0 | Offline |
| processsupplier.html | Purchase Order | dark | 1 | 1 | 3 | 0 | Offline |
| processsupplier.html | Goods Received Voucher | light | 1 | 0 | 3 | 0 | Offline |
| processsupplier.html | Goods Received Voucher | dark | 1 | 1 | 3 | 0 | Offline |
| processsupplier.html | open-lookup | light | 1 | 0 | — | 0 | Offline |
| processsupplier.html | open-lookup | dark | 1 | 1 | — | 0 | Offline |
| manufacturingproductionplanning.html | overview | light | 3 | 0 | 4 | 0 | Offline |
| manufacturingproductionplanning.html | overview | dark | 0 | 0 | 4 | 0 | Offline |
| manufacturingproductionplanning.html | planning | light | 2 | 0 | 5 | 0 | Offline |
| manufacturingproductionplanning.html | planning | dark | 1 | 1 | 5 | 0 | Offline |
| manufacturingproductionplanning.html | orders | light | 12 | 0 | 7 | 0 | Offline |
| manufacturingproductionplanning.html | orders | dark | 5 | 5 | 7 | 0 | Offline |
| manufacturingproductionplanning.html | bom | light | 4 | 0 | 2 | 0 | Offline |
| manufacturingproductionplanning.html | bom | dark | 2 | 2 | 2 | 0 | Offline |
| manufacturingproductionplanning.html | materials | light | 1 | 0 | 5 | 0 | Offline |
| manufacturingproductionplanning.html | materials | dark | 1 | 1 | 5 | 0 | Offline |
| manufacturingproductionplanning.html | routing | light | 5 | 0 | 10 | 0 | Offline |
| manufacturingproductionplanning.html | routing | dark | 1 | 1 | 10 | 0 | Offline |
| manufacturingproductionplanning.html | quality | light | 6 | 0 | 4 | 0 | Offline |
| manufacturingproductionplanning.html | quality | dark | 1 | 1 | 4 | 0 | Offline |
| manufacturingproductionplanning.html | costing | light | 1 | 0 | 3 | 0 | Offline |
| manufacturingproductionplanning.html | costing | dark | 1 | 1 | 3 | 0 | Offline |
| manufacturingproductionplanning.html | reports | light | 0 | 0 | 5 | 0 | Offline |
| manufacturingproductionplanning.html | reports | dark | 0 | 0 | 5 | 0 | Offline |
| manufacturingproductionplanning.html | badge-variants | light | 14 | 0 | — | 0 | Offline |
| manufacturingproductionplanning.html | badge-variants | dark | 0 | 0 | — | 0 | Offline |
| treasury-dashboard.html | default | light | 4 | 0 | — | 0 | Offline |
| treasury-dashboard.html | default | dark | 0 | 0 | — | 0 | Offline |

### Flag interpretation

The three sampled White Mode state flags in Sales Rep Maintenance are the same toolbar icon across its three tabs. Its measured contrast is 4.18:1. The icon is accompanied by a visible action label and exceeds the 3:1 non-text threshold. It remains in the raw count. The remaining project-wide candidates have not been cleared.

The first viewport run flagged clipped Customer Processing controls at 1024 × 768. After matching the scroll fallback to the header wrap breakpoint, the final measured states returned zero layout flags.
