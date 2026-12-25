# Central ERP acceptance status

Central sign-in starts the original ERP shell, dashboard and permission-filtered navigation. Operational API coverage is still limited to the routes below.

| Company-scoped route | Current authorization |
| --- | --- |
| GET /api/company-session/context | Revalidates the central session, company, assignment and mapped ERP user |
| GET /api/stores | Opens the registered company connection and returns only stores assigned to the mapped user |
| GET /api/companydetail?storeCode=... | Requires a store assigned to the mapped ERP user |
| GET /api/customer-categories | Requires ERPCustomerCategory |
| GET /api/supplier-categories | Requires ERPSupplierCategory |
| GET /api/products and /api/products/{itemCode} | Requires ERPEditItem and the requested assigned store |
| GET /api/groups | Requires ERPEditItem and the requested assigned store |
| GET /api/items/lookup | Requires ERPEditItem and the requested assigned store |
| GET /api/categories/main, /sub, /last and /fourth | Company-wide lookup for ERPEditItem |
| GET /api/vat and /api/products/price-list | Company-wide lookup for ERPEditItem |
| GET /api/periods/current-year | Company-wide financial period lookup for ERPEditItem |
| GET /api/productlinking/linkstore-list | Requires ERPEditItem; returns assigned stores only |
| Other legacy ERP routes and operational writes | Denied for company-scoped JWTs |

The remaining review covers inventory writes, live dashboard KPIs, notifications, user dashboards, company parameters, inventory, customers, suppliers, sales, purchases, ledger, cashbook, reports and printing. Release acceptance requires verifying company and store authorization, mapped ERP user permissions and server-assigned transaction actors before allowing those routes. Test transactions belong in disposable company databases.

## Local administrator OTP recovery

Run these commands in PowerShell 7 at the checkout root. The actions require private local MySQL administrator authentication, a loopback listener and the central Testing schema marker. Each writes an audit event. The reset requires exactly one active, verified Platform Owner enrolled for email OTP. It invalidates pending codes and leaves failed-verification counters and lockouts in force.

```powershell
.\tools\central-local\BackOffice-CentralLocal.ps1 -Action ResetOwnerOtpSends
.\tools\central-local\BackOffice-CentralLocal.ps1 -Action ConfigurePlatformOtp
```

Enter the action and database as prompted. Answer 'no' for a send limit you want disabled or 'yes' to re-enable it. The existing OTP expiry and verification-attempt settings remain in effect. The settings are read on each new request in Testing. API request throttling continues separately.

Use the Visual Studio launch commands in CENTRAL-ERP-ACCEPTANCE.txt. To check the wait display, leave the cooldown enabled and request another OTP immediately after an initial send. The API returns HTTP 429 with Retry-After and retryAfter when the account limit applies. Verify a fresh code, then confirm reuse is rejected. Ordinary central ERP sign-in remains email and password only.
## Inventory maintenance follow-up

The shared browser request helper obtains current company-scoped headers from
the shell. Inventory, lookup, VAT, category, product group and store-link
requests now use it. The store loader no longer requires a legacy token in
browser storage. Company-scoped requests use the registered company connection.
The original product-link read is available as GET and filters results to the
mapped user's assigned stores. Its legacy POST remains available to existing
legacy sessions.

The disposable MySQL suite exercises actual controller reads for the product
list and search, product detail, price lists, VAT, all four inventory category
levels, groups and store-link status. It verifies that an unassigned store is
excluded or denied. The current-year period read and the inventory lookup route
are built, with live Demo checks still outstanding. The Edge shell check uses
fixture responses to verify routing and switching.

A source scan found 49 HTML and JavaScript files referencing legacy auth or
company storage keys after the inventory changes. These include report
selectors, cashbook, customer and supplier processing, ledger and profile
code. Some references are compatibility paths. Each operational entry point
still needs to be checked against its corresponding API route before it can be
counted as integrated. Transaction writes, audit attribution for those
transactions, live Demo, native Electron and disconnected acceptance are open.
