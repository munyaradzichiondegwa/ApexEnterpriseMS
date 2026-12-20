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
| Supply Chain | Vendor eligibility and maker-checker; prequalification and regulated sourcing/tender lifecycle; PO approvals; GRN and partial receipt; PO change orders; contract/payment milestones; AP/GRNI clearing; procurement lifecycle reconciliation. | Source-derived supplier delivery/fill-rate performance was not exposed. Supplier returns and controlled GRN reversal remain. Expand exception evidence for price/quantity/tax disputes and payment/accrual reversals; do not duplicate existing tender/prequalification/change-order functionality. |
| Fixed Assets | Asset register, category accounts, depreciation, disposal, revaluation, IAS 36 impairment assessment/approval/posting, asset tags and physical verification batches/scans. | Revaluation decreases currently debit the revaluation reserve without limiting the debit to available reserve or routing excess to P&L. ParentAssetId exists but component registration/depreciation hierarchy is not a complete user workflow. Full acquisition/depreciation/impairment/revaluation/disposal reconciliation and acceptance remain. |
| Projects | Project/task/timesheet lifecycle; maker-checker approval; payroll labour allocation; project WIP and project-to-GL bridges; budget-to-actual; project/grant/cost-centre validation. | Resource capacity/availability planning, milestone-based billing, task dependencies, project closeout and complete project-cost journal coverage remain. |
| CRM & Sales touched by the candidate service | Lead progression, sales order and invoice conversion exist in the service layer. | Complete operational pipeline UI, quotation lifecycle, fulfilment/delivery, returns and end-to-end sales/inventory/AR acceptance remain. |

## Changes made on the current audit branch

1. Warehouse-specific issues now calculate availability from that warehouse's movements. FIFO issues consume only that warehouse's FIFO layers. AVCO issues use that warehouse's movement-derived weighted cost instead of the company-wide average.
2. Added a company-scoped warehouse balance endpoint exposing quantity, movement-derived value and unit cost.
3. Added an atomic inter-warehouse transfer workflow. FIFO source layers are consumed and equivalent cost layers created in the destination; company quantity is unchanged; a balanced zero-net inventory GL journal preserves the accounting audit trail.
4. Added PostgreSQL acceptance for cross-warehouse issue rejection, correct local FIFO/AVCO costing, FIFO layer transfer, unchanged company quantity and balanced GL posting.
5. Added a supplier performance snapshot endpoint based on approved PO quantities, actual GRN receipt dates, on-time delivery and fill-rate measures. This is explicitly a derived operational measure, not a persisted vendor rating or independent qualification decision.

## Verification state

The latest exact-head GitHub Actions run must pass backend build and PostgreSQL tests, migrations/drift/recovery, frontend and browser checks. No migration was added for this increment. This audit does not claim that the remaining module gaps are closed, that the PR is merge-ready, or that production deployment is authorised.
