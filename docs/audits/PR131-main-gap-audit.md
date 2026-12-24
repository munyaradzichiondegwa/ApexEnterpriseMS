# PR #131 — full mainline gap audit

**Audit baseline:** `main` at `5ea1bc948fec691eed41d88c0c4d99130104a83f`  
**Candidate reviewed:** `a705d52206ec2cfd308d7b76b1255a5f32349882`  
**Candidate state:** PR #131 is closed without merge; comparison is 94 commits ahead and 2,138 behind, diverged from merge base `00b14ed1490d48e2b81c2f20fa8174fad4771271`.

## Merge decision

Do not merge or cherry-pick the old branch wholesale. The 22 changed paths were compared with current main. Its controller/service method inventory contains no candidate-only public workflow method in the reviewed Inventory, Manufacturing, Supply Chain, Fixed Assets or Projects services/controllers. Current main has subsequently added stronger controls and reconciliations, including manufacturing WIP reconciliation, project payroll allocation, procurement lifecycle reconciliation, AP reversal safeguards, and tenant/company isolation. The five module pages are already present in current main. The old branch is therefore an implementation reference, not a safe integration base.

## Capability-by-capability findings

| Area | Already present in current main | Verified remaining gap |
|---|---|---|
| Inventory | FIFO/AVCO receipts and issues; cost layers; company-scoped GL posting; warehouse and movement records; GRN/GRNI/PPV accounting mappings; procurement and manufacturing bridges. | Warehouse issue validation previously used company-wide quantity and FIFO layers across warehouses. Warehouse stock reporting and atomic inter-warehouse transfer were missing. Counts, controlled adjustment approval, returns, reservations, lot/serial/expiry, reversal and full count-to-GL acceptance remain. |
| Manufacturing | BOM versioning/activation; work-order release/completion; transactional material issues; labour/overhead absorption to WIP; finished-goods receipt; project/grant attribution; WIP-to-ledger reconciliation with exceptions. | Work centres, routings, finite capacity/scheduling, operation-level actuals, quality inspection/holds, scrap/rework and production variance controls remain. |
| Supply Chain | Vendor eligibility and maker-checker; prequalification and regulated sourcing/tender lifecycle; PO approvals; GRN and partial receipt; PO change orders; contract/payment milestones; AP/GRNI clearing; procurement lifecycle reconciliation. | A source-derived supplier delivery/fill-rate performance service, API and vendor dashboard have now been added, with PostgreSQL coverage including future-receipt as-of boundaries. This is an operational snapshot, not a persisted rating or independent qualification decision. Supplier returns and controlled GRN reversal remain. Expand exception evidence for price/quantity/tax disputes and payment/accrual reversals; do not duplicate existing tender/prequalification/change-order functionality. |
| Fixed Assets | Asset register, category accounts, depreciation, disposal, revaluation, IAS 36 impairment assessment/approval/posting, asset tags and physical verification batches/scans. | Revaluation decreases currently debit the revaluation reserve without limiting the debit to available reserve or routing excess to P&L. Component parent and unique physical asset-tag capture have now been added to registration and the asset workspace. Full component roll-up, downward revaluation loss treatment after reserve exhaustion, and acquisition/depreciation/impairment/revaluation/disposal reconciliation remain. Impairment posting and physical verification batch/scan workflows already exist in main. |
| Projects | Project/task/timesheet lifecycle; maker-checker approval; payroll labour allocation; project WIP and project-to-GL bridges; budget-to-actual; project/grant/cost-centre validation. | Task-level resource planning from task budgets and approved/pending timesheets has now been added to the Project service, API, UI and PostgreSQL tests. Full resource capacity/availability planning, milestone-based billing, task dependencies, project closeout and complete project-cost journal coverage remain. |
| CRM & Sales touched by the candidate service | Lead progression, sales order and invoice conversion exist in the service layer. | Complete operational pipeline UI, quotation lifecycle, fulfilment/delivery, returns and end-to-end sales/inventory/AR acceptance remain. |

## Changes made on the current audit branch

1. Warehouse-specific issues now calculate availability from that warehouse's movements. FIFO issues consume only that warehouse's FIFO layers. AVCO issues use that warehouse's movement-derived weighted cost instead of the company-wide average.
2. Added a company-scoped warehouse balance endpoint exposing quantity, movement-derived value and unit cost.
3. Added an atomic inter-warehouse transfer workflow. FIFO source layers are consumed and equivalent cost layers created in the destination; company quantity is unchanged; a balanced zero-net inventory GL journal preserves the accounting audit trail.
4. Added PostgreSQL acceptance for cross-warehouse issue rejection, correct local FIFO/AVCO costing, FIFO layer transfer, unchanged company quantity and balanced GL posting.
5. Added a supplier performance snapshot service/API/dashboard based on approved PO quantities and actual GRN receipt dates, with as-of-date handling and positive PostgreSQL acceptance. This is explicitly a derived operational measure, not a persisted vendor rating or independent qualification decision.
6. Added fixed-asset component-parent registration and unique company-scoped physical tag capture, with positive, duplicate-tag and foreign-parent PostgreSQL acceptance.
7. Added task-level project resource planning from task budgets and approved/pending timesheets, exposed it in the Projects workspace, and added tenant-scope PostgreSQL acceptance.

## Verification state

The exact-head run at commit `4497df0a71fdab6cda937bfe11824d8fff55f79c` passed backend build and all 1,052 PostgreSQL/unit tests, migrations/drift/recovery, frontend and browser checks. Subsequent component/tag, supplier as-of, inventory UI and tracker changes have been added after that run and require a fresh exact-head verification. No migration was added. This audit does not claim that the remaining module gaps are closed, that the PR is merge-ready, or that production deployment is authorised.
