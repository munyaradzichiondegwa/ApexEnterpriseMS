# PR #131 full gap audit and targeted closure

Audit baseline: main at `5ea1bc948fec691eed41d88c0c4d99130104a83f` (20 December 2026).
Candidate reviewed: PR #131 head `a705d52206ec2cfd308d7b76b1255a5f32349882`.
PR #131 is closed and unmerged. Its source branch is not a safe merge candidate.

## Mainline overlap and preservation

The candidate's InventoryController, FixedAssetsController, FixedAssetService, InventoryService, ManufacturingService, SupplyChainService, ProjectsController, CrmAndProjectServices, AP service, and five module pages were compared with current main. Main has since accumulated additional controls, including WIP and procurement lifecycle reconciliation, approved-timesheet payroll allocation, GRNI/PPV handling, tenant-scoped posting and AP reversal controls. The candidate is not merged as a unit; current mainline implementations are retained.

## Capability audit

| Area | Mainline evidence | Remaining gap / decision |
|---|---|---|
| Inventory warehouse ledger | Movements and FIFO layers store optional WarehouseId; item QuantityOnHand and AVCO cost are company-wide. FIFO issue consumes layers without a warehouse predicate. | Confirmed material gap: warehouse-specific balances/valuation and stock transfers. This increment adds a movement-derived warehouse balance query and atomic transfer pair with FIFO layer relocation. Legacy unassigned movements remain explicitly unallocated. |
| Inventory controls | No inventory-specific transfer, reservation, count, lot, serial or expiry entity/service was found by source search. | Counts, reservation lifecycle, lot/serial/expiry, return and reversal remain open. They need dedicated domain records and guarded state transitions; they are not represented as complete by this increment. |
| Manufacturing | BOM/work-order lifecycle, material issue, WIP, labour/overhead absorption and WIP reconciliation exist. | Work centres/routings, finite capacity/scheduling, inspection, scrap/rework and standard-vs-actual variance controls remain open. WIP reconciliation is not a substitute for these production controls. |
| Supply Chain | Vendor pending/eligibility approval, PO/GRN, GRNI/PPV and PO lifecycle reconciliation exist. | Supplier performance/qualification evidence, tender-to-PO provenance, supplier returns, GRN reversal, and full three-way-match exception workflow remain open. Existing vendor expiry dates and approval flags are not a full qualification evidence register. |
| Fixed Assets | Register, depreciation, disposal, revaluation, impairment service and physical verification batch workflow exist. | Confirmed defect: revaluation decrease was entirely debited to OCI even after the prior surplus was exhausted. This increment routes remaining surplus reversal to OCI and excess to a configured P&L expense account. Component accounting and full acquisition-to-disposal reconciliation remain open; impairment integration and verification batch acceptance still need end-to-end coverage. |
| Projects | Project/task/timesheet, budget-to-actual and approved payroll labour allocation exist. | Resource plans, task dependencies, milestone billing, project-specific cost journals beyond labour, commitment/payment/reversal cost roll-forward and closeout controls remain open. |
| Cross-module acceptance | Existing PostgreSQL tests cover GRN, manufacturing WIP, project payroll attribution, fixed-asset depreciation, tenant scope and procurement lifecycle. | New exact-head tests must pass. Cross-tenant and permission tests for every new endpoint, browser acceptance, clean migrations and release evidence remain gates. |

## Implemented in this increment (verification pending)

1. Warehouse balance API derives per-warehouse quantity from company-scoped inventory movements and values FIFO stock from remaining warehouse layers or AVCO stock from the item's moving average. It reports unassigned stock and whether movement quantities reconcile to the company item balance.
2. Warehouse transfer executes in one database transaction under the existing item advisory lock. It validates company, item, active warehouses and source-warehouse availability; writes paired outbound/inbound transfer movements; relocates FIFO layer quantities and costs; and leaves company-wide stock and GL value unchanged. It deliberately creates no P&L, GRNI or duplicate inventory journal.
3. Inventory workspace exposes warehouse balances and transfer entry. Manufacturing work orders now optionally bind a company-owned production warehouse; material issues and finished-goods receipts use that same location, with a restrictive FK and migration.
4. IAS 16 revaluation decreases first reverse the asset's remaining cumulative revaluation surplus through OCI. Any excess decrease requires an active, postable same-company Expense mapping at `fixed-assets.revaluationLossAccountId` and is recognised in profit or loss. Missing mapping fails closed within the transaction. The API and Fixed Assets workspace expose the controlled mapping.
5. Supplier performance API and workspace report purchase-order fulfilment and on-time goods-receipt measures from source records, with denominators shown. Vendor qualification checks expose current tax-clearance/registration validity and approval/blacklist status. Quality scoring is explicitly withheld because accepted/rejected inspection evidence is not yet integrated.
6. Project task predecessor relationships are persisted with a restrictive self-FK and migration. Task completion is blocked until its predecessor is complete; reopening a predecessor is blocked while a dependent remains complete. The Projects workspace exposes dependency selection and status.
7. Manufacturing PostgreSQL acceptance proves that work-order components issue from the selected warehouse. Physical asset verification acceptance now covers tag matching, duplicate scans, condition-change recording, missing tagged assets at batch completion, immutable completed batches and company scope.\n8. PostgreSQL acceptance tests cover FIFO layer relocation/value preservation, cross-warehouse transfer and issue isolation, company/warehouse boundaries, work-order warehouse issue integration, OCI-to-P&L split, missing loss-account rollback, project task sequencing/scope, supplier as-of KPIs and physical asset verification.

