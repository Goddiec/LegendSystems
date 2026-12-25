# BackOffice Intelligence

## Architecture

The dashboard uses the existing central company session and BackOffice API request wrapper. CompanyScopeMiddleware validates the operational token, selected company and ERP report permission. The endpoint rechecks the current licence when licensing is enforced. Inventory and trade balances require the corresponding ERP permissions. Gross profit requires an explicit permission record that allows cost visibility.

The interpreter selects a typed plan. MySQL receives only fixed query templates with parameterized dates and assigned stores. Query connections use the operational account already registered for the validated company. Fixed server templates run in read-only transactions with deadlines and row limits. The schema compatibility cache is scoped to company, endpoint, account and optional migration version. Only the columns needed by the approved sales and stock templates are discovered, and metadata stays on the server.

Sales use the ERP dashboard's tax-exclusive totals and document types 1 and 2. Gross profit uses the dashboard item-line calculation. Stock quantities use the Global Stock Qty formula. Accounts Receivable and Accounts Payable share their invoice SQL definitions with Intelligence. Trade answers list open invoice amounts in assigned stores. They are not general ledger balances. Supplier due dates are filtered by the selected company's calendar week. Twelve-month trends contain months with matching source rows.

Optional external interpretation sends the question to the configured provider when local interpretation needs help and the user chooses Ask AI. Only exact approved intent codes are accepted. Database rows, credentials, files, schema and conversation history stay on the server. The result values always come from ERP queries. Provider or model failure returns the normal clarification.

## Setup

1. Set up the existing operational company registry and authenticate through a company operational session. Intelligence uses that registered database connection.
2. Keep the existing ERP permissions and report schema requirements. Separate Intelligence MySQL users, connection strings and grants are no longer required. Existing database accounts are untouched.
3. Set Intelligence__Enabled=true, and set Intelligence__Companies__<id>__TimeZone and Intelligence__Companies__<id>__Currency. Set Intelligence__Companies__<id>__Locale to the company’s BCP 47 locale (for example, en-ZA) for dates, quantities and currency formatting. Dates use UTC until a timezone is configured. Product rankings use the existing net units calculation, with product descriptions selected after aggregation. Net sales by item are tax-exclusive and require the financial dashboard permission. Results without a configured ISO currency display numeric amounts without a currency sign.
4. Optionally set Intelligence__TrackMigrationHistory=true and grant SELECT on tblschema_migrations. The newest recorded migration version becomes part of the cache key. Otherwise metadata expires in two minutes.
5. If company policy permits external questions, set Intelligence__Companies__<id>__AllowExternalQuestionInterpretation=true and its Provider to OpenAI or Grok. Supply server-side Intelligence__Providers__<provider>__Model and __ApiKey for that provider. Optional provider settings are TimeoutSeconds and MaxOutputTokens. Keep keys in private configuration. The legacy Twilio settings are separate from the Intelligence query credential and are never selected by Intelligence.
6. Set Intelligence__ContextMinutes to control follow-up lifetime, from 1 to 60 minutes. Default is 20. Context is keyed to company, central user and the current operational session token. Starting a new session or switching companies starts new context. Use New conversation to clear it explicitly.

No migration is required for this delivery. Reports and document inspection are read-only. Conversation and schema state are transient. Query and provider usage diagnostics are structured logs. Question text, raw results and attachment contents are excluded from those logs.

## API

- POST /api/intelligence/questions accepts text, optional conversation, optional externalInterpretation, and optional attachment with name and base64 content. The result is a typed report, a clarification or a bounded document inspection. Connect using the normal operational JWT and X-Company header. Stop cancels the browser request and API work uses the request cancellation token.
- DELETE /api/intelligence/conversation clears the current operational session's follow-up state.
- Existing Learning Centre endpoints continue to supply and administer learning resources. Learn mode lists matches from the dashboard's built-in guides.

## Validation and scope

Test with isolated company copies using different store assignments and least-privilege test accounts. Compare sales against the dashboard, stock against Global Stock Qty, and open-invoice answers against the ERP receivable and payable reports. Try a hidden-cost account, an unlicensed company, a cross-company connection, and expired sessions. Use both themes and narrow and wide viewports.

