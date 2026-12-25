# BackOffice ERP Technical Codebase Audit

**Audit date:** 8 December 2026
**Branch / revision:** `feature/erp-codebase-audit` / `fba513a0292bde65fecb48fe863116ba5879f66f`
**Scope:** Static source, project/configuration templates, tracked assets, package declarations, and local builds. No database connection or migration was run. No live browser/API behavior was exercised. Local ignored configuration values and secret values were not read or reproduced.

## 1. Executive summary

The solution is a four-application ERP: a .NET 8 API and static .NET 8 web host, a .NET 9 Electron/web POS, and a .NET Framework 4.6.2 DevExpress report designer. Web and POS call the API over HTTPS, passing a bearer token and company database name in `X-Company`. The API runs JWT validation, selects a company schema from that header and uses MySQL through direct MySqlConnector calls and EF Core in a smaller transaction-processing area.

All four projects built successfully on this branch. The API had no compile errors and emitted **1,584 warning diagnostics** in the captured build output (warning-code breakdown in §8); the other three emitted none. NuGet vulnerability metadata could not be retrieved because nuget.org was unreachable from this environment.

### Highest-priority confirmed findings

1. **Company selection is client-controlled and is not bound into the JWT.** `AuthController.GenerateJwtToken` has no company claim, and company DB selection is derived from `X-Company` plus the shared `DefaultConnection` credentials. A signed-in client can therefore request another syntactically valid company database if those DB credentials can access it. This needs an authorization/tenant membership check at the API boundary.
2. **Legacy passwords are reversibly encrypted.** `LegacyPasswordDecryptor.Decrypt/Verify` uses AES-CBC with a fixed zero IV and decrypts database password values to compare them. This preserves legacy compatibility but does not provide modern password-storage guarantees.
3. **Company migrations run in the request pipeline.** `Program.cs` invokes `DatabaseMigrationService.RunMigrationsAsync` before each authenticated request (once per DB per API process). The service creates/alters migration history and applies pending migration code automatically. A deployment or migration defect can therefore turn ordinary API traffic into a schema-changing operation or a 500 for a company.
4. **Authorization is not consistently declared at API controller/action boundaries.** 77 of 87 controller files contain `[Authorize]`; one contains `[AllowAnonymous]`; no global fallback authorization policy is configured in `Program.cs`. Auth routes are intentionally public, but other unannotated controllers should be verified individually and protected by server-side permission checks.
5. **Reporting layout storage is shared and filesystem-backed.** `FileReportStorageWebExtension` documents that any authenticated ERP user can create/edit layouts; it is not company- or user-scoped. The DevExpress reporting middleware is registered separately from MVC authorization, so its effective authorization must be verified in a running deployment.

## 2. Architecture overview

### Application roles and communication

| Application | Runtime / framework | Primary responsibility | Communication |
|---|---|---|---|
| LegendSystems.API | ASP.NET Core Web API, .NET 8 | Authentication, ERP endpoints, company database access, hosted processing, report endpoints | HTTPS REST; JWT bearer auth; `X-Company` chooses company schema |
| LegendSystems.Web | ASP.NET Core static-file host, .NET 8; browser HTML/CSS/JS; Electron packaging dependencies also declared | Back-office screens and report designer/viewer UI | Browser fetch calls to API; static host itself has no business API |
| LegendSystems.POS | ASP.NET Core static-file host, .NET 9; Electron packaging | Till UI, sales, tender, cashup and customer/item lookups | Browser/Electron fetch calls to API; JWT and `X-Company` headers |
| LegendSystems.Reports.Design | .NET Framework 4.6.2 Windows/WinForms class library | DevExpress report design-time classes/layouts | Design-time assets are consumed/maintained separately; runtime report services are hosted by API and embedded in Web |

The API base URL appears directly in Web's shared API configuration and in POS JavaScript defaults. Local development uses the configured HTTPS API URL; the browser clients call API routes directly and depend on CORS.

### Technologies and dependencies

- **API:** Microsoft.AspNetCore.Authentication.JwtBearer 8.0.33; Pomelo.EntityFrameworkCore.MySql 9.0.0; MySqlConnector 2.6.2 and MySql.Data 8.0.33; EntityFramework 6.5.2; Swashbuckle.AspNetCore 6.6.2; DevExpress.AspNetCore.Reporting 22.1.15; System.IdentityModel.Tokens.Jwt 8.23.0.
- **Web:** .NET 8 host; DevExpress.Reporting.Core 22.1.15; Swashbuckle.AspNetCore 6.6.2; npm manifest also declares Electron 35.1.5, electron-builder 26.0.12, DevExpress reporting/analytics 22.1.15, and Express 4.21.2.
- **POS:** .NET 9 host and Electron 35.0.0 manifest dependency.
- **Reports.Design:** .NET Framework 4.6.2 and DevExpress assemblies 22.1.15.0.

The API carries both legacy EF6 and EF Core/Pomelo along with two MySQL client libraries. This may be intentional for different modules, but increases provider/version surface and should be rationalized only after confirming usage. DevExpress 22.1 and the .NET Framework 4.6.2 designer are old dependency baselines; verify vendor support and compatibility before upgrades. The API and POS target different .NET major versions, which is acceptable for HTTP integration but adds separate runtime deployment requirements.

### Main services / API flow

`LegendSystems.API/Program.cs` registers scoped services for migration, cashbook posting, Smartcall, SARS updates and processing audit; a singleton transaction DbContext factory; hosted data-processing and SARS services; typed HttpClient registrations; JWT auth; CORS; Swagger in Development; and DevExpress reporting providers. Web/POS obtain a token from `AuthController.Login`, persist it client-side, and add `Authorization: Bearer` plus `X-Company` on authenticated API calls. The API validates JWT issuer, audience, signature and lifetime with 30-second clock skew; controller code opens MySQL connections using the configured default server/credentials and replaces the database with the company header.

## 3. LegendSystems.API assessment

### Controllers and endpoint surface

Static inventory found **84 controllers with 412 HTTP-attributed actions** (235 GET, 118 POST, 30 PUT, 24 DELETE, 1 PATCH). Routes below are source route templates; `[controller]` is the controller token where present. Actions include authentication, setup, accounting, inventory, payroll/HR, approvals, POS, reporting, transaction posting, imports and exports.