## Not yet accepted

No test result is inferred from code presence. Backend/PostgreSQL, frontend typecheck/build/tests, migration drift/clean install, tenant/RLS and browser workflows must all pass on the exact PR head. Any compile/runtime failure must be corrected and rerun before merge. Remaining scope above stays open and must not be represented as complete.

## Subsequent hardening (verification pending)
- FIFO issue ordering now breaks receipt-date ties deterministically; warehouse transfers preserve the original receipt date rather than resetting inventory age.
- Timesheet approval revalidates the project's open status and date range and the employee's active company membership. PostgreSQL acceptance includes a project schedule change between submission and approval.
- The overlapping #145 branch is divergent. Its warehouse-specific AVCO proposal must not be cherry-picked blindly: receipt costing on this branch currently maintains a company-wide moving average. The costing policy and reconciliation must be validated together before integration.
- Earlier CI runs were superseded by subsequent commits; exact-head verification remains mandatory.

## Additional engineering (not yet verified)
- Manufacturing rejects a BOM that consumes its own finished item and rejects work-order attribution to closed projects at release and completion.
- Fixed-asset disposal removes gross carrying value (net book value plus accumulated depreciation), rather than historical acquisition cost, after revaluation. Revaluation dates cannot precede acquisition. A PostgreSQL test exercises disposal following revaluation.
- #145 has passed its own CI, but its divergent changes are not proof of #144 compatibility. Reconcile the overlapping inventory valuation policy and run the combined exact-head suite before merging.
- Full remaining scope remains open: inventory count/reservation/lot/serial/expiry; production routing/capacity/quality/scrap/rework/variance; supplier evidence/returns/GRN reversal/match exceptions; asset components/impairment/reconciliation; project resources/milestone billing/cost journals/closeout. No completion or production release is claimed.

## Further hardening (verification pending)
- Project tasks cannot be created or changed after project completion or cancellation; PostgreSQL acceptance covers closed-project rejection.
- Goods receipts revalidate linked project status and grant attribution before posting.
- Asset disposal validates proceeds and gain/loss account types, company ownership and posting eligibility; rejection is exercised before a valid disposal.
- These are targeted controls, not completion of the remaining module workflows. Exact-head CI and the outstanding scope remain open.

- Project creation now validates optional cost-centre ownership and requires any linked grant to be active in the same company.
- Work-order planning validates linked project state, schedule bounds, grant status and BOM effective date; release repeats the BOM effective-date check inside the manufacturing transaction.
- Fixed-asset depreciation rejects malformed carrying-value inputs and unsupported methods, and excludes assets not yet acquired as of the depreciation run date. PostgreSQL acceptance includes a future-dated asset that must remain unchanged.
- Asset registration independently validates all three category ledger mappings, so service callers cannot bypass the API's account-type/company checks.
- These additions remain unverified until the complete suite runs against the final head. Remaining inventory, manufacturing, procurement, asset and project capabilities listed above are not closed.

- Project task due dates are now bounded by both project start and end dates; a PostgreSQL case rejects a task scheduled beyond project end without persisting it.
- Purchase-order approval now revalidates linked project status and grant identity/active status, closing the gap between PO creation and approval. PostgreSQL acceptance proves a PO cannot be approved after its project is closed.
- These controls strengthen the existing source lifecycle but do not implement the still-missing inventory count/traceability, production routing/quality, procurement returns/reversals, asset components/impairment or project billing/resource/closeout workflows.

- Goods receipt now requires exact project-to-PO grant attribution (including the null case) and revalidates that the grant remains active at receipt. This prevents a PO carrying an unrelated grant from being received against a project whose grant was removed or changed after approval.