This delivery includes sales and branch comparisons, monthly sales, item units, gross profit, on-hand quantity, reorder, stock valuation, 90-day inactivity, customer invoice balances, and supplier invoices due this week. Credit limits, manufacturing, bank feeds and unrestricted financial querying still need approved semantic definitions. Attachments support one UTF-8 TXT or CSV file up to 4 KB. PDF, image, spreadsheet, Word extraction and document-to-ERP matching are pending. The interface provides tables, bars, monthly trend lines and branch share charts. Durable history, persistent usage and audit tables, administrator settings screens and live provider acceptance are pending.

## Phase 2 delivery and acceptance plan

### Implemented

- The workspace scrolls inside the conversation. The composer supports Enter, Shift+Enter, automatic growth, request cancellation, retry and a scroll-to-latest control.
- Stock-on-hand queries support negative, positive, zero, less than, greater than, at least, at most, inclusive ranges, and below reorder minimum. Request one assigned store or use "by store" to evaluate branch quantities separately. Without a store or branch breakdown, the quantity is aggregated across assigned stores before comparisons. Top and bottom rankings accept 1–100 rows.
- "List all customers" and variants of "List all customer that bought last month" use distinct, validated query shapes. The buyer report groups by ERP customer code across assigned stores and requires a type 1 sales invoice during the selected calendar period. Type 2 returns contribute to the dashboard-aligned net amount for qualifying customers. Customer names are looked up within the source store without multiplying transactions. The amount requires financial dashboard permission. Quantity purchased is omitted because different items may use different units.
- "List me all the users in the system", blocked and active user searches, administrator searches, and user group filters use the existing company user-administration permission. The directory runs a fixed projection in a read-only transaction on the validated operational connection. It selects username, description, group name and status. Store scope and last login are omitted from this directory. The current Intelligence endpoint also requires financial dashboard permission and an assigned store, as in the original rollout.
- The customer and supplier invoice reports display the names already supplied by the shared AR/AP queries. Their financial definitions are unchanged in this increment.
- Stock results, customer results and the user directory include a count and page navigation. CSV downloads contain the displayed page, and a top or bottom ranking explicitly shows its result limit.

### Configuration and data validation

No migration or new secret is required. Use the validated operational company connection and existing ERP permissions.

### Remaining acceptance work

- Reconcile the reported large AR balances against a representative Accounts Receivable dataset with duplicate master rows, allocations and credit notes. The existing shared AR query joins customer and terms data and the Intelligence summary reports positive open invoice amounts. Customer ledger balances and aging buckets are separate accounting views and still need validation. Confirm which ERP document states qualify as cancelled in representative databases before adding a status filter to buyer reports.
- Extend the catalogue and relationship grammar with supplier and product directories, store aliases, store and group access filters, customer inactivity, purchasing, and further verified ERP entities. Expand date comparison and accounting periods after verifying fiscal period rules for each company. Additional modules must bring explicit grants, matching ERP formulas, scoped queries and permission tests.
- Add full-dataset authorized exports, richer aggregate summaries, permission-revocation coverage for additional reports, bulk and concurrency testing, and validation for cross-company switching during a running request.
- Durable conversation history, document intelligence beyond TXT/CSV, ERP drill-downs, administrator controls, feedback storage, usage limits and advanced Learning Centre integration remain separate deliverables. Expand provider interpretation only for validated capabilities and keep database schemas and report rows out of model requests.

## Phase 3 first increment

The parser separates presentation, one store selection and a calendar period from the report grammar. The typed report plan carries those values to fixed SQL templates. The capability registry maps each executable metric to its existing ERP permission. A requested store is checked against the current company session before running any query, including follow-ups. Date bounds use the configured company timezone and an exclusive upper bound. The optional providers still return only approved intent codes. They receive no database records, connection information or schema details. Their orchestration is unchanged.

Calendar periods support today, yesterday, weeks, months, quarters and years, month/quarter/year-to-date, named months with a year, and inclusive ISO ranges. "Last six months" is the six completed calendar months before the current month. "Last six rolling months" ends today. Date ranges and comparison ranges appear in the answer. Calendar years and ERP accounting years have separate meanings. Financial-year and financial-period questions remain unsupported until the ledger calendar resolver is validated.

Customer and supplier directories use the ERP master records' Store field. Customer purchase activity uses the sale's store before aggregation. ERP customer invoices use final type 1 and credit notes use final type 2. Pending type 210, quotations and sales orders are excluded from the tax invoice list. Credit amounts retain the stored negative sign. Date and store filters are supported. Amount filters, void/cancellation flags, credit limits, supplier purchase activity and general document drill-down are pending.