| Controller | HTTP route template → action |
|---|---|
| `AccountPaymentController` | `GET api/account-payment/customer/{customerCode}/transactions` → `GetCustomerTransactions`<br>`POST api/account-payment/receipt` → `CreateReceiptHeader` |
| `AccountsPayableController` | `GET api/accountspayable/supplier-invoices` → `GetSupplierInvoices`<br>`GET api/accountspayable/supplier-age-analysis` → `GetSupplierAgeAnalysis`<br>`GET api/accountspayable/suppliers/{supplierCode}/outstanding-invoices` → `GetOutstandingSupplierInvoices`<br>`POST api/accountspayable/supplier-invoices` → `AddSupplierInvoice`<br>`POST api/accountspayable/supplier-payments` → `RecordSupplierPayment`<br>`GET api/accountspayable/supplier-payments` → `GetSupplierPayments` |
| `AccountsReceivableController` | `GET api/[controller]/invoices` → `GetCustomerInvoices`<br>`GET api/[controller]/receipts` → `GetPostedReceipts`<br>`GET api/[controller]/receipts/{journalId:int}/allocations` → `GetReceiptAllocations`<br>`POST api/[controller]/allocate` → `AllocateReceipt`<br>`DELETE api/[controller]/allocations/{id:int}` → `ReverseAllocation` |
| `ApprovalsController` | `GET api/approvals/requests` → `GetRequests`<br>`GET api/approvals/summary` → `GetSummary`<br>`GET api/approvals/requests/{id:long}` → `GetRequest`<br>`POST api/approvals/requests/{id:long}/decision` → `Decide`<br>`GET api/approvals/setup/users` → `GetApprovalSetupUsers`<br>`GET api/approvals/setup/rules` → `GetApprovalSetupRules`<br>`POST api/approvals/setup/rules` → `SaveApprovalRoute`<br>`POST api/approvals/setup/rules/status` → `SetApprovalRouteStatus` |
| `AuthController` | `GET api/[controller]/test-company-connection` → `TestCompanyConnection`<br>`POST api/[controller]/login` → `Login`<br>`POST api/[controller]/manager-authorise` → `ManagerAuthorise` |
| `BOMController` | `GET api/bom/initialize` → `Initialize`<br>`GET api/bom/next-number/{storeCode}` → `NextNumber`<br>`GET api/bom/all` → `GetAllBoms`<br>`GET api/bom/first` → `NavigateEnd`<br>`GET api/bom/last` → `NavigateEnd`<br>`POST api/bom/previous` → `GetNavigationCode`<br>`POST api/bom/next` → `GetNavigationCode`<br>`GET api/bom/{code}` → `GetBom`<br>`GET api/bom/bom-lines/{bomCode}` → `GetBomLines`<br>`GET api/bom/bom-code-exists/{code}` → `CodeExists`<br>`GET api/bom/item-lookup` → `ItemLookup`<br>`GET api/bom/validate-manufactured-item` → `ValidateManufacturedItem`<br>`GET api/bom/item-prices/{itemCode}` → `ItemPrices`<br>`GET api/bom/search` → `Search`<br>`GET api/bom/list` → `Search`<br>`POST api/bom/save` → `SaveCore`<br>`POST api/bom/create` → `SaveCore`<br>`PUT api/bom/update` → `SaveCore`<br>`POST api/bom/check-and-save` → `SaveCore`<br>`DELETE api/bom/delete-line/{bomCode}/{itemCom}` → `DeleteLine`<br>`DELETE api/bom/delete/{code}` → `Delete` |
| `CashBookController` | `POST api/cashbook/post-payments` → `PostPayments`<br>`POST api/cashbook/post-receipts` → `PostReceipts`<br>`GET api/cashbook/taxes` → `GetCashbookTaxes`<br>`GET api/cashbook/cashbooksettings` → `GetCashBookSettings`<br>`GET api/cashbook/settings` → `GetCashBookSettings`<br>`GET api/cashbook/balance` → `GetCashbookBalance`<br>`POST api/cashbook/transactions` → `SaveCashbookTransactions`<br>`GET api/cashbook/transactions` → `GetCashbookTransactions` |
| `CashbookDescriptionController` | `GET api/lookups/descriptions` → `GetDescriptions` |
| `CashupController` | `GET api/cashup/denominators` → `GetDenominators`<br>`GET api/cashup/cashup-init` → `GetCashupInit`<br>`POST api/cashup/issue-float` → `IssueFloat`<br>`POST api/cashup/finalise` → `FinaliseCashup` |
| `CategoriesController` | `GET api/categories/main` → `GetMainCategories`<br>`GET api/categories/main/by-description` → `GetMainCategoriesByDescription`<br>`GET api/categories/sub` → `GetSubCategories`<br>`GET api/categories/last` → `GetLastCategories`<br>`GET api/categories/fourth` → `GetFourthCategories` |
| `CompanyDetailController` | `GET api/companydetail` → `GetCompanyDetail` |
| `CompanyParametersController` | `GET api/companyparameters/loadOld` → `LoadOld`<br>`GET api/companyparameters/load` → `Load`<br>`PUT api/companyparameters/update` → `UpdateParameters`<br>`PUT api/companyparameters/updatedenom` → `UpdateDenominatior`<br>`PUT api/companyparameters/updateparm2` → `UpdateParameters2`<br>`GET api/companyparameters/load-full` → `LoadFull`<br>`GET api/companyparameters/logo` → `GetLogo`<br>`GET api/companyparameters/ledger-description/{number}` → `GetLedgerDescription`<br>`GET api/companyparameters/customer-description/{code}` → `GetCustomerDescription`<br>`GET api/companyparameters/laybye` → `GetLaybye`<br>`POST api/companyparameters/backup` → `UpdateBackup`<br>`POST api/companyparameters/company-logo` → `SaveCompanyLogo`<br>`POST api/companyparameters/save-ai-settings` → `SaveAiSettings`<br>`GET api/companyparameters/ai-settings` → `GetAiSettings` |
| `CustomerCategoriesController` | `GET api/customer-categories` → `GetAll`<br>`POST api/customer-categories` → `Create`<br>`PUT api/customer-categories/{id:int}` → `Update`<br>`DELETE api/customer-categories/{id:int}` → `Delete` |
| `CustomerDetailsController` | `GET api/customer-details/list` → `GetCustomers`<br>`GET api/customer-details/details` → `GetCustomerDetails`<br>`GET api/customer-details/categories` → `GetCategories`<br>`POST api/customer-details/create` → `CreateCustomer`<br>`PUT api/customer-details/update` → `UpdateCustomer`<br>`DELETE api/customer-details/delete` → `DeleteCustomer` |
| `CustomerPricingController` | `GET api/customerpricing/items` → `GetCustomerPriceItems`<br>`GET api/customerpricing/item-details/{itemCode}` → `GetItemDetails`<br>`POST api/customerpricing/add-line` → `AddLine`<br>`PUT api/customerpricing/update-line` → `UpdateLine`<br>`DELETE api/customerpricing/delete-line` → `DeleteLine`<br>`POST api/customerpricing/bulk-update` → `BulkUpdate` |
| `CustomersController` | `GET api/customers/details` → `GetCustomerDetails`<br>`GET api/customers` → `GetCustomers`<br>`GET api/customers/balances` → `GetCustomerBalances` |
| `DashboardController` | `GET api/dashboard/periods` → `GetPeriods`<br>`GET api/dashboard/sales-performance` → `GetSalesPerformance`<br>`GET api/dashboard/kpis` → `GetKpis`<br>`GET api/dashboard/top-performing-stores` → `GetTopPerformingStores`<br>`GET api/dashboard/regional-performance` → `GetRegionalPerformance` |
| `DashboardManagementController` | `GET api/dashboard-management/lookups` → `GetLookups`<br>`GET api/dashboard-management/configuration` → `GetConfiguration`<br>`PUT api/dashboard-management/configuration` → `SaveConfiguration`<br>`GET api/dashboard-management/my-configuration` → `GetMyConfiguration`<br>`GET api/dashboard-management/audit` → `GetAudit` |
| `DataTransferController` | `GET api/data-transfer/stores` → `GetStores`<br>`GET api/data-transfer/export/{type}` → `Export`<br>`POST api/data-transfer/import/{type}` → `Import` |
| `DocumentLinksController` | `GET api/[controller]/quotations` → `GetQuotations`<br>`GET api/[controller]/invoices` → `GetInvoices`<br>`GET api/[controller]/{documentNumber}/lines` → `GetDocumentLines` |
| `DocumentNumberController` | `GET api/documents/next-number` → `GetNextDocumentNumber` |
| `EmployeeController` | `GET api/employee/me` → `GetMyEmployeeProfile`<br>`GET api/employee/available-users` → `GetAvailableUsers`<br>`PUT api/employee/{employeeId:long}/user-assignment` → `AssignUser`<br>`DELETE api/employee/{employeeId:long}/user-assignment` → `UnassignUser` |
| `EmployeeSelfServiceController` | `GET api/employee-self-service/requests` → `GetMyRequests`<br>`POST api/employee-self-service/details` → `SubmitEmployeeDetails` |
| `ExpenseClaimsController` | `GET api/employee-self-service/expenses/requests` → `GetMyClaims`<br>`POST api/employee-self-service/expenses` → `Submit` |
| `FinancialStatementsController` | `GET api/financialstatements/periods` → `GetPeriods`<br>`GET api/financialstatements/report` → `GetReport` |
| `GeneralLedgerController` | `GET api/generalledger/activity` → `GetActivity`<br>`GET api/generalledger/accounts` → `GetAccounts`<br>`GET api/generalledger/trial-balance` → `GetTrialBalance` |
| `GlobalStockQtyController` | `GET api/items/global-stock-qty/{itemCode}` → `GetGlobalStockQty` |
| `GroupsController` | `GET api/groups` → `GetByStore` |
| `HrEmployeesController` | `GET api/hr/dashboard` → `Dashboard`<br>`GET api/hr/employees` → `Employees`<br>`GET api/hr/employees/{id:long}` → `Employee`<br>`POST api/hr/employees` → `CreateEmployee`<br>`PUT api/hr/employees/{id:long}` → `UpdateEmployee`<br>`GET api/hr/departments` → `Departments`<br>`POST api/hr/departments` → `CreateDepartment`<br>`GET api/hr/positions` → `Positions`<br>`POST api/hr/positions` → `CreatePosition`<br>`GET api/hr/employees/{employeeId:long}/documents` → `EmployeeDocuments`<br>`GET api/hr/documents` → `GetDocuments`<br>`POST api/hr/employees/{employeeId:long}/documents` → `UploadEmployeeDocument`<br>`GET api/hr/documents/{documentId:long}/download` → `DownloadEmployeeDocument`<br>`POST api/hr/documents/{documentId:long}/archive` → `ArchiveEmployeeDocument` |
| `IbtController` | `GET api/ibt/stores` → `GetUserStores`<br>`GET api/ibt/item-details` → `GetItemDetails`<br>`GET api/ibt/pending-lines` → `GetPendingLines`<br>`POST api/ibt/pending-lines` → `SavePendingLines`<br>`POST api/ibt/pending-lines/line` → `SavePendingLine`<br>`DELETE api/ibt/pending-lines/{id:long}` → `DeletePendingLine`<br>`POST api/ibt/post-batch` → `PostIbtBatch` |
| `InventoryCategorySubController` | `GET api/inventory-category-sub/load` → `Load`<br>`POST api/inventory-category-sub/add` → `Add`<br>`DELETE api/inventory-category-sub/delete/{id:int}` → `Delete`<br>`GET api/inventory-category-sub/third/load` → `LoadThirdCategories`<br>`POST api/inventory-category-sub/third/add` → `AddThirdCategory`<br>`DELETE api/inventory-category-sub/third/delete/{id:int}` → `DeleteThirdCategory`<br>`GET api/inventory-category-sub/fourth/load` → `LoadFourthCategories`<br>`POST api/inventory-category-sub/fourth/add` → `AddFourthCategory`<br>`DELETE api/inventory-category-sub/fourth/delete/{id:int}` → `DeleteFourthCategory` |
| `ItemSalesDetailsController` | `POST api/items/sales-details` → `GetItemSalesDetails` |
| `ItemsController` | `GET api/[controller]/pricing` → `GetItemPricing`<br>`PUT api/[controller]/vat` → `UpdateItemVat`<br>`GET api/[controller]/price-lists` → `GetItemPriceLists`<br>`PUT api/[controller]/price-lists` → `UpdateItemPriceList`<br>`GET api/[controller]/lookup` → `GetItems` |
| `JobCardsController` | `GET api/job-cards/settings/ledger-accounts` → `GetLabourLedgerAccounts`<br>`GET api/job-cards/settings` → `GetJobCardSettings`<br>`PUT api/job-cards/settings` → `SaveJobCardSettings`<br>`GET api/job-cards/lookups` → `GetLookups`<br>`POST api/job-cards` → `Create`<br>`POST api/job-cards/{id:long}/start` → `Start`<br>`POST api/job-cards/{id:long}/complete` → `Complete`<br>`POST api/job-cards/{id:long}/waiting-for-parts` → `WaitingForParts`<br>`POST api/job-cards/{id:long}/labour` → `AddLabour`<br>`POST api/job-cards/{id:long}/parts` → `AddPart`<br>`PUT api/job-cards/{id:long}` → `Update`<br>`POST api/job-cards/{id:long}/invoice` → `CreatePendingInvoice`<br>`GET api/job-cards/{id:long}` → `Get`<br>`GET api/job-cards` → `List` |
| `JournalEntryController` | `GET api/journalentry/lines` → `GetLines`<br>`POST api/journalentry/line` → `SaveLine`<br>`GET api/journalentry/batch` → `GetJournalBatch`<br>`POST api/journalentry/post-batch` → `PostBatch`<br>`DELETE api/journalentry/line/{id:int}` → `DeleteLine` |
| `JournalsController` | `POST api/[controller]/stock-adjustments` → `SaveStockAdjustments`<br>`POST api/[controller]/stock-adjustments/line` → `SaveStockAdjustmentLine`<br>`DELETE api/[controller]/stock-adjustments/line/{id:long}` → `DeleteStockAdjustmentLine`<br>`POST api/[controller]/stock-adjustments/post` → `PostStockAdjustments`<br>`GET api/[controller]/stock-adjustments/pending` → `GetPendingStockAdjustments` |
| `LearningController` | `GET api/learning/categories` → `GetCategories`<br>`GET api/learning/resources` → `GetResources`<br>`GET api/learning/resources/{id:long}` → `GetResource`<br>`POST api/learning/resources/upload` → `UploadResource`<br>`GET api/learning/resources/{id:long}/download` → `DownloadResource`<br>`POST api/learning/progress` → `SaveProgress`<br>`GET api/learning/progress` → `GetProgress` |
| `LeaveRequestsController` | `GET api/employee-self-service/leave/balances` → `GetBalances`<br>`GET api/employee-self-service/leave/requests` → `GetMyLeaveRequests`<br>`POST api/employee-self-service/leave` → `Submit` |
| `LedgerAccountsController` | `GET api/ledger-accounts/lookup` → `Lookup` |
| `LedgerDetailesController` | `GET api/ledger-details/ping` → `Ping`<br>`GET api/ledger-details/list` → `GetList`<br>`GET api/ledger-details/details` → `GetDetails`<br>`GET api/ledger-details/lookups` → `GetLookups`<br>`GET api/ledger-details/stores` → `GetStores`<br>`POST api/ledger-details/create` → `Create`<br>`PUT api/ledger-details/update` → `Update`<br>`GET api/ledger-details/balances` → `GetBalances`<br>`DELETE api/ledger-details/delete` → `Delete` |
| `MultiStoreController` | `GET api/multistore/list` → `GetList`<br>`GET api/multistore/details/{code}` → `GetDetails`<br>`POST api/multistore/create` → `Create`<br>`PUT api/multistore/update/{code}` → `Update`<br>`DELETE api/multistore/delete/{code}` → `Delete` |
| `NewCompanyController` | `GET api/company/test-api` → `TestApiConnection`<br>`POST api/company/test-connection` → `TestDatabaseConnection`<br>`POST api/company/create` → `CreateCompany`<br>`GET api/company/progress/{company}` → `GetProgress`<br>`POST api/company/setup-company` → `SetupCompany` |
| `ParametersController` | `GET api/[controller]` → `GetParameters`<br>`PUT api/[controller]/use-smart-invoice` → `UpdateUseSmartInvoice` |
| `PayoutController` | `POST api/payout` → `Create` |
| `PayrollController` | `GET api/payroll/dashboard` → `Dashboard`<br>`GET api/payroll/employees` → `Employees`<br>`GET api/payroll/employee-payroll` → `EmployeePayroll`<br>`GET api/payroll/employees/{employeeId:long}/salary-history` → `SalaryHistory`<br>`POST api/payroll/employees/{employeeId:long}/salary` → `SaveSalary`<br>`GET api/payroll/components` → `Components`<br>`POST api/payroll/components` → `SaveComponent`<br>`GET api/payroll/periods` → `Periods`<br>`POST api/payroll/periods` → `CreatePeriod`<br>`GET api/payroll/statutory/configuration` → `StatutoryConfiguration`<br>`GET api/payroll/runs/{runId:long}/preview` → `PreviewRun`<br>`GET api/payroll/runs` → `Runs`<br>`POST api/payroll/runs` → `CreateRun`<br>`GET api/payroll/settings` → `GetSettings`<br>`PUT api/payroll/settings` → `SaveSettings`<br>`GET api/payroll/employees/{employeeId:long}/components` → `EmployeeComponents`<br>`POST api/payroll/employees/{employeeId:long}/components` → `SaveEmployeeComponent`<br>`DELETE api/payroll/employees/{employeeId:long}/components/{assignmentId:long}` → `DeactivateEmployeeComponent`<br>`GET api/payroll/employees/{employeeId:long}/tax-profile` → `GetEmployeeTaxProfile`<br>`PUT api/payroll/employees/{employeeId:long}/tax-profile` → `SaveEmployeeTaxProfile`<br>`GET api/payroll/employees/{employeeId:long}/ytd` → `GetEmployeeYtd`<br>`PUT api/payroll/employees/{employeeId:long}/ytd` → `SaveEmployeeYtd`<br>`POST api/payroll/runs/{runId:long}/calculate` → `CalculateAndSaveRun`<br>`GET api/payroll/runs/{runId:long}/calculation` → `GetSavedRunCalculation`<br>`POST api/payroll/runs/{runId:long}/submit` → `SubmitRunForApproval`<br>`GET api/payroll/runs/{runId:long}/bank-payments` → `GetPayrollBankPayments`<br>`POST api/payroll/runs/{runId:long}/payment-batches` → `CreatePayrollPaymentBatch`<br>`GET api/payroll/payment-batches/{batchId:long}` → `GetPayrollPaymentBatch`<br>`GET api/payroll/payment-batches/{batchId:long}/bank-file` → `DownloadPayrollBankFile`<br>`POST api/payroll/payment-batches/{batchId:long}/submit-to-bank` → `MarkPayrollBatchSubmittedToBank`<br>`POST api/payroll/payment-batches/{batchId:long}/lines/{lineId:long}/mark-paid` → `MarkPayrollPaymentPaid`<br>`POST api/payroll/runs/{runId:long}/process` → `ProcessPayrollRun`<br>`GET api/payroll/runs/{runId:long}/journal` → `GetPayrollJournal`<br>`GET api/payroll/runs/{runId:long}/audit` → `GetRunAudit`<br>`GET api/payroll/payslips` → `GetPayslips`<br>`POST api/payroll/runs/{runId:long}/payslips/generate` → `GeneratePayslips`<br>`GET api/payroll/payslips/{payslipId:long}` → `GetPayslip`<br>`GET api/payroll/tax-tables/{taxYear}` → `GetTaxTable`<br>`POST api/payroll/tax-tables/{taxYear}/copy-previous` → `CopyPreviousTaxYear`<br>`PUT api/payroll/tax-tables/{taxYear}/brackets` → `SaveTaxBrackets`<br>`GET api/payroll/tax-tables/{taxYear}/review` → `ReviewTaxYear`<br>`POST api/payroll/tax-tables/{taxYear}/activate` → `ActivateTaxYear`<br>`GET api/payroll/tax-tables/automation` → `GetTaxAutomation`<br>`PUT api/payroll/tax-tables/automation` → `SaveTaxAutomation`<br>`POST api/payroll/tax-tables/check-sars-updates` → `CheckSarsUpdates` |
| `PendingDocumentsController` | `GET api/pending-documents` → `GetPendingDocuments`<br>`GET api/pending-documents/{documentNumber}` → `GetPendingDocument` |
| `PeriodController` | `GET api/periods/current-year` → `GetCurrentYearPeriods`<br>`GET api/periods/last-year` → `GetLastYearPeriods`<br>`GET api/periods/current` → `GetCurrentPeriod` |
| `PLUController` | `GET api/[controller]/categories` → `GetCategories`<br>`GET api/[controller]/lookup` → `LookupItem`<br>`GET api/[controller]/items` → `GetItemsByCategory` |
| `PriceListController` | `GET api/price-list` → `GetAll` |
| `ProcessTransactionsController` | `POST api/transactions/invoice/post` → `PostInvoiceBatch`<br>`POST api/transactions/grn/post` → `PostGRNBatch`<br>`POST api/transactions/supplier-invoice/post` → `PostSupplierInvoiceBatch`<br>`POST api/transactions/return-debit/post` → `PostReturnDebitBatch`<br>`POST api/transactions/receipt/post` → `PostReceiptBatch`<br>`POST api/transactions/payout/post` → `PostPayoutBatch` |
| `ProcurementDashboardReportsController` | `POST api/procurement/stock-age-summary` → `GetStockAgeSummary`<br>`POST api/procurement/stock-age-details` → `GetStockAgeDetails` |
| `ProductCategoriesController` | `GET api/product-categories/main` → `GetMainCategories`<br>`GET api/product-categories/sub` → `GetSubCategories`<br>`GET api/product-categories/last` → `GetLastCategories`<br>`POST api/product-categories/main` → `CreateMainCategory`<br>`PUT api/product-categories/main/{code}` → `UpdateMainCategory`<br>`DELETE api/product-categories/main/{code}` → `DeleteMainCategory` |
| `ProductionController` | `GET api/production/initialize` → `Initialize`<br>`GET api/production/products` → `GetFinishedProducts`<br>`GET api/production/boms` → `GetFinishedProductBoms`<br>`GET api/production` → `List`<br>`GET api/production/{id:long}` → `Get`<br>`POST api/production` → `Create`<br>`PUT api/production/{id:long}` → `Update`<br>`POST api/production/{id:long}/boms` → `AddBom`<br>`DELETE api/production/{id:long}/boms/{productionBomId:long}` → `RemoveBom`<br>`POST api/production/{id:long}/release` → `Release`<br>`POST api/production/{id:long}/manufacture` → `Manufacture`<br>`POST api/production/{id:long}/complete` → `Complete`<br>`POST api/production/{id:long}/cancel` → `Cancel`<br>`GET api/production/overdue` → `Overdue` |
| `ProductLinkingController` | `POST api/productlinking/linkstore-list` → `CashierList`<br>`POST api/productlinking/store-item-save` → `SaveStores` |
| `ProductsController` | `GET api/products` → `GetProducts`<br>`GET api/products/price-list` → `GetPriceLists`<br>`GET api/products/{itemCode}` → `GetProduct`<br>`POST api/products/save` → `SaveProduct` |
| `ProfileController` | `GET api/profile/me` → `GetProfile`<br>`PUT api/profile/me` → `UpdateProfile`<br>`PUT api/profile/preferences` → `UpdatePreferences` |
| `PurchaseController` | `POST api/purchases/save` → `Save`<br>`GET api/purchases/pending` → `GetPendingSupplierDocuments`<br>`GET api/purchases/pending/{documentNumber}` → `GetPendingSupplierDocument` |
| `RecallTransactionController` | `GET api/[controller]/{documentNumber}` → `Recall`<br>`GET api/[controller]/print/{documentNumber}` → `GetDocumentForReprint` |
| `ReferralController` | `GET api/items/recommendations/{mainItemCode}` → `GetRecommendations`<br>`POST api/items/save-recommendations` → `SaveRecommendations` |
| `ReportsCatalogController` | `GET api/reports/catalog` → `GetCatalog` |
| `SalesDocumentPdfController` | `GET api/reports/sales-document-pdf` → `GetSalesDocumentPdf` |
| `SalesDocumentsController` | `GET api/sales-documents/original-invoice/{documentNumber}` → `GetOriginalInvoice`<br>`GET api/sales-documents/print/{documentNumber}` → `GetDocumentForPrint`<br>`POST api/sales-documents/save` → `Save` |
| `SalesmanController` | `GET api/salesman` → `GetAll` |
| `SalesRepDetailsController` | `GET api/sales-reps/list` → `List`<br>`GET api/sales-reps/{id:int}` → `GetById`<br>`GET api/sales-reps/navigate/{direction}/{id:int?}` → `Navigate`<br>`POST api/sales-reps/save` → `Save`<br>`POST api/sales-reps/delete/{id:int}` → `Delete` |
| `SalesRepsController` | `GET api/sales-reps` → `GetSalesReps` |
| `SaveSaleController` | `POST api/savesale/save` → `SaveSale`<br>`GET api/savesale/list` → `GetSavedSales`<br>`GET api/savesale/{id:long}` → `GetSavedSale`<br>`DELETE api/savesale/{id:long}` → `DeleteSavedSale`<br>`POST api/savesale/{id:long}/complete` → `CompleteSavedSale` |
| `ServiceBookingAvailabilityController` | `GET api/service-booking-availability/technicians` → `GetAvailableTechnicians`<br>`GET api/service-booking-availability/check` → `CheckTechnicianAvailability` |
| `ServiceBookingController` | `GET api/service-bookings` → `GetAll`<br>`GET api/service-bookings/{id:long}` → `GetById`<br>`POST api/service-bookings` → `Create`<br>`PUT api/service-bookings/{id:long}` → `Update`<br>`PATCH api/service-bookings/{id:long}/status` → `UpdateStatus`<br>`DELETE api/service-bookings/{id:long}` → `Delete` |
| `ServiceBookingLookupsController` | `GET api/service-booking-lookups/customers` → `GetCustomers`<br>`GET api/service-booking-lookups/technicians` → `GetTechnicians` |
| `ServiceTypesController` | `GET api/service-types` → `GetAll`<br>`GET api/service-types/{id:int}` → `GetById`<br>`POST api/service-types` → `Create`<br>`PUT api/service-types/{id:int}` → `Update`<br>`DELETE api/service-types/{id:int}` → `Deactivate` |
| `SetupController` | `POST api/setup/update-version` → `UpdateSystemVersion`<br>`POST api/setup/run` → `RunSetup`<br>`GET api/setup/progress` → `GetProgress` |
| `SmartcallController` | `GET api/smartcall/networks` → `GetNetworks`<br>`GET api/smartcall/products/{productId}` → `GetProducts`<br>`GET api/smartcall/balance` → `GetBalance`<br>`GET api/smartcall/registered` → `CheckRegistration`<br>`POST api/smartcall/recharge` → `Recharge`<br>`GET api/smartcall/transaction/{clientReference}` → `QueryTransaction`<br>`GET api/smartcall/health` → `GetNetworkHealth`<br>`GET api/smartcall/networks/{networkId}` → `GetNetworkProducts` |
| `StoresController` | `GET api/stores` → `GetAll` |
| `StoreTargetsController` | `GET api/storetargets` → `GetStoreTargets`<br>`POST api/storetargets/save` → `SaveStoreTargets` |
| `SupplierCategoryController` | `GET api/supplier-categories` → `GetAll`<br>`POST api/supplier-categories` → `Create`<br>`PUT api/supplier-categories/{id:int}` → `Update`<br>`DELETE api/supplier-categories/{id:int}` → `Delete` |
| `SupplierDocumentLinksController` | `GET api/supplierdocumentlinks/documents` → `GetDocuments`<br>`GET api/supplierdocumentlinks/{documentNumber}/lines` → `GetDocumentLines`<br>`POST api/supplierdocumentlinks/purchase-order/complete` → `CompletePurchaseOrder` |
| `SuppliersController` | `GET api/suppliers` → `GetSuppliers`<br>`GET api/suppliers/balances` → `GetSupplierBalances` |
| `SuppliersDetailsController` | `GET api/suppliers-details` → `GetSuppliers`<br>`GET api/suppliers-details/list` → `GetSuppliers`<br>`GET api/suppliers-details/details` → `GetSupplierDetails`<br>`GET api/suppliers-details/categories` → `GetCategories`<br>`POST api/suppliers-details/create` → `CreateSupplier`<br>`PUT api/suppliers-details/update` → `UpdateSupplier`<br>`DELETE api/suppliers-details/delete` → `DeleteSupplier` |
| `TransactionListController` | `GET api/[controller]` → `GetTransactions`<br>`GET api/[controller]/quotations` → `GetQuotations`<br>`GET api/[controller]/quotation/{documentNumber}` → `GetQuotation`<br>`POST api/[controller]/quotation/{documentNumber}/mark-used` → `MarkQuotationAsUsed` |
| `TravelRequestsController` | `GET api/employee-self-service/travel/requests` → `GetMyRequests`<br>`POST api/employee-self-service/travel` → `Submit` |
| `UserAccountController` | `GET api/useraccounts/groups` → `GetGroups`<br>`GET api/useraccounts/next-code` → `GetNextCode`<br>`GET api/useraccounts/first` → `GetFirstUser`<br>`GET api/useraccounts/last` → `GetLastUser`<br>`GET api/useraccounts/previous/{currentCode}` → `GetPreviousUser`<br>`GET api/useraccounts/next/{currentCode}` → `GetNextUser`<br>`GET api/useraccounts/{code}` → `GetUser`<br>`GET api/useraccounts/list` → `GetUsers`<br>`POST api/useraccounts/save` → `SaveUser`<br>`DELETE api/useraccounts/{code}` → `DeleteUser` |
| `UserGroupController` | `GET api/usergroups/list` → `GetUserGroups`<br>`GET api/usergroups/{id:int}` → `GetUserGroup`<br>`GET api/usergroups/first` → `GetFirstUserGroup`<br>`GET api/usergroups/last` → `GetLastUserGroup`<br>`GET api/usergroups/previous/{id:int}` → `GetPreviousUserGroup`<br>`GET api/usergroups/next/{id:int}` → `GetNextUserGroup`<br>`POST api/usergroups/create` → `CreateUserGroup`<br>`POST api/usergroups/update` → `UpdateUserGroup`<br>`POST api/usergroups/delete` → `DeleteUserGroup`<br>`GET api/usergroups/user-groups` → `GetUserGroupsForLookup` |
| `VatController` | `GET api/vat` → `GetAll` |
| `YearEndController` | `GET api/year-end/year-period` → `GetYearPeriod`<br>`GET api/year-end/preview` → `Preview`<br>`POST api/year-end/run` → `RunYearEnd` |