- Project task time is now a controlled resource: timesheet submission serializes per task, rejects completed/late tasks, and reserves submitted (including pending approval) hours against the task budget. Approval rechecks the task lifecycle and budget so later budget reductions cannot silently validate excess commitments.
- Fixed-asset disposal and revaluation are chronologically sequenced against the latest asset depreciation/revaluation event. Their GL lines now preserve the asset cost-centre attribution rather than dropping it.
- Inventory receipts and issues now reject dates earlier than the latest movement for the item, matching the existing transfer chronology guard and preventing retroactive FIFO/AVCO sequence changes.
- Manufacturing release now rejects a release date before the scheduled start and validates persisted schedule integrity; completion cannot predate the scheduled start.
- PostgreSQL acceptance added for project task-hour reservations/budget reductions, inventory backdating, manufacturing scheduled release, and fixed-asset backdated revaluation/disposal. These are additions awaiting exact-head CI execution; they are not marked as passed.

- Fixed-asset component support now uses the existing parent-asset column end to end: registration API and workspace accept a parent asset, registration validates an active same-company parent, and parent disposal is blocked while active components remain. Components retain their own category, useful life, depreciation and disposal lifecycle.
- IAS 36 impairment now locks the asset lifecycle, rejects stale/out-of-sequence assessments and duplicate pending assessments, validates a same-company postable Expense account, rechecks carrying amount at posting, uses the company's functional currency, and reverses asset-specific revaluation surplus through OCI before recognising any excess loss in profit or loss. Preparation, approval and posting are required to be independent.
- Added PostgreSQL acceptance for component-protected disposal and impairment posting with a non-USD functional currency and OCI-first loss allocation. These tests remain pending exact-head CI.

- Sales-order confirmation now reserves inventory atomically using the existing order lifecycle. It serializes reservations against inventory movements and other confirmations, calculates unreserved stock from confirmed/invoiced orders, revalidates active customer/items, and fails closed on overcommitment. Draft orders do not reserve stock. A PostgreSQL test verifies the second order cannot confirm when the first consumes the available balance.

- Goods receipt now revalidates supplier approval, blacklist state, tax-clearance validity and registration validity against the receipt date, preventing a supplier's eligibility change after PO approval from being ignored. Added a PostgreSQL rollback acceptance.

- Monthly depreciation now groups journal lines by each asset's cost centre within the category journal, preserving dimensional attribution across multiple assets. Cost-centre references are revalidated before posting; PostgreSQL acceptance verifies both depreciation lines retain the asset cost centre.

- Fixed-asset event sequencing now treats posted IAS 36 impairment as part of the asset's event chronology. Monthly depreciation, revaluation and disposal cannot be backdated ahead of a posted impairment; PostgreSQL acceptance verifies the depreciation guard.

- Sales reservations now protect stock beyond order confirmation: non-sale inventory issues cannot consume quantities committed to confirmed/invoiced orders. Sales issues require the exact company order and item reference and cannot exceed that order's remaining line quantity.
- Added atomic sales-order fulfilment with item-level locks, warehouse selection, stock issue/COGS posting and reservation release. Fulfilled orders can still be invoiced, and invoice retries remain idempotent. CRM and Inventory workspaces expose fulfilment and reserved/available balances. PostgreSQL acceptance covers overcommit prevention, non-sale issue protection, fulfilment, stock decrement and reservation release.

- Sales-order fulfilment now completes the reservation lifecycle: it serializes order and item updates, posts sale issues against the exact order/item reference, reduces inventory and posts COGS atomically, then releases the reservation. Non-sale issues are blocked from consuming reserved stock. Fulfilled orders remain invoiceable and preserve their fulfilled state after AR invoice creation.

- Manufacturing completion now rejects partial output because the current work-order model cannot separately record scrap, rework, rejected output or residual WIP. It also rejects release/completion outside the approved scheduled window. PostgreSQL acceptance covers partial-output rollback and schedule overruns. This is a fail-closed boundary, not a claim that scrap/rework or capacity planning is implemented.
- Manufacturing labour and overhead absorption journals now carry the linked project's grant dimension on both WIP and absorption expense lines. This aligns the posting with the GL project-dimension validator and prevents grant-funded work orders from failing or losing dimension traceability during completion.

