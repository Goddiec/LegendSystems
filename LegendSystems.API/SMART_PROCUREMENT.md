# Smart Procurement delivery and traceability

This increment starts from V9 at b85663a. The supplied V9 archive is a reference and the checked-in planner is the UI baseline. The five-engine architecture in SmartProcurement.docx and the landed-cost and receiving additions in Codex_Procurement.md are tracked below. Commercial bonus and staffing material is outside the product implementation.

| Source area | This increment | Acceptance evidence or remaining work |
| --- | --- | --- |
| Master data and inventory | V9 provides packaging input for costing. No ERP record changes. | Pending product/supplier/branch masters, validated dimensions and units, lead-time profiles, inbound commitments and stock snapshots. |
| Forecast and reorder | Existing V9 estimates remain available. | Pending posted-sales aggregation, zero-sale days, trends, seasonality, coverage, safety stock, replenishment thresholds, MOQ and inbound dates. No forecasting acceptance claimed. |
| Stock rebalancing | No new transfer workflow. | Pending donor protection, partial transfer, transfer cost, approval, IBT generation, concurrency and remaining-demand recalculation. |
| Containers and shipments | V9's existing 2D workspace remains. | Pending server packing, payload and stack validation, mixed fleets, allocation audits, consolidation, milestones, delay alerts and document storage. |
| PO and alerts | No orders, transfers or jobs originate from this endpoint. | Pending official PO creation, approvals, grouped orders, idempotency, email/PDF and scheduled operation. |
| Landed costing | Server decimal preview with FX, recoverable VAT, included-charge flag, eight standard/combined bases plus direct/manual and exact residual allocation. V9 can request the secure result for its current inputs. | Regression checks cover the example reconciliation, FX, VAT, included charges, one-cent residual, missing denominator, zero quantity and direct allocation. Pending persisted stage snapshots, blend controls in Web, currency configuration, document references, approvals, immutable history, GP and integration with receiving. |
| Payments and receiving | Existing V9 payment and receipt records are local planning previews. | Pending multi-invoice deposits and payments, actual FX and supplier account links, partial receipts and GRN/GRV workflow. |
| Scope and access | Authenticated operational company context, Purchase Order permission and explicit cost visibility are required. The calculator accepts explicit hypothetical inputs and reads or writes no database. | Pending feature-specific permissions, saved plan store restrictions and end-to-end authenticated testing. |
| Performance and UI | API payload at most 256 KiB, 1,000 items and 100 charges. Existing page receives a separate server reconciliation section. | Pending 20k-line batch, authenticated browser acceptance and responsive/theme verification. |

## API and local testing

Start LegendSystems.API and LegendSystems.Web together in Visual Studio. In the authenticated ERP select a company and open Container Planner → Landed Cost → Verify with ERP. Confirm the ERP result shows goods, allocated charges, recoverable VAT, cash requirement, blended per-unit cost and per-item calculations.

POST /api/procurement/landed-cost/preview accepts items (code, quantity, unitPrice, fx, weightKg and volumeM3) and charges (name, amount, fx, basis, optional recoverableVat, includedInGoods, firstBasisPercent and itemWeights). Exchange rates convert to the same reporting currency. The existing planner submits ZAR-equivalent inputs. Combined bases default to 50/50. Nonrecoverable charges have recoverableVat=false. Use includedInGoods only for a charge already included in item prices. Per-unit values retain six decimal places and total monetary values round to cents.

The first milestone required no migration or database grant. The second milestone below adds draft persistence. ERP reconciliation is a preview and does not save or post a document. Additional database work must be coordinated with the separate Intelligence branch before migration numbering is assigned.

Run the existing MigrationGuard test executable for the costing calculations. Confirm the example returns 153,006.39 landed cost and a blended 12.24 per unit at two decimal places. Project builds and inline JavaScript syntax checking are independent of database availability.

## Milestone 2 — ERP drafts, floor packing and demand