### Authentication, authorization and permissions

- `Controllers/AuthController.cs`: password-only login scans `tblusers` in the selected company DB, decrypts each stored password via `LegacyPasswordDecryptor.Verify`, rejects duplicate active password matches, loads group permission columns and returns a JWT plus a permissions dictionary.
- `GenerateJwtToken` includes subject, username, groupId, admin and explorer claims. It does not include a company/tenant claim. Expiry uses `Jwt:ExpiryMinutes` with an 8-hour fallback. No refresh-token implementation was found in the inspected API source.
- `Program.cs` requires Jwt Key/Issuer/Audience at startup; enforces HS256-compatible symmetric key material of at least 32 UTF-8 bytes, issuer/audience/signature/lifetime validation, 30-second clock skew.
- Declarative authorization is uneven: 77/87 controller files have `[Authorize]`; no fallback policy is configured and controller-level role/policy attributes were not found in the broad scan. The login response includes DB permission values, but browser-side checks do not constitute server authorization. Review each write endpoint for explicit permission enforcement.
- `AuthController.ManagerAuthorise` is an unauthenticated password-only manager approval route by design; it validates a permission name against a fixed allow-list and verifies a manager password. Rate limiting, lockout/throttling, audit attribution and binding the approval to an authenticated cashier action should be confirmed.
- `AuthController.TestCompanyConnection` is also callable without a JWT and reveals whether a requested schema is reachable (without returning credentials). Consider abuse controls and tenant authorization.