- Inventory warehouse-balance reporting now evaluates company-ledger quantity against warehouse and unassigned movement balances, flags negative location balances, reconciles FIFO remaining layers to movement quantities by location and in total, and compares confirmed/invoiced sales reservations with on-hand stock. The response exposes the individual checks and a combined integrity result; it is diagnostic evidence, not a substitute for physical stock counts or lot/serial/expiry controls.
- Manufacturing overhead WIP debit lines now carry the same linked project grant dimension as overhead absorption expense, closing a dimension mismatch that could cause grant-attributed work orders to fail GL validation or lose grant traceability.
- Project task closeout now shares the same PostgreSQL advisory lock as timesheet submission and approval, so the pending-timesheet check is atomic against concurrent time entry. A task cannot be closed while unapproved timesheets remain; the PostgreSQL acceptance test exercises the block and approval-before-close sequence.
- Manufacturing WIP reconciliation now validates project and grant dimensions across each linked source/absorption journal line against the work order's current project assignment. A PostgreSQL regression deliberately removes a project dimension from the overhead WIP line and verifies that the reconciliation becomes unreconciled.
- Supplier performance now incorporates independently recorded goods-receipt acceptance decisions where available. It reports receipt-line evidence coverage, accepted/rejected quantities and rejection rate, while explicitly withholding a quality score when evidence is incomplete. This reuses the existing public-sector acceptance register and does not imply universal inspection coverage for every commercial receipt.
- Procurement lifecycle reconciliation now compares PO-line ordered/received quantities with GRN lines, reconciles each GRN's item quantities to inventory movements, checks PO lifecycle status against receipt progress, and flags posted inventory AP invoice quantities that exceed goods received. Quantity comparisons use inventory precision rather than monetary tolerance.


## Integrated five-workstream extension — 21 December 2026

- Inventory count acceptance now includes independent physical capture, atomic variance postings, serial identity and lot/source-movement traceability. Sales and production issues reject tracked quantities whose expiry date is earlier than the issue date; expired material remains available for a controlled supplier return or adjustment/disposal path. Positive variances for already-known tracked lots, FEFO policy and quarantine/alert workflows remain open.
- Supplier returns are persisted against exact goods-receipt lines and original inventory movement IDs. Posting is serialized by purchase order, checks net unreturned and unbilled quantities, blocks returns that conflict with posted AP invoice quantities, reverses FIFO source layers and fails closed for AVCO receipt-price differences pending a controlled PPV treatment. Full-GRN reversal and rollback acceptance exist; multi-line same-item and concurrent return races still need explicit PostgreSQL tests.
- Manufacturing remains incomplete. BOM/work-order release, material issue, absorption, finished-goods receipt and WIP reconciliation exist, but no persisted routing/work-centre/operation schedule or finite capacity model exists. Operation-level inspections, accepted/rejected quantities, scrap and rework dispositions, residual WIP and standard/actual variance journals are still required before partial production completion can be enabled.
- Fixed-asset component allocation now transfers a proportional share of gross acquisition cost, accumulated depreciation and cumulative asset-specific revaluation surplus. The revaluation surplus transfer is posted between the parent and component category equity accounts, and the component subledger carries the same allocation. Migration 20261221150000_AddComponentRevaluationSurplusAllocation adds the evidence amount; PostgreSQL acceptance checks proportional OCI/equity transfer and journal balance. Impairment and post-allocation lifecycle reconciliation remain open.
- Project delivery now includes resource planning, milestone-to-AR billing, source-bound project cost journals and a closeout evidence register. Closeout checks approved timesheets, project inventory issues and project-linked AP invoices for missing project-cost journals, in addition to tasks, resource plans, unbilled milestones and unreconciled journals.
- Exact-head verification remains mandatory. The current changes supersede earlier CI runs; do not merge until backend/PostgreSQL, frontend/browser, migration drift/clean install/rollback, RLS and tenant/permission negative paths pass on the final branch head.


## Follow-up audit — 23 December 2026 (verification pending)

The current branch already contains manufacturing execution, quality, scrap, rework and variance records and tests; project resource plans, milestone billing, source cost journals and closeout; and fixed-asset component allocation and impairment. These must be assessed against their actual acceptance results rather than rebuilt from the older backlog description.

- Corrected duplicate fixed-asset surplus variable and invalid inventory-movement test seed properties.
- Reconciled the EF snapshot to the inventory-movement dimension model and configured the existing unique project-cost source index in the model. The previous CI drift probe proposed moving four dimension columns from GoodsReceiptLines to InventoryMovements and recreating the source index; the inventory migration already adds the movement columns. No destructive drop of historical GRN columns was added.
- Added a concurrent supplier-return posting regression and reload of the return header after the PO lock to avoid stale status.
- Added a locked inventory count snapshot check and regression for intervening stock movements.
- Latest changes are not yet verified by an exact-head successful CI run. Browser, migration and tenant-isolation acceptance remain mandatory. Review the actual remaining feature gaps after verification; do not treat older scope lists as proof of missing implementation.

