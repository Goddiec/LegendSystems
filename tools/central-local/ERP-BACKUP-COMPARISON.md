# ERP restoration from the supplied backups

## Read-only comparison

The comparison covered source C#, project files, HTML, JavaScript, CSS and report
layouts. It ignored build output, dependencies, machine configuration and
credentials. Line endings were normalized for equality checks. Counts describe
the isolated checkout before the changes in this pass.

| Archive | Compared | Identical | Different | Missing |
| --- | ---: | ---: | ---: | ---: |
| LegendSystems.Web.zip | 237 | 222 | 15 | 0 |
| LegendSystems.API.zip | 202 | 186 | 16 | 0 |

The changed Web baseline files centered on startup, authentication, Electron
and inventory lookup callers. Customer, supplier and ledger pages were already
present with their original request paths. They opened in the shell and then
received denials from the company-scoped API guard. Their legacy API controllers
also built connections from DefaultConnection instead of using the registered
company credentials. Customer and supplier detail pages sent ID-only requests,
which did not establish a store authorization boundary. General ledger pages
sent an empty store filter for All Stores.

The integrated pages now use the shared company request helper. Read actions
use the approved registry connection for a validated company session. Existing
calculations and legacy behavior are retained. Scoped ID lookups bind the
store in the SQL query. An omitted store filter in the ledger or financial
statement data endpoints applies the mapped user's assigned stores before
pagination and totals. The financial statement query now projects its category
through an aggregate within the existing category group. This preserves the
result while satisfying MySQL strict grouping.

## Endpoint coverage

Every row below describes company-scoped access. Operational write routes remain
blocked. Tested means controller execution against disposable MySQL fixtures,
with the company and store guard in the request path.

| Module | Endpoint | ERP permission | Store handling | Verification |
| --- | --- | --- | --- | --- |
| Customers | GET /api/customer-details/list | ERPEditCustomer | Assigned store required | Disposable MySQL list returned only the assigned store |
| Customers | GET /api/customer-details/details, /categories, /api/customers, /details, /balances | ERPEditCustomer | List, ID, detail and balance reads require an assigned store. Categories are company-level | Guard checks passed. Live acceptance outstanding |
| Suppliers | GET /api/suppliers-details/list | ERPEditSupplier | Assigned store required | Disposable MySQL list returned only the assigned store |
| Suppliers | GET /api/suppliers-details/details, /categories, /api/suppliers, /balances | ERPEditSupplier | List, ID, detail and balance reads require an assigned store. Categories are company-level | Guard checks passed. Live acceptance outstanding |
| Lookups | GET /api/price-list, /api/salesman, /api/vat, /api/periods/current-year | Corresponding inventory, customer, supplier or ledger maintenance permission | Company-level | VAT fixture passed. Other live lookups outstanding |
| Ledger maintenance | GET /api/ledger-details/list, /details, /balances, /lookups, /ping | ERPEditGL | List, ID, detail and balance reads require an assigned store. Lookups are company-level | List fixture and missing-store rejection passed |
| General ledger | GET /api/generalledger/accounts, /activity, /trial-balance | ERPEditGL | Explicit store must be assigned. Omitted filter uses only assigned stores | Disposable MySQL reads passed |
| Financial statements | GET /api/financialstatements/periods, /report | ERPEnableDisableCust, the permission on the original Financial Statements menu | Periods are company-level. Statement data filters assigned stores before aggregation | Disposable report data test. Live statement layout and printing outstanding |
| Inventory | Existing scoped reads in CENTRAL-ERP-INTEGRATION-STATUS.md | ERPEditItem | Assigned stores for store-specific reads | Disposable product, lookup and categories tests |
| Sales, purchases, stock movements, cashbook, banking, KPI data, configuration writes, report viewer and printing | Existing backup functionality | Individual route review pending | Review pending | Pending |

## Changed files in this pass

- CompanyScopeMiddleware.cs.
- CustomerDetailsController.cs, CustomersController.cs, SuppliersDetailsController.cs,
  SuppliersController.cs, LedgerDetailesController.cs, GeneralLedgerController.cs,
  FinancialStatementsController.cs, PriceListController.cs and SalesmanController.cs.
- customer.js, supplier.js, ledger.js, generalledger.html and financialstatements.html.
- LegendSystems.API.CentralAuth.Tests.csproj, Program.cs and Invoke-DisposableMySqlTests.ps1
  in LegendSystems.API.CentralAuth.Tests.
- This report.

## Acceptance status

Native Electron, disconnected operation, live Demo comparisons and transaction
write and audit validation remain open. The browser shell smoke test uses
fixture API responses. The test database is disposable. No schema migration was
added for this work. Full ERP acceptance is pending, including resolution of
legacy authentication dependencies in report windows and remaining modules.

Use the isolated solution and Testing API + Web profiles described in
CENTRAL-ERP-ACCEPTANCE.txt for a read-only manual check.

## Live 403 follow-up

| Request | Source of prior denial | Compatibility change |
| --- | --- | --- |
| GET /api/customer-details/details?id=… | The company scope middleware required a storeCode parameter | Positive ID-only requests can reach the controller. SQL still limits results to assigned stores. |
| GET /api/useraccounts/groups and /first | The company scope middleware had no rules for these routes | Exact routed GET actions require ERPUserAccount and use the registered company connection. |
| GET /api/usergroups/first | The company scope middleware had no rule for this route | Exact routed GET actions require ERPUserGroups and use the registered company connection. |