The ledger list uses the same period 1–13 sums as the General Ledger Chart of Accounts. It reports current and previous stored accounting-year balances, supports a zero-current-balance filter and includes the store alias or description. It does not implement arbitrary as-of balances, trial balance or financial statements.

### Deployment and retest

No database migration or new configuration key is required. The fixed report queries read the following tables through the registered operational connection:
- Customer directory, buyer names, and invoice account descriptions: tblcustomers.
- Customer activity and sales documents: tblsalesheader.
- Supplier directory: tblsuppliers.
- Ledger accounts: tblledger, tblentrytype and tblmultistore.

Keep the existing scoped grants for sales, stock and AP/AR reports. The ledger relies on ERPEditGL, supplier directory on ERPEditSupplier, customer directory and activity on ERPEditCustomer, and the two sales document lists on ERPTaxinvoice and ERPCreditNote respectively. Financial fields continue to require financial access, with cost-derived metrics also requiring cost visibility. No changes to permissions or database accounts are made by the code.

In Visual Studio, pull the feature branch and start API and Web together with the existing local Demo settings. Refresh the ERP workspace, select Demo, and try the questions in the [Phase 3 findings and acceptance report](INTELLIGENCE_PHASE3_ACCEPTANCE.md). Compare only matching company, store, date and document type in the ERP module. For corrections or multistore tests, use disposable company copies and the focused Central Auth MySQL runner. The Phase 3 findings report lists outstanding financial and security reconciliation separately from parser and browser checks.

## Personalization and celebrations

The Intelligence welcome uses a separate company-scoped personalization service. It reuses the validated ERP identity and operational company connection, and works independently of the financial reporting entitlement and external AI providers.

Company migration V081 adds optional dates, private-by-default sharing preferences and daily celebration tracking. Users edit their own dates and sharing in Profile → Preferences. ERP user-account administrators can maintain dates in User Accounts. The dashboard includes local greetings, private birthday and anniversary messages, authorized colleague celebrations and a 30-day event list. A separate deterministic endpoint handles supported event questions.

See [Personalization implementation and acceptance](INTELLIGENCE_PERSONALIZATION.md) for regional settings, published events, holiday sources, migration and test instructions.

## Intelligence 2.0 first increment

- Data access uses the company registry and validated operational identity. Templates use bound dates and stores, a bounded timeout and MySQL read-only report transactions. The provider never submits SQL. Existing tables, schema metadata, field projections and ERP formulas remain server-controlled.
- The external classifier accepts a strict five-field JSON object for sales, monthly sales, branch sales, top products and gross profit. Dates and values are parsed, unsupported fields are rejected, and existing metric and store checks still apply before execution. The deterministic parser remains available without a provider. Configure Ollama via Intelligence__Companies__<id>__Provider=Ollama, existing company provider opt-in, and Intelligence__Providers__Ollama__Model. The endpoint is fixed to 127.0.0.1:11434 on the API host. No model or vendor connection is automatically tested against live services.
- The history sidebar uses IndexedDB per deployment, central user and company. Existing entitlement, current store assignments and group permissions are checked before restoring a copy. Older snapshots with mismatched access are filtered from the interface. Saved chats expire after 30 days when that scope is next opened, with at most 20 chats and 20 saved report turns per chat. Larger answers, user-directory results, documents, event answers and credential-like questions are skipped. No authentication tokens or provider keys are stored. Browser history is local device data. Disable saving or clear it on shared devices. Deployments can disable the history endpoint with Intelligence__BrowserHistoryEnabled=false.
- Reloading restores the last accessible report transcript without rerunning the query. Live follow-up context still uses the existing bounded operational-session cache. A browser or Electron restart that also changes the operational session can restore the transcript but cannot resume its expired server-side plan. Electron and authenticated Visual Studio acceptance remain pending.
- No migration is included, and Smart Procurement's V082 stays on its branch. A full semantic catalogue, validated relationship discovery and broader report tools, workflow knowledge management, administrative provider testing, and expanded fiscal reconciliation remain future increments.

## Business knowledge integration

The runtime seed is Knowledge/business-rules.v1.json. Every entry has an ID, version, module, review status, source and modification date. The supplied owner notes and schema JSON are reference inputs. The engine publishes only the curated entries marked verified. Verification here means agreement with the identified repository code, not a live financial audit. Proposed and open entries are excluded from Learn. There is no execution path from knowledge text to SQL.