- Physical-count acceptance now also exercises a positive variance against an existing tracked lot, not only the creation of new lot/serial identities. The regression verifies the existing lot quantity is increased on the same traceability balance and that the aggregate inventory ledger and posting journals reconcile.
- Project resource-plan completion now reconciles each resource type to its source evidence: Employee hours/cost to approved project timesheets and the approved plan rate; InventoryItem quantities/cost to project-tagged stock issues for the planned item, warehouse and dates (excluding supplier returns); Vendor quantities/cost to project-linked goods receipts net of posted supplier returns. PostgreSQL acceptance now rejects unsupported employee, inventory and vendor actuals before accepting the evidenced values. This latest regression set remains pending exact-head CI.
- Fixed-asset component allocation acceptance now follows the posted allocation into the next monthly depreciation run, asserting that the parent and each component receive their own depreciation entries and that the grouped journal is posted. These additions await exact-head CI and are not yet marked passed.

- 

Project closeout also excludes a linked GL cost journal when a posted reversal references it, even if a legacy/inconsistent original journal row still carries `Posted` status. PostgreSQL regression coverage asserts the reversed source is omitted from actual cost and remains a closeout blocker until reconciled.
Project closeout actual-cost totals now sum only source records backed by a verified posted, unreversed GL journal. Orphaned or otherwise unreconciled `ProjectCostJournal` rows remain blockers but no longer inflate reported actual cost. Added a PostgreSQL regression asserting the blocked closeout excludes an orphaned journal amount. Exact-head CI is still required.


Additional acceptance hardening (23 Dec 2026): project closeout excludes a cost journal when a posted GL reversal references it, including legacy rows whose original status remains `Posted`; a PostgreSQL regression verifies exclusion from actual cost and a reconciliation blocker. Fixed-asset component allocation posting now refreshes every allocation row after acquiring the parent-asset transaction lock. Its PostgreSQL acceptance test races eight independent posting contexts and requires exactly one successful batch post, protecting asset balances and GL from duplicate concurrent posting.


Inventory traceability acceptance (23 Dec 2026): warehouse transfers now reconcile tracked source balances to the source movement ledger, move lot quantities deterministically while preserving expiry and lot identity, and relocate unique serial records rather than duplicating serials. A PostgreSQL regression verifies partial lot transfers across expiry dates and a serial transfer; mismatched or incomplete source traceability fails closed.

Inventory FEFO acceptance (23 Dec 2026): expiry-tracked, non-serial issues now select eligible physical lot balances by earliest expiry date, then stable receipt identity; expired and missing-expiry balances are excluded or fail closed. This physical selection is kept separate from FIFO cost-layer consumption. Added PostgreSQL acceptance with two unexpired lots whose expiry order differs from receipt order plus an expired lot; it asserts FEFO quantity movement, FIFO valuation, expired-lot preservation, and journal totals. Exact-head CI is pending.

## AP three-way-match lifecycle hardening (2026-12-23)

- Discrepancy evaluation during invoice posting now saves the match outcome and returns the still-Draft invoice from the transaction. It no longer saves and then throws, which previously rolled back the discrepancy evidence. The API returns HTTP 409 with invoice id, match status, notes and paymentAllowed=false; no AP journal or commitment realisation is created.
- AP invoice lines now carry nullable PurchaseOrderLineId with a restrictive FK and index. The create contract accepts PurchaseOrderLineId; it auto-resolves only when an inventory item maps to exactly one PO line. Duplicate-item PO lines require explicit line attribution. Legacy invoice lines are resolved only where unambiguous; ambiguous legacy lines block matching rather than being blended.
- Three-way matching accumulates quantities per PO line and compares every invoice line price independently to that PO line's contractual unit price. It no longer uses a weighted average across same-item PO lines.
- Match evaluation, invoice posting and overrides use consistent transaction-scoped invoice/PO advisory locks. Override reloads the invoice after lock acquisition, requires Draft + current Discrepancy, checks approval authority, and permits only one competing reviewer to succeed.
- An override is bound to the exact discrepancy notes reviewed. If PO/receipt/invoice evidence changes before posting, the override is invalidated and the invoice remains Draft/Discrepancy for renewed review.
- PostgreSQL acceptance tests cover duplicate-item lines whose average price would conceal two opposite variances, persisted discrepancy with no journal, competing overrides, and stale-override invalidation. Exact-head CI remains the acceptance gate; do not mark this workstream closed until backend, migration and frontend jobs pass.