The middleware logs route templates, a fixed denial reason and a trace ID. It
does not log request bodies, query values, authorization headers, measured
company values or connection configuration. Compare the trace in the API
Output window with one reproduced browser request at a time.

The ASP.NET Testing Web CSP now permits same-origin connections as well as the
Testing API. External origins remain excluded. The original backup already
ran a CRM loader without rendering its expected CRM menu, even though the
archive includes CRM assets. The loader is now inactive when its menu is
absent. Functional CRM navigation and external CSP failures require separate
verification.

ERP-ENDPOINT-INVENTORY.csv is a source inventory of controller HTTP attributes.
It records declared authentication and current central coverage. Routes
registered outside controller attributes and global policy semantics require
runtime verification. Entries for blocked routes require individual permission
and store review. The disposable tests exercised real SQL with validated
company-session principals. Demo was not used for this run.

## Ledger ID and dashboard configuration

The original ledger details route accepts a record ID without a store value.
The central read rules now distinguish ID-only routes that constrain assigned
stores in SQL from lookups that require an explicit assigned store. Customer,
supplier, ledger and financial statements share the parameterized assigned-store
filter. An unassigned ledger ID receives the same 404 as a missing ID.

Dashboard configuration GET and PUT use the same company scope as the other
operational routes. The write requires ERPUserGroups and uses the existing
controller permission check. It validates the default store against the mapped
ERP user's assignments and writes the existing audit trail in the same
transaction under the mapped ERP username. This authorization applies only to
the existing dashboard configuration action. Other unaudited writes remain
blocked.

The HTTPS fixture uses real JWT signature validation, the company scope
middleware, MVC routing and disposable MySQL. It is a test host and does not
start the Visual Studio profile or access the existing Demo database. Gmail was
kept local-only per the owner's approval choice.

## Operational coverage expansion

Dashboard periods and store-scoped aggregates, Cashbook draft reads and saves,
stock adjustment staging and posting, supplier pending-document recall, and
sales invoice/document data now use the validated registry and mapped ERP
permissions. Stock posting records the mapped actor on the movement and leaves
the original two-sided ledger calculation intact. Cashbook draft writes ignore a
caller-supplied user ID and verify that the selected account is a cashbook
account in the assigned store. Document lookups constrain both headers and lines
by store and document type where the original query could retrieve another
store's lines under the same document number.

Signed HTTPS tests with disposable MySQL covered the new flows, including
foreign-store and missing document-permission denials, and database assertions
on stock quantity, balancing entries and mapped-user attribution. Report data
reads do not establish DevExpress rendering or printing coverage. Browser
switching and renewal were checked with fixtures. Live Demo and native Electron
acceptance remain open.

The endpoint CSV adds controller-level dependency indicators for all blocked
entries. These indicators are static triage and do not represent a completed
action-level authorization review. Cashbook final posting still requires
review of its company-wide control-store updates and protection from concurrent
posting. Other sales and purchasing writes, approval and delete audit paths,
payroll, and DevExpress report transport still require dedicated authorization
and transaction coverage.

## Company compatibility architecture

| Concern | Original backups | Current isolated implementation |
| --- | --- | --- |
| Identity | Company password login issued a JWT carrying the local ERP subject, username, groupId, admin and explorer. | The central session exchanges for a company-specific JWT without a legacy password. Live validation projects the old claim names from the mapped ERP account for the duration of the request. |
| Company routing | Web storage supplied X-Company, and many controllers applied it to DefaultConnection. The background posting factory could take a worker-supplied connection. | The registry validates the company reference, approved database endpoint and grants. Both the ADO.NET helper and EF posting factory can use this connection. Scoped calls without validated context fail closed. |
| ERP permissions | Web login loaded the company group using its code. Several actions relied on the Web menu check or on basic bearer authentication, while some actions enforced a specific ERP permission. | The verified group supplies scoped permissions server-side. Reviewed actions declare a method, permission, allowed query keys, store requirements and, for writes, a body limit in CompanyOperationAttribute. Previously reviewed routes can remain in the guard table while adopting metadata. |
| Store and actor | Controllers applied journal, document and store rules independently. Several posting requests supplied a user identity in the body. | Assigned stores and the mapped actor come from the request scope. Filtering or validating the actual affected rows remains specific to the operation and cannot be inferred from authentication. |
| Browser | Login stored a bearer token and company context. Older modules could use storage directly. | The shared request helper uses the in-memory scoped token, renewal and bound company header. Browser storage still holds nonsecret selection metadata. |
| Reporting | Layout lookup and DevExpress callbacks followed separate paths. | The layout catalog has an ERPReports rule with no SQL. Preview and printing still need scoped datasource and callback review. |

The attachment backups were opened read-only. Prior controller and Web source
comparison counts are above. Attribute adoption covers dashboard reads,
dashboard configuration, Cashbook drafts, stock adjustment staging and posting,
and the report catalog. The old path-based mutation branches were removed.
Body store validation, document-type rules and financial audit handling remain
with the operations that understand them. A new annotation alone does not
authorize a safe release.

The posting factory now has a scoped path that opens the validated registry
connection without using a browser-supplied database selector or changing the
legacy worker setup. Posting actions remain gated pending review of their
authorization, store effects and audit behavior. Live Demo browser comparison,
native Electron and offline verification, POS authentication acceptance,
report rendering and actual Gmail receipt remain outstanding.