### Company selection and database isolation

- **Confirmed:** company selection is taken from request header `X-Company`; many controllers create a connection from `ConnectionStrings:DefaultConnection` and replace `Database` with the header value. Several helpers enforce the identifier pattern, but this is syntax validation, not an authorization decision.
- **Confirmed:** `AuthController.GenerateJwtToken` does not bind token to the selected company. There is no observed company membership claim/check at the common middleware boundary. The DB account’s schema grants may provide an additional boundary, but were not inspected through a live DB.
- **Confirmed:** `DataProcessingCentreService` selects the central registry schema `dataprocessingcentre`, reads enabled companies from `tblcompanies`, and decrypts each stored company DB password through the same legacy key.
- **Potential risk:** because numerous controllers independently parse the header and construct connections, differences in validation, fallback, and permission checks can produce cross-company access. Centralize a validated company context and authorize the user/company relationship before any DB call.

### Database access, errors, migrations and logging

- API access is predominantly direct ADO.NET/MySqlConnector SQL in controllers; EF Core/Pomelo is used by the transaction-processing factory; EF6 and MySql.Data are also package dependencies. Transactions are used in many financial posting operations, but consistency across all multi-step writes requires method-level review.
- `DatabaseMigrationService` discovers `IDatabaseMigration` implementations by reflection, sorts by string version, uses a MySQL advisory lock and an in-process company cache, stores checksums in `tblschema_migrations`, and applies pending migrations. A checksum mismatch logs a warning and continues rather than failing closed. The in-process cache means newly introduced migrations are not rechecked for that database until process restart.
- **Critical operational risk:** `Program.cs` executes this service from authenticated request middleware. The service may create/alter schema and apply migrations during normal API use. Move schema changes to controlled deployment/maintenance operations after an explicit rollout plan.
- Migration filenames include duplicate “CreateServiceJobCards” naming for V052/V053 and gaps in numbered filenames. Version order is driven by each migration’s `Version`; verify the intended history and idempotency before relying on filenames.
- Some catch paths log full database exception details; user-facing error detail is inconsistent. Review for accidental schema/query disclosure and ensure no connection strings or secret-bearing objects are logged. Do not log raw request bodies for auth/financial endpoints.