The Learn tab retrieves matching approved explanations and source references through POST /api/intelligence/knowledge. Existing Learning Centre guide matching remains available. An optional trusted server file at Intelligence__BusinessKnowledgePath can provide a reviewed replacement. Updates are read on the next request. Publish by reviewing changes in version control and replacing the file atomically. Interactive edits, feedback review, administrative publication, version restore and report-plan integration are pending.

GET /api/intelligence/catalogue?page=1&search=... provides an ERP-administrator-only view of actual company tables, views, columns, data types, indexes, primary keys, foreign keys and constraints from MySQL metadata. It is fetched live and paginates by 20 tables. The request can search table and column names. This endpoint returns metadata without row contents, defaults or raw DDL, and does not share metadata with an AI provider. An administration UI, logical link validation and use of the catalogue for generalized structured query compilation are pending.

Daily sales uses the existing tax-exclusive, signed document types 1 and 2 formula, grouped by date with zero-filled dates. Try "Show sales for each day over the last seven days" or "Daily turnover over the last 30 days". Each uses assigned stores and returns up to 366 days. It does not substitute a total for a daily series.

### Clarifications before changing financial definitions

| Question | Columns and existing behavior | Proposed interpretation to confirm and impact |
| --- | --- | --- |
| Which posting, cancellation and reversal states count, and how are lines signed? | tblsalesheader.doc_type/status and tblsaleslines.doc_type/type/quantity/incl_line_total/tax/cost_price; DashboardController and IntelligenceQuery use final types 1/2 and signed values | Preserve the existing sales definition until cancellation and discount fields and return signs for types 2/11 are confirmed. Wrong filters change net sales and gross profit. |
| Which receivable and payable measures support aging and credit-limit answers? | TradeBalanceQueries uses positive open invoices and allocations; tblcustomers.Balance01–13/Creditlimit and supplier balances are different ledger measures | Reconcile invoices, credits, openings, allocations and aging side by side. Do not substitute positive invoices for account balance or credit exposure. |
| Which fiscal calendar and sign conventions apply? | tblledger.BalanceThis01–13; GeneralLedgerController sums stored Chart of Accounts periods; tblledgerparameters holds period mappings | Confirm period 13, opening entries, trial balance and statement mappings. Calendar dates must not substitute for fiscal periods. |
| Which cost basis and stock commitments apply? | tblmultistoretrn.cost_this_13/last_purchase_amnt and movement fields; current Intelligence uses vw_stock_aging.InventoryValue | Label the current view basis. Confirm latest purchase amount is unit cost, average cost, stock reservations, PO/GRN/IBT linkage and store-specific categories before adding alternate valuations or transfer recommendations. |
| How are stores, duplicate identifiers, salesperson and currency resolved? | tblmultistore.code/alias/currency; tblsalesheader.sales_code and line rep_code; customer, supplier and ledger records use store-specific codes | Confirm identity and uniqueness rules and exchange-rate direction. Avoid duplicate joins and mixed-currency aggregation. |
| How should pricing and tenders reconcile? | tblcustomerprices tiers/Status and header payments, change and rounding | Confirm tier validity and price precedence and keep settlement analysis separate from signed sales until tender conventions are reconciled. |

This increment has no migration. Durable company MySQL conversation history, result restoration across devices, structured learning review, usage analytics, expanded financial reconciliation and the advanced acceptance target are outstanding. IndexedDB remains the current implementation. Smart Procurement V082 remains reserved on its paused branch.

## MySQL conversation history, fresh startup and forecasting preview

Apply V083 to the selected company through the normal migration workflow. Smart Procurement's V082 remains reserved on its paused branch. New company provisioning invokes V083. The existing migration account needs CREATE on the new table and the registered operational account needs SELECT, INSERT, UPDATE and DELETE on tblintelligencehistory. No business query writes to that table. The history service uses its own authorized SQL, while report queries retain read-only transactions. Set Intelligence__HistoryEnabled=false to disable history writes and restore. Intelligence__HistoryRetentionDays defaults to 90 and accepts 1–365. Records outside retention cannot be opened. Cleanup occurs for the current owner on the next eligible history write.

Intelligence starts empty with Ask AI selected and History closed. The right-hand panel loads selected conversations from MySQL on demand. Sidebar width is the only browser preference restored. The new screen leaves old IndexedDB records untouched and does not automatically import them. Deleting a MySQL chat removes its stored snapshots and plan. Closing or resizing the panel does not stop a request. New Conversation resets the current input, reporting context and view.

