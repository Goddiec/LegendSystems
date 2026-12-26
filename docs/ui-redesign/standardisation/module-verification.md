# Module-by-module verification — final design standardisation

Each listed template was rendered in both light and dark themes at 1024×768, 1280×720, 1366×768, 1440×900, 1920×1080 and 2560×1440. A visual smoke check is not functional acceptance: all real-data operations, hidden/dynamic states, permissions, popup interactions, printing, keyboard sequences and business workflows still require owner QA.

The automated check compares visible input/select/textarea/button rectangles (coordinates, dimensions and font size, tolerance 1px) and visibility at each resolution. Root horizontal overflow threshold is 2px. Dark body colour is measured; the colour audit flags sizeable (>4,000px²) possible legacy navy/blue/light-grey surfaces, not every individual colour, computed contrast ratio or chart. Existing chart bars are intentional.

**All 183 interactive templates: 12 renders each; no load errors, root horizontal overflow, measured control-geometry or visibility discrepancies; all dark bodies #000000.**

| Template | Action toolbar treatment | Renders | Layout parity | Dark colour review | Individual attention |
|---|---|---:|---|---|---|
| `LegendSystems.POS/wwwroot/account_payment.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/airtime.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/cashup.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/cashup_issue_float.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/customer-list.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/index.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/item-list.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/layby.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/ledger_listing.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/login.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/payout.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/price-check.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/quotation_list.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/salesrep-list.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/supplier_listing.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/tender_sale.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/till_settings.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.POS/wwwroot/transaction_list.html` | POS shared palette / native controls | 12 | Pass | No large neutral colour candidates detected | Verify authenticated till, hardware and transaction flow |
| `LegendSystems.Web/wwwroot/accountspayable.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/accountsreceivable.html` | 3 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/addsupplierinvoice.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/approvalcenter.html` | 3 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/audit-trail.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/bankfeeds.html` | 4 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/bom.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/booking.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/cashbook.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify posting, validation, lookup, grid, keyboard and permission workflows |
| `LegendSystems.Web/wwwroot/cashbookdescriptions.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/central-account.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/central-admin-login.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/central-admin.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/central-login.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/companysettings.html` | 3 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/containerplanner.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/create_company.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/accounts.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/activities.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/campaigns.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/cases.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/contacts.html` | 1 explicit shared action group(s) | 12 | Pass | 5 existing categorical chart-bar observations retained | Chart colours retained; verify populated charts |
| `LegendSystems.Web/wwwroot/crm/contracts-renewals.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/journey-builder.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/knowledge-base.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/leads.html` | 1 explicit shared action group(s) | 12 | Pass | 2 existing categorical chart-bar observations retained | Chart colours retained; verify populated charts |
| `LegendSystems.Web/wwwroot/crm/lifecycle.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/loyalty-rewards.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/opportunities.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/reports.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/settings.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/surveys-feedback.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/crm/touchpoints.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/customer.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/customer_lookup.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/customercategory.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/customerprice.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/dashboard-management.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/dashboard.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/dashboardnormal.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/data-import-export.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/database_backup_restore.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/employeemanagement.html` | 7 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/employeeselfservice.html` | 8 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/financialstatements.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/forgot-password.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/generalledger.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/ibt.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify posting, validation, lookup, grid, keyboard and permission workflows |
| `LegendSystems.Web/wwwroot/index.html` | Existing redesigned navigation shell | 12 | Pass | No large neutral colour candidates detected | Check live navigation/company selection, active menu, profiles and permissions |
| `LegendSystems.Web/wwwroot/inventorycategory.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/inventorycategory2.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/inventorycategory3.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/inventorycategory4.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/invoice_link.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/itemdetails.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/itemlist_lookup.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/jobcard.html` | 3 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/jobcard_register.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/jobcardcar.html` | 4 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/journalentry.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify posting, validation, lookup, grid, keyboard and permission workflows |
| `LegendSystems.Web/wwwroot/leavemanagement.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/ledger.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/ledgeraccount_lookup.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/login.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/manufacturingproductionplanning.html` | 9 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/mrp.html` | 5 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/payroll.html` | 9 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/pendingdocuments.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/printinvoice.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/processcustomer.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify posting, validation, lookup, grid, keyboard and permission workflows |
| `LegendSystems.Web/wwwroot/processsupplier.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify posting, validation, lookup, grid, keyboard and permission workflows |
| `LegendSystems.Web/wwwroot/product.html` | Approved master (unchanged light) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/products-dashboard.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/profile.html` | 3 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/purchase_order_listing.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/qualitycontrol.html` | 11 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/quotation_list.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/register.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/report-designer.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/report-library.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/reportSelect/account_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/balance_sheet.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/cash_movement.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/cashbookSelect.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/cashup_summary.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_age_analysis.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_balance.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_credit_limit.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_doc.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_listing_by_category.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/customer_monthly_statement.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/daily_turnover_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/day_end.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/detailed_ledger.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/detailed_ledger_by_customer.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/exclusive_sale_after_discount.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/income_statement.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_activity_summary.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_inventory_ibt.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_inventoty_valuation.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_item_chronology.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_item_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_item_order.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_item_squence.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_slow_moving.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_stock_on_hand.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inv_stock_variance.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/inventory_category_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/ledger_account_balances.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/ledger_category_list.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/line_discount.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/monthly_turnover_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/payout_summary.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/quotation_byItem.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/quotation_summary.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/returned_items.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_by_cashier.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_by_category_gp.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_by_customer.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_by_item.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_by_item_sales_rep.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_by_sales_rep.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/sales_journals.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/selectYTDTurnover.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/selectYTDsales.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_age.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_balances.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_category_list.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_detailed_ledger.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_doc.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_document_summary.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_purchases_journal.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/supplier_remittance.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/tax_report_select.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/transaction_audit_trial.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/transaction_summary.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/transaction_summary_by_customer_pos.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/trial_balance.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reportSelect/user_listing.html` | Shared selector / confirmation styling | 12 | Pass | No large neutral colour candidates detected | Verify embedded selector, filters, actual report and print |
| `LegendSystems.Web/wwwroot/reports.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/reset-password.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/salesman.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/salesrep.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/salesworkspace.html` | 4 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/setup_interview.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/smartworkflow.html` | 11 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/stock-age-details.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/stockadjustment.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify posting, validation, lookup, grid, keyboard and permission workflows |
| `LegendSystems.Web/wwwroot/store-performance.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/store.html` | 2 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Verify flag/logo and store bindings locally |
| `LegendSystems.Web/wwwroot/store_list.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/supplier.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/supplier_document_link.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/supplier_lookup.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/supplier_pending_documents.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/suppliercategory.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/treasury-dashboard.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/useraccount.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/usergroups.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/userlisting.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/verify-email.html` | Shared palette / existing context-specific controls | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/warehouses.html` | 8 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |
| `LegendSystems.Web/wwwroot/yearend.html` | 1 explicit shared action group(s) | 12 | Pass | No large neutral colour candidates detected | Live/dynamic QA pending |

## Deliberate exclusions and gaps

- `LegendSystems.POS/wwwroot/Desktop/Electron/a4-print.html` is unchanged to preserve printed fiscal layout.
- Distinct digital receipt and procurement-dashboard templates were not found in this repository. The existing Container Planner, manufacturing/MRP, warehouse and procurement-related navigation remain wired exactly as before. No new business routes or data were invented.
- The shell fixture mounts Product statically. Screenshots with loading masks, blank fields, default template values or unavailable external image assets are offline fixtures (not proof of live data or broken integrations).
- The broad page-by-page review is automated, not a claim of a human visual inspection of every individual dynamic state. Priority screenshots were inspected and iterated. Smaller hardcoded colours, contrast, inaccessible or clipped nested content and interactive states may require further local verification.
- All existing JS scripts, APIs, C#, database/auth configuration and migrations are unchanged. No database contact.