### SQL injection and input handling

Most inspected MySqlConnector calls use parameters for values. The codebase is large, has hundreds of raw SQL calls, and the API build reports EF1002 warnings for interpolated SQL APIs. Treat these as review leads, not proof of exploitable injection: many dynamic identifiers may be allow-listed. Prioritize interpolated `ExecuteSqlRaw`, `FromSqlRaw`, and `CommandText` construction in controllers such as `CompanyParametersController` and any user-supplied table/column/order fragments. Bind values as parameters and strictly allow-list SQL identifiers.

### API documentation

Swagger generation and a Bearer scheme are configured in `Program.cs`, and Swagger UI is enabled only when the API environment is Development. This is a useful local contract; no generated OpenAPI artifact or evidence of endpoint-level examples/versioning was found in the inspected project configuration. Swagger does not itself enforce auth.

## 4. LegendSystems.Web assessment

- The Web project is a static-file host; the application UI is under `wwwroot` with 141 HTML, 64 JavaScript and 30 CSS files. `wwwroot/js/api-config.js` centralizes the default API URL, override storage key, API URL construction and shared header helper.
- Shared helper reads the bearer token and selected company DB and creates request headers. The previously approved profile correction is present in `wwwroot/index.html`; the profile request now uses `window.getApiHeaders()`.
- Static inventory found about 180 `fetch` call sites in 113 files. Four fetch-containing files do not use the recognized shared helper: `wwwroot/create_company.html`, `wwwroot/login.html`, `wwwroot/printinvoice.html`, and `wwwroot/setup_interview.html`. Login and provisioning have unauthenticated stages that may be intentional; they duplicate URL/header/error logic and should be checked individually. Report viewer pages use a separate header bridge.
- Company provisioning currently collects DB connection details in browser UI and passes setup data through sessionStorage between pages. These are user-entered runtime values, not hard-coded secrets, but browser storage remains readable to injected script and should be minimized; provisioning should be constrained to an authorized administrative flow.
- Token storage is browser-readable JavaScript storage (local/session storage), so an XSS in any page can steal a token. Use a same-origin backend-for-frontend/HttpOnly cookie architecture if feasible, and enforce CSP, output encoding and safe DOM insertion.
- Navigation and page composition use multiple HTML pages, shared styles/scripts and iframe/popup integrations. Duplicate request wrappers, inline scripts and inconsistent error rendering add maintenance cost. Responsive behavior was inspected statically only; no viewport/browser run was performed.
- Reporting is exposed through DevExpress viewer/designer assets under `wwwroot/lib` and API-hosted DevExpress middleware/providers. Web helper code contains a separate report API header bridge; ensure auth/tenant context survives iframe and Electron origins.