Saved reports contain the original result and typed plan, scoped to company, central user and the current access fingerprint. Before returning snapshots the API revalidates the active company licence, ERP permissions and store assignments. A changed access fingerprint excludes old snapshots. Files, credentials, user-directory content and personal events are excluded. Each history record supports up to 40 turns of up to 64 KiB of serialized content each. Expired, cancelled or failed requests, Learn exchanges, follow-up refresh, persistent processing status and full retry idempotency are not included in this increment. Reports continue working when V083 has not yet been applied, with server history unavailable.

### Reports and forecast methodology

- "Which items were sold today?" displays an item-level result, with description, signed net quantity, net sales excluding VAT where permitted, and full-match totals independent of pagination. It uses existing final invoice and signed credit note rules. It does not yet add per-item cost or gross profit.
- "Forecast sales for the next 7 days" or the 30- or 90-day variants estimates observed net sales for one assigned store. The last 84 complete calendar days are the input. Today is excluded. At least seven days of nonzero activity are required. A 28-day average competes with a weekly seasonal naïve method using 14 rolling one-day holdout predictions, with no future-data leakage. The lower MAE wins; WAPE is omitted when the denominator is zero. The forecast shows the estimate and its validation errors. Those errors are not a prediction interval or a measure of production accuracy.
- The licence middleware message is emitted when enforcement receives a request without an operational company claim. The UI now distinguishes that failure from HTTP 401 and ordinary permission denials. The licensed Visual Studio session renewal cases still require authenticated retesting. No security middleware was bypassed.

### Validation and open work

Release builds and JavaScript syntax checks ran. Disposable MySQL tests exercised repeated V083, snapshot and plan recovery across service instances, owner and changed-store isolation, search, rename, pin, archive, delete, and item-level reconciliation. Synthetic Chrome checked closed-by-default history, Ask AI default, right docking, collapse/maximize/restore/close, explicit restore and new-chat behavior in both themes at 1366×768, 1920×1080, 768×1024 and 390×844. Forecast backtesting used a deterministic weekly series; no live forecast-performance claim is made.

For Visual Studio acceptance, apply V083 to a disposable company, submit a supported report, close the workspace, reopen it and confirm it starts fresh. Open History to select the saved transcript, continue a compatible follow-up, and check access from a second authorized browser and a restricted account. Test item sales and the forecast using fixture data with known signed credits. To roll back the interface, deploy the prior build and leave the V083 history table and migration record intact.

The initiative is incomplete. Generalized joins and verified fiscal measures, broader historical datasets, model persistence and automatic promotion, forecasts by quantity and product, replenishment and rebalancing recommendations, proactive notifications, background jobs, the learning and administration workflows, and the full authenticated acceptance matrix are outstanding.

## FIN-PERIOD-001 and the redesigned history panel

Explicit financial-period sales and gross-profit requests now resolve the selected company's tblledgerparameters dates. The service reads CurrentPeriod, NumberPeriodsThis/Last, and the bounded set of period 01–13 date and description columns. It distinguishes the configured current period from the period containing today's date. It queries the calendar on demand so changed dates and year rollover are visible without a cache flush. It performs no writes or repairs.

Sales comparisons use the independently configured prior-year dates or preceding accounting period, including the year boundary. Date-based queries use inclusive start and exclusive day-after-end. The result identifies both fiscal labels and actual date ranges. Calendar-month requests still use the calendar. If configuration is missing, dates overlap, or a range has a gap, the resolver asks for clarification. Whole-year results with adjustment period 13 require an approved inclusion rule; an overlapping adjustment period requires verified posting-period logic. Ledger movement columns, posting and year-end flags, fiscal forecasting, stock movement and accounting statement measures are pending.

Visual Studio checks on a disposable company can compare "Show sales for period 5 this financial year", "Show sales for period 5 this financial year with the same period last year", "Sales for the previous accounting period", and "Sales for the period containing today" with the ERP report for the exact dates shown. No migration or new permission is required. The disposable regression compared signed net sales of 100 and 80 with independently configured inclusive boundaries. Parser and range fixtures used January, March and July starts and an overlapping Period 13. The fiscal source test does not modify any company settings outside the fixture.

The right-docked History panel now sits below a shared Intelligence header with compact controls, rounded search, contextual menus, muted activity timestamps, and a footer that reflects MySQL availability. The conversation composer remains separate. Startup still opens an empty Ask AI conversation with History closed. Screenshot previews use synthetic saved chats. Verify the authenticated workspace, history retrieval and light/dark theme in Visual Studio before acceptance.