V082 adds tblprocurementpldraft in the company database. Apply V082 through the existing company migration workflow before saving drafts. New company provisioning calls the same idempotent migration. This adds no stock or posting tables. The company schema migration account needs the existing CREATE authority, and the operational account needs SELECT, INSERT, UPDATE and DELETE for the draft table. No historical migration has been edited.

| API | Contract and controls |
| --- | --- |
| GET /api/procurement/drafts?page=1 | Returns 20 current-user drafts and hasMore. The current assigned stores filter every read. The V9 register displays up to 200 recent plans and indicates that limit. |
| PUT /api/procurement/drafts/{id} | Requires an assigned store, caller-generated UUID, revision, draft description and draft items. Revision zero creates. Updating requires the same owner and store and the current revision. |
| DELETE /api/procurement/drafts/{id}?revision=1 | Deletes an owned draft only when its current revision and assigned store match. |
| POST /api/procurement/packing/preview | Accepts equipment, carton geometry/count/weight, rotation and an optional destination country. Outputs one 2D floor placement per allocated carton, per-container kg/volume and unallocated counts. |
| POST /api/procurement/demand/preview | Accepts assigned store, item, through date and history/lead/safety/planning days. Uses the existing stock detail view and signed item sales lines of final types 1 and 2. Returns mean daily demand, coverage, 30/60/90 day forecasts, reorder threshold, target and gross shortage. |

All routes require the mapped company session and purchase-order permission. Draft reads and writes additionally require explicit cost visibility because V9 drafts can contain prices. A draft remains private to its owner. The stored V9 JSON is draft input, not an approved packing or accounting record. Optimistic revision checks prevent stale updates. Drafts include an equipment snapshot, not a shared equipment catalogue. Legacy drafts are read from the current browser only after explicit review because the old records have no verified company assignment. Selecting Save imports a reviewed draft into the current company and store. Existing legacy data is retained.

Floor packing takes metres and kilograms and uses axis-aligned shelves, conservative doorway width/height checks and 90-degree rotation where permitted. It supports up to 1,000 distinct carton codes, 20,000 cartons and 50 containers per calculation. It is a single-floor layer estimate; stack support, stack loads, axle limits, mixed equipment and manual server-side edits are pending. Practical usable volume and equipment payload both apply. Set Procurement__Companies__<id>__PayloadLimitsKg__ZA (or another destination code) to the verified cap for that company and route. Without a configured cap, only equipment and plan limits apply. The separate ERP floor view makes no safety or load certification. Existing V9 local diagrams remain previews.

Demand includes zero-sale days in the denominator, uses the ERP view's AvailableQuantity, and rejects conflicting source rows. Negative net history is treated as zero forecast demand. The shortage is gross, before eligible incoming orders, outbound commitments and approved transfers. Use it for review, without treating it as a purchase order quantity. No accounting operation or workflow is automatically triggered.

### Milestone 2 testing and remaining work

- Test in Visual Studio by applying V082 to a disposable company, refreshing the Container Register, saving a plan with a store assignment, reloading it, then editing or deleting it. Open the same draft twice to exercise stale revisions.
- Under Planner, enter cartons and an equipment payload, then run Calculate 2D layout. Under Recommendations, select an item, assigned store and historical dates, then compare demand with posted sales and availability with the detailed ERP stock report.
- Automated packing checks cover overlap, bounds, payload, the door opening and quantity conservation at the 20,000-carton input limit. Synthetic Chrome checks cover draft save and server layout at desktop, tablet and phone sizes in both themes. These checks use stub API responses, with authenticated ERP shell acceptance still pending.
- The disposable suite verifies repeatable V082, revision conflict behavior, owner/store filters and selected-company scoping. No test posts a PO, stock transfer, GRN or GRV.
- Next implementation work includes procurement settings and packaging/supplier masters, durable forecasts and reorder rules, rebalancing and eligible inbound inventory, approval and existing transaction integration, shipments/payments, cost history, receiving, equipment and packing validation, and full authenticated workflow acceptance. The server preview from the first milestone remains available.