## 5. LegendSystems.POS assessment

- Login at `wwwroot/js/login.js` sends selected company DB in `X-Company`, receives JWT/user/permissions, stores token/user/permissions in sessionStorage and remembers username plus company in localStorage.
- Main POS request helper in `wwwroot/js/pos.js:getAuthHeaders` attaches bearer token and company DB; token lookup checks multiple legacy storage keys. Several subsidiary pages implement their own request helpers. Static scan found fetch calls in 17 files; 12 do not call the recognized main helper, including customer/item/sales-rep lists, transaction/quotation/supplier listings, ledger/price check, cashup float, till settings and account/payment screens. Several do add the expected headers, but duplicated implementations create drift risk. Login and connection-test requests are deliberately unauthenticated.
- Sales and tender are primarily implemented in `js/pos.js` and `js/tender-sale.js`; negative quantity/credit-note flow is represented as a negative sale and does not collect payment. Save-sale and sales-document endpoints send data to API; validate server-side stock, tax, discount, tender and permission rules because client checks are bypassable.
- Return/refund, cashup, float, payout, quotation and transaction listing flows are spread across separate scripts/HTML pages. Receipt printing is handled by Electron’s print window path in `wwwroot/Desktop/Electron/main.js` and browser print behavior. Verify printer failures and idempotency at the API boundary.
- `SettingsService/settings-storage.js` uses IndexedDB for terminal settings. No service worker, IndexedDB sales queue, or durable offline transaction/replay queue was identified. The inspected flows are online API-dependent; network-loss behavior should clearly stop/retain the sale and avoid duplicate submissions after retry.
- **Confirmed security risk:** JWT is available to JavaScript and several pages search localStorage/sessionStorage for tokens, exposing it to XSS. No long-lived server signing/encryption key or DB password was found in POS source/config candidates inspected. API URL and tenant DB name are client-visible by design.
- Till settings’ connection test sends a company name without a bearer token; that API method is also unauthenticated. This is an availability/tenant-enumeration concern, not exposure of DB credentials.

