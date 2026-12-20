# PR #131 overlap audit and current-main gap work

Baseline: current main at the start of this work; candidate: `a705d52206ec2cfd308d7b76b1255a5f32349882`. PR #131 was closed without merge. The candidate is a historical snapshot, not a safe integration branch.

## Full changed-file comparison

The PR changed 22 paths. All five touched frontend module pages are byte-identical to current main: Inventory, Manufacturing, Supply Chain, Fixed Assets and Projects. `InventoryController`, `FixedAssetsController`, `FixedAssetService` and `TenantSessionRuntimeRoleIntegrationTests` are also byte-identical. The README and readiness tracker are historical snapshots and must not replace current documentation.

For the changed API/service files, method-surface comparison found no candidate-only methods. Current main has additional capabilities absent from the candidate:
- Manufacturing: `GetWorkOrderWipReconciliation`, `WorkOrderWipReconciliation`, `GetWipReconciliationAsync`, configured-account resolution and associated negative-path tests.
- Projects: approved-timesheet payroll labour allocation and reconciliation, direct project journal attribution and additional concurrency/negative tests.
- Supply Chain: procurement lifecycle reconciliation and its source-to-ledger controls.
- AP: invoice reversal control now present in main.
- Inventory: current main includes project/fund-centre/grant dimensions and later source-to-ledger integration not present in the historical candidate.

The candidate's service files are materially shorter than current main. No old service/controller/test file is to be copied wholesale. The current main branch contains the accepted evolution and must remain the integration base.

## Functional gaps confirmed in current main

The current readiness tracker explicitly identifies these remaining areas; each requires implementation plus acceptance, not a UI-only assertion.

| Area | Confirmed remaining capability |
|---|---|
| Inventory | Warehouse-specific availability/valuation, controlled transfers, stock counts, controlled adjustments and returns, reservations, lot/serial/expiry tracking, movement reversal and stock/valuation/GL reconciliation. |
| Manufacturing | Work centres/routings, capacity/scheduling, source-backed labour and overhead, scrap/rework, quality inspection, production variance and WIP roll-forward/closeout. WIP and labour/overhead absorption postings exist but do not complete the full production lifecycle. |
| Supply Chain | Supplier performance/qualification, sourcing/tender-to-PO linkage, contract lifecycle, controlled PO change orders, supplier returns, GRN register/reversal, AP discrepancy resolution and complete three-way-match exceptions. |
| Fixed Assets | Downward revaluation reversal after surplus exhaustion, component accounting, impairment integration, physical verification and full acquisition-to-disposal subledger reconciliation. Impairment measurement exists as a bounded engine slice, not complete asset workflow integration. |
| Projects | Resource planning, milestone billing, project cost journals, task dependencies, project closeout, project commitments/payment/reversal reporting and complete project WIP roll-forward. Payroll labour allocation and direct project journal tagging are already present in main and must be preserved. |

## Confirmed defect and implemented correction on this branch

Current `InventoryService.IssueAsync` previously compared a warehouse-directed issue against the company-wide denormalised item quantity. Its FIFO consumer also selected layers across all warehouses. This could permit a warehouse to issue stock held elsewhere and consume the wrong warehouse's FIFO costs.

Changes on this audit branch:
- Warehouse-directed issues now calculate available quantity from that warehouse's signed movement ledger and fail closed when insufficient.
- FIFO consumption is constrained to the selected warehouse and deterministically ordered by receipt date and layer ID.
- Added a warehouse balance API that calculates signed movement quantity, FIFO layer value or AVCO value, flags layer/cost exceptions and discloses unallocated opening quantity rather than silently assigning it to a warehouse.
- Added an atomic two-leg warehouse transfer API/service. Transfers preserve FIFO layer costs, leave company-wide quantity and valuation unchanged, and do not create artificial P&L postings.
- Inventory UI now exposes warehouse balances, unallocated opening quantity and controlled transfers.
- Added PostgreSQL regression tests for cross-warehouse over-issue rejection and FIFO transfer layer preservation.

## Verification state and next engineering gates

The above implementation is committed on `audit/module-gap-integration-131`. Tests have been authored but have not yet been executed on the exact branch head. Do not call this accepted until backend build/tests, PostgreSQL tests, migration verification, frontend build/lint and authenticated browser acceptance pass on the exact final SHA.

Continue with stock count and reservation/lot controls; manufacturing routing/capacity/quality/variance; supplier/GRN/PO change and return lifecycle; fixed-asset components/verification/revaluation reversal and reconciliation; and project dependencies/milestones/cost/closeout. Keep each increment integrated with tenant scoping, permission checks, audit evidence, source-to-ledger reconciliation and negative PostgreSQL acceptance. Do not import the historical PR branch wholesale.