## 6. LegendSystems.Reports.Design and reporting

- The report designer project targets .NET Framework 4.6.2 and references DevExpress 22.1.15.0 assemblies. It includes the `UsersReport` class and a REPX layout in `Reports/OUTPUT`.
- API runtime report layouts are under `LegendSystems.API/ReportsFiles/Layouts`; the API embeds the UsersReport layout and also maintains filesystem layouts. The Web client uses the DevExpress reporting/viewer assets under `wwwroot/lib`.
- `FileReportStorageWebExtension` stores layouts under API content root `ReportsFiles/Layouts`, restricts names by regex and avoids path traversal. It allows every authenticated ERP user to create/edit reports (explicit class comment); there is no company/user partition and no per-report authorization.
- `CombinedReportProvider` routes customer-analysis reports, print documents and general ERP reports. Verify each provider validates its report identifiers and uses the caller’s company context; report parameters/data connections can expose data if user-supplied report layouts or arbitrary query sources are permitted.
- Local `LegendSystems.Reports.Design/app.config` was not read. The safe `app.config.example` is committed candidate; build succeeded. No live designer was launched.

## 7. Database architecture

No database was contacted, so this section describes source-defined structures and access only.

- **Central registry:** `DataProcessingCentreService.DatabaseName` is `dataprocessingcentre`. It reads `tblcompanies` (company name, host, DB name, username, encrypted password, port and metadata). This is the directory for background multi-company processing, not an independently configured central authentication DB.
- **User authentication:** login reads `tblusers` and `tblusergroups` in the company selected by `X-Company`; no separate auth database was observed.
- **Company databases:** shared connection server/user/password come from API configuration; per-request header replaces only the schema. Additional processing jobs may use per-company host/user/password decrypted from the central registry.
- **Key relationships visible in migrations:** users and permission groups; HR employees/users via HR_ID; payroll runs, employees, components, payslips and tax tables/brackets; approvals/steps/history and employee/leave/expense/travel attachments; service bookings/customers/technicians/types; job cards/labor/parts/history; BOM headers/lines; saved sales/lines; production header/BOM/lines/notifications. Exact legacy operational relationships are partly defined outside these migrations and require schema documentation or a safe schema-only export.
- Migration classes implement `IDatabaseMigration`, are dynamically discovered, and are recorded in `tblschema_migrations` with checksums. No EF-generated migration set was found as the primary schema mechanism.
- Financial posting methods often use MySQL transactions. Transaction boundaries and failure recovery vary by module and need a focused accounting consistency review.

## 8. Build and dependency status

### Builds run on this branch

| Project | Result | Warnings | Errors |
|---|---:|---:|---:|
| LegendSystems.API | Succeeded | 1,584 | 0 |
| LegendSystems.Web | Succeeded | 0 | 0 |
| LegendSystems.POS | Succeeded | 0 | 0 |
| LegendSystems.Reports.Design | Succeeded | 0 | 0 |

API warning codes in captured build output:

| Warning code | Count |
|---|---:|
| CA1416 | 282 |
| CS0162 | 2 |
| CS0168 | 4 |
| CS0219 | 22 |
| CS8321 | 6 |
| CS8600 | 6 |
| CS8601 | 6 |
| CS8602 | 2 |
| CS8603 | 4 |
| CS8618 | 764 |
| CS8629 | 2 |
| CS8981 | 4 |
| EF1002 | 480 |

The high-frequency groups are nullable initialization (CS8618) and EF1002 raw SQL/interpolation analyzer reports; CA1416 flags platform-specific API use. The repository currently has a single initial commit after history cleanup, so a reliable pre-Phase-1 build baseline is unavailable. No warning category is clearly attributable solely to the configuration externalization from this snapshot; proving introduction/removal requires comparing with a preserved pre-Phase-1 source tree and same SDK/package restore. Do not mass-fix warnings during this audit.

### Dependency scan limits

- Package versions are recorded above from project manifests and lock files.
- `dotnet list package --vulnerable --include-transitive` could not contact `https://api.nuget.org/v3/index.json`; therefore no authoritative current vulnerability result is available.
- npm lock files are present. A live npm advisory audit was not completed; package age/support and vulnerability status remain unverified. No mass upgrade was attempted.
- Build results use existing restored packages (`--no-restore`) and prove compilation for current local assets, not clean-machine restore, publish, runtime startup, Windows installer packaging, or API/database integration.

## 9. Security, performance and maintainability findings by severity

### Critical / High — confirmed

| Severity | Finding | Evidence |
|---|---|---|
| Critical | Tenant boundary is not bound to token; client-controlled `X-Company` selects schema. | `AuthController.Login/GenerateJwtToken`; `Program.cs` migration middleware; controller connection helpers |
| High | Reversible legacy password storage and fixed-IV AES-CBC. | `Services/LegacyPasswordDecryptor.cs:Decrypt/Verify`; `AuthController.Login` |
| High | Schema migrations apply during authenticated request handling and checksum mismatch only warns/continues. | `Program.cs`; `Database/DatabaseMigrationService.cs:RunMigrationsAsync/ExecutePendingMigrationsAsync` |
| High | Client-side permissions/token storage can be bypassed/read via XSS; verify server-side authorization at every sensitive action. | `wwwroot/js/api-config.js`, POS `js/pos.js`, broad controller attribute scan |
| High | Shared editable report storage is not company/user-scoped. | `Reports/FileReportStorageWebExtension.cs:SetData/SetNewData` |
| High | Broad raw SQL surface with many EF1002 warnings; injection not proven from analyzer count alone. | Controller SQL construction; prioritize `CompanyParametersController` dynamic SQL |

### Medium — confirmed or strongly evidenced

| Severity | Finding | Evidence |
|---|---|---|
| Medium | 10 controller files lack controller-level `[Authorize]`; no fallback policy. Their routes need endpoint-by-endpoint justification. | API controller attribute scan; `Program.cs:AddAuthorization` |
| Medium | Web/POS duplicate API URL/header/error wrappers. | Web four bypass files; POS 12 separate fetch files |
| Medium | POS has no durable offline transaction queue identified. | `SettingsService/settings-storage.js` stores settings only |
| Medium | API combines EF6, EF Core/Pomelo, MySql.Data and MySqlConnector. | `LegendSystems.API.csproj` |
| Medium | .NET Framework 4.6.2 and DevExpress 22.1 designer stack is old and may constrain deployment/security updates. | Reports.Design project and references; support status not verified |
| Medium | API error responses/logging are inconsistent; some import paths return exception details. | `Controllers/DataTransferController.cs:Import` and other catch handlers |

### Potential risks requiring runtime or focused review

- DevExpress reporting endpoints may not share MVC authorization metadata; verify actual auth middleware behavior and enforce user/company permissions.
- SQL injection depends on whether interpolated fragments are strictly allow-listed; inspect all analyzer call sites before classification.
- Company DB separation partly depends on MySQL grants and company membership data; neither was verified against live configuration/database.
- CORS origins, Electron origin handling and credential policy require deployment-specific validation.
- Receipt printing, transaction retry/idempotency, upload validation, and responsive screen behavior were not exercised in browser/device tests.
- NuGet/npm vulnerability and support status could not be resolved offline.

## 10. Recommended improvement roadmap

1. **Close tenant isolation:** introduce validated server-side company context; authorize company membership; bind the selected company to a JWT claim or server session and reject mismatches; test every endpoint’s database selection.
2. **Make authorization explicit:** set a global fallback authorization policy; annotate public auth/health routes intentionally; implement server-side permission policies for financial, HR, company setup and report editing endpoints.
3. **Remove request-time schema mutation:** run migrations as an explicit deployment/maintenance command with backup, dry-run/approval, per-company status and fail-closed checksum drift handling.
4. **Modernize credentials:** plan migration from reversible passwords to a salted adaptive password hash with staged legacy verification; preserve encryption key until encrypted DB fields have a documented re-encryption plan.
5. **Harden data access:** inventory/triage all EF1002 and interpolated SQL sites; parameterize values and allow-list identifiers; standardize transactions and consistent error responses.
6. **Secure reporting and uploads:** scope reports to company/user roles, restrict data sources/parameters, verify DevExpress endpoint auth; apply file type/content/size/path controls and private download authorization.
7. **Reduce browser credential exposure:** consolidate API clients, minimize storage of JWTs and company credentials, apply CSP and strict DOM handling, verify postMessage origin/source and Electron security settings.
8. **Improve resilience:** document online-only POS behavior; add safe idempotency keys and retry rules before introducing offline queueing; test receipt/printer failures and duplicate submission handling.
9. **Dependency and delivery baseline:** restore from clean CI, run NuGet/npm vulnerability/deprecation scans online, verify vendor support, align supported runtime targets and add reproducible build/publish checks.
10. **Document schema and operations:** maintain company/central DB diagrams, migration inventory, permissions matrix, restore/runbook and per-app deployment configuration.

### Secret scan notes

A pattern scan of tracked source/configuration candidates (excluding local configuration, build output, package caches and backups) produced five keyword matches. Manual review confirmed these were password-toggle UI labels or DevExpress reporting metadata, not credential assignments. No secret values were printed. Local ignored settings were not inspected.

## 11. Audit limitations

This is a static code and local build audit. It does not establish production CORS behavior, database grants, live schema, authentication end-to-end, runtime endpoint reachability, browser console/network behavior, visual responsiveness, report execution against real data, or current package advisories. No production database or migration was accessed. No source, configuration, database or application behavior was modified; only this report was created.
