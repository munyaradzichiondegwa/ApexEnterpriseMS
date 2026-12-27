## 27 December 2026 — Fixed-asset physical verification

- PR #160 merged at `06aead15aff3c106df823e3944a764131f19c2bc`. Physical verification now exposes company-scoped batch creation, scanning and completion through the API and Fixed Assets workspace. Unknown tags are classified as unregistered; duplicate scans are rejected and completion is derived from immutable audit evidence.
- Exact-head CI [run 7515](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/52027389852) passed backend/PostgreSQL, frontend and migration/hardening jobs at `0c726bd8ad401c40985fa127179aef2c9b696f44`; Vercel reported success. The previous public-sector regression assertion was corrected before this run.
- This closes the physical-verification workflow for the tested scope, not full fixed-asset subledger reconciliation, component accounting, impairment integration or production acceptance. Mainline post-merge CI remains to be verified.

---

# 25 December 2026 — Post-merge status reconciliation

This entry supersedes earlier status statements below wherever they conflict with the current GitHub PR state. Historical sections are retained as an audit trail and should not be read as current status without checking the referenced PR and commit.

- **PR #146 — CRM and Sales lifecycle controls:** merged to `main` at `ada26ec24da5a6ffa6e315698f85ae8c04263665`. Its current PR description records the CRM lead-progression and sales-order cancellation controls. The remaining CRM/Sales scope in that description—quotation/version/approval, delivery-note evidence, customer-return and inspection/disposition, source-linked AR credit-note and inventory/COGS/VAT reversals, and full browser/tenant/permission acceptance—must remain tracked until independently evidenced; do not infer completion from the merge alone.
- **PR #156 — fixed-asset tag registration:** merged at `ccf22f4ba1168c92a9622bb6b68c48d61a92c365`. Tag capture, normalization, company-scoped uniqueness, register display and PostgreSQL regression coverage are in main.
- **PR #157 — README reconciliation and documentation-drift prevention:** merged at `aab55fe73842e8705e68c0c780ce529f0b3e45a3`. README feature/configuration/security/deployment descriptions were reconciled against mainline evidence; `.github/PULL_REQUEST_TEMPLATE.md` now requires each feature PR to review affected README sections and acceptance boundaries.
- **Current open inventory candidates:** PR #143 and PR #145 remain open drafts with old baselines and are not merge-ready. Their changes must be compared file-by-file with current main. Do not merge either branch wholesale or count their historical CI as current acceptance. Port only a demonstrated missing behaviour into a fresh main-based branch and add exact-head PostgreSQL/frontend/browser tests.
- **Current release/production gates below remain open unless separately supported by fresh, target-specific evidence.** CI fixtures, merged code and documentation procedures do not establish production tenant isolation, provider connectivity, statutory certification, live deployment controls or production recovery acceptance.

---

# 25 December 2026 — Dashboard permission-aware navigation correction

- Executive dashboard destination links now follow the same module permissions as the sidebar: AR and AP ageing links require their respective read permissions; Cash & Bank, General Ledger, audit/reconciliation/governance, period close and integrations destinations are shown only when the user has the owning module permission.
- Controls-only dashboard keeps its permitted controls workspaces and period-close access, while financial-report-only and controls-only roles no longer see links to modules they cannot open. Financial summary data remains gated separately by `reports.financial.read`; these UI checks do not replace API authorization.
- Added Playwright assertions for financial-only and controls-only roles, including hidden inaccessible destinations and visible controls destinations.
- **Verification:** the preceding exact head `0f2ccbc5633b88b68022cad653117c311149dcea` passed all three CI jobs (backend/PostgreSQL, migrations, frontend). The dashboard-navigation correction is newer; exact-head CI is required before acceptance. PR #146 remains draft/unmerged; no production deployment or migration is claimed.

---

# 25 December 2026 — AP supplier/procurement identity crosswalk engineering

- Added an explicit AP Supplier → procurement Vendor identity link. No matching by name, code, tax number or coincident GUID is performed. The link records the acting user, UTC timestamp, reason and external evidence reference.
- The database migrations add a same-company vendor FK, a company-scoped unique index (one AP supplier per procurement vendor), and a trigger requiring complete evidence and preventing changes/removal after a link is established from the first migration. The follow-up hardening migration preserves the safe trigger when rolled back; the initial migration and its rollback path now also retain the immutability guard. Cross-company, duplicate, missing-evidence, unlink and remap attempts have PostgreSQL integration coverage.
- Added AP API candidate discovery and an audited link command. The AP supplier workspace now exposes candidate selection and requires a reason and evidence reference before recording the immutable link.
- New PO-linked AP invoice capture, supplier-return AP credit-note creation and credit-note posting now require the AP supplier's explicit crosswalk to match the exact source PO vendor. Procurement lifecycle reconciliation reports a missing or mismatched crosswalk for credit-note sources. Regression tests prove that PO invoice and credit-note creation are blocked until the mapping is recorded; the AP entry screen also prevents selecting an unmapped supplier for a PO invoice.
- Migration inventory now records 110 migration IDs across 109 migration source files; both supplier crosswalk migration source hashes are current and both new IDs are marked unrecorded (not applied to production). The compiled EF migration assembly and clean migration/recovery pipeline still need to pass on the new exact head.
- **Verification status: pending.** The immediately preceding head aa67242dd85095ddd6267a1aadad9fed665e51e6 passed all three CI jobs, but the crosswalk changes in this section are newer and are not covered by that run. Do not treat the preceding green run as verification of this increment.
- PR #146 remains draft and unmerged. Its branch has now been synchronised with main using a two-parent merge commit that retained the branch's more complete customer-return implementation; the current comparison is 380 commits ahead and zero behind, and GitHub reports the PR mergeable. No production migration or data has been changed.

---

## AP invoice reversal engineering increment — 18 December 2026

- Implemented a permission-protected reversal command for unpaid posted AP invoices. It serializes requests by company/invoice, also takes the AP settlement lock, and uses the existing atomic GL journal reversal. The original invoice and original journal reference are retained; separate compensating-journal, actor, timestamp and reason fields are persisted, and the source invoice is marked Cancelled.
- Supplier payment allocations and AP settlement-component allocations block reversal. The command also checks the expected unpaid balance before posting the compensating journal. VAT/WHT invoice tax-component source records are not deleted or rewritten.
- For PO-linked public-sector invoices, the same database transaction appends a RealisationReversed commitment-ledger event against the exact AP source reference and restores the commitment aggregate. The signed negative RealisedAmountDelta is permitted by the revised database check constraint; original events remain immutable. A fully realised commitment is reopened when a source invoice is reversed.
- Added PostgreSQL race/duplicate and payment-allocation guard assertions, authenticated API endpoint acceptance, and Playwright AP-register interaction coverage. These are implementation tests only until exact-head CI passes.
- Added migration 20261218210000_AddApInvoiceReversalEvidence; migration inventory records 75 IDs / 74 source files. Production migration history and production data have not been changed.
- **Verification status: pending.** Exact-head backend/PostgreSQL, migration clean-install/rollback/reapply, frontend typecheck/build, authenticated API and Playwright runs must pass before this work is accepted. No merge or production release is claimed.

# Mainline and production release verification — 18 December 2026

**Current verified state (supersedes older release-status statements below where they conflict):**

- **Mainline and CI:** the current application-code baseline is merge commit `b297b5b98a72d8bf5b2580ce5ccdaa7f05ccbc5e`; later commits in this release-status pass change documentation only. The code changes for the current accepted scope are merged: Payroll & HR PR #127 (`8dd88b46fd4c84b8b32f154a7039e47426270cac`), AP/AR PR #129 (`4c2734fe8a93d86de7f8a61be286e4bb2973fc02`), and GL/Financial Period Close PR #130 (`b297b5b98a72d8bf5b2580ce5ccdaa7f05ccbc5e`). Mainline workflow [#50151186176](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50151186176) completed successfully; backend/PostgreSQL, frontend, and migration/hardening jobs all passed. Payroll exact-head verification is recorded in [#50046442464](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50046442464); AP/AR post-merge verification in [#50135036779](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50135036779); GL final-head verification in [#50149039663](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50149039663).
- **Frontend deployment:** Vercel reported **success** for application-source-equivalent mainline commit `2b1bf305947a632a8e9068013b0bbbd880be281d`, so the earlier Free-plan build-rate-limit failure is no longer the application-code blocker. The subsequent documentation-only README/status commits have a new Vercel build pending at this checkpoint; no application source changed. Neither status replaces authenticated end-to-end browser acceptance; the public app could not be independently opened from this verification session.
- **Render API:** service `ApexEnterpriseMS` remains on the existing Free plan; deployment `dep-dci4dds0916s73964u20` for commit `b297b5b98a72d8bf5b2580ce5ccdaa7f05ccbc5e` reports **live**. Service configuration reports `/health/ready` and is currently not suspended. Earlier logs showed normal HTTP 200 readiness responses followed by application shutdown and a database connection error when the Neon compute entered its expected Free-plan idle/suspended state. A fresh external cold-start/API/database-reconnection smoke test remains outstanding; the endpoint could not be independently reached from this session.
- **Neon:** project `apexerp-ms` remains on Free, PostgreSQL 18, autoscaling 0.25–2 CU, with the plan-default idle suspension behaviour and six-hour history retention. The status page reports operational with no open incident. Scale-to-zero is expected Free-plan behaviour, not evidence of data loss. The managed migration workflow previously completed its guarded checks and encrypted preflight backup; 66 EF migrations were reported applied with no pending migration at that checkpoint. Reconfirm schema parity during the next live release check.
- **Production RLS and tenant baseline:** the latest detailed production evidence (16 December) records RLS enabled and forced on 163/164 public base tables (Neon-managed PostGIS `spatial_ref_sys` is the exception), 161 policies, forced-RLS default-deny treatment for migration history/signing-key storage, and the least-privilege direct-login `apex_app` role. Four companies had distinct tenant assignments and all 118 foreign keys were validated. These are the last recorded production measurements, not a fresh 18 December live re-test. Authenticated tenant A/B API acceptance, cross-tenant identifier denial, company switching without tenant switching, and populated child-table parent-integrity writes remain open.
- **Recovery and operations:** an encrypted logical-backup/isolated-restore rehearsal recorded 67 seconds backup-age RPO, 1 second restore duration and 64 seconds end-to-end RTO. These are rehearsal measurements, not owner-approved objectives. Neon Free PITR was not exercised; its available history is six hours with a 1 GiB change-history limit, and automatic snapshots are unavailable on this plan. Owner-approved RPO/RTO, a target-environment Neon recovery/PITR exercise, independent recovery sign-off, monitoring/alert delivery, and retention/erasure evidence remain open. The external tenant-lifecycle worker remains unconfigured.
- **Deployment-control finding:** Render currently reports provider-side `autoDeploy=yes` for pushes to `main`. The managed-host workflow is designed to require signed acceptance evidence and environment approval. Verify that provider-side automatic deployments cannot bypass that gate before treating the release process as controlled.
- **Open pull-request hygiene:** an audit found older open PRs that must be reconciled before any further merge. PR #105's PostgreSQL 16 `SET TRUE` runtime-role grant is already present in the mainline provisioning script; PR #58's JournalLine parent-scope query filter is already present in the mainline DbContext. Confirm the remaining test/migration deltas and close or rebase these stale PRs rather than merging duplicates. PR #59 still needs a direct comparison against the current connection-string normalizer to prove malformed PostgreSQL URI rejection and secret-safe errors. PRs #96 and #97 are older deployment-documentation branches superseded by the current tracker/README. PR #53 has already merged the consolidated procurement lifecycle and Section 69 file governance; older open procurement PR #29 and stacked PRs #34–51 must be diffed against that merge and current main, with only genuinely missing changes independently tested and ported. Do not merge the stale stacked branches as-is. No hosting-plan upgrade was made.
- **Accounting boundary:** GL, chart-of-accounts/journal lifecycle, monthly close, fiscal-year close logic and opening-balance continuity passed the recorded acceptance suite. No production fiscal-year close, retained-earnings mapping selection, final-period permanent lock, or production financial-data mutation has been performed. Those actions require the actual company's fiscal-year settings, approved active/postable retained-earnings account, complete close evidence and independent sign-offs. Production RLS policy changes, if needed, remain separately controlled; the recorded baseline already has RLS enabled.
- **Provider-dependent scope:** the external tenant-lifecycle worker, PRAZ/e-GP, statutory identity/signatures, performance-security issuer verification, external DMS/notifications, payment-provider disbursement, provider-specific payment rails, authoritative FX and independent retention/erasure remain provider-dependent gates. Keep them explicitly deferred; their absence must not disable unrelated core ERP workflows.

## Integrated module engineering batch — 18 December 2026

**Status: implementation candidate identified; exact source-head CI passed; integration is blocked by branch divergence and merge conflicts. No module is marked complete by this record.**

- Opened draft PR [#131](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/131) for the existing Inventory, Manufacturing, Supply Chain, Fixed Assets and Projects implementation branch.
- Exact source head: `a705d52206ec2cfd308d7b76b1255a5f32349882`.
- Source branch: `feature/inventory-manufacturing-procurement-workflows-20261216`.
- The recorded GitHub Actions run [#49700433497](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49700433497) passed all three jobs on that exact source head: backend build/unit/PostgreSQL integration tests; migration drift/clean install/hardening/boot; frontend typecheck/tests/build.
- The source branch is materially stale and diverged from current mainline. The comparison showed 94 commits ahead and 119 behind at the integration review; PR #131 currently reports `mergeable=false` and `mergeable_state=dirty`. The source branch therefore must be rebased/reconciled before its tests can count as current-mainline acceptance. Do not force-merge or replace current files from the stale branch.
- Vercel status on the source head reports a Free-plan build-rate-limit failure. This does not invalidate the three successful GitHub Actions jobs, but frontend provider deployment and authenticated browser acceptance remain unproven.
- The implementation candidate includes changes to Inventory, Manufacturing, Supply Chain, Fixed Assets and Projects controllers/services/UI, plus manufacturing, projects/fixed-assets and supply-chain tests. Its previous audit identified the following gaps that remain outside the accepted scope: warehouse-specific balances and transfers; stock counts, adjustments, returns, reservations and lot/serial/expiry controls; manufacturing work centres/routings, capacity/scheduling, WIP, absorption policy, scrap/rework, quality and variance analysis; supplier performance/qualification, sourcing-to-PO, GRN register/reversal, supplier returns and complete three-way-match exceptions; fixed-asset component accounting, impairment, physical verification and complete subledger reconciliation; project resource planning, milestone billing, project-cost journals, task dependencies and closeout.
- The PR remains draft and unmerged. The current integration environment has no connected local development device, so a safe Git rebase/conflict-resolution and full local exact-mainline test run could not be performed in this pass. The next engineering action is to reconcile the branch against current mainline, preserve the accepted Payroll/AP/AR/GL/procurement implementations, then rerun the complete CI and authenticated browser acceptance on the rebased head.

**Completion rule:** this batch is not complete until PR #131 is reconciled, all merge conflicts are resolved without losing accepted mainline work, and backend/PostgreSQL, migrations, frontend and browser tests pass on the final rebased commit. The remaining module gaps above must be tracked as separate implementation increments and must not be marked complete from the current candidate.

---

## Consolidated outstanding work from the investigation

### Immediate production acceptance and release controls
1. Run an authenticated browser acceptance pass against the currently deployed Vercel frontend and live Render API: sign-in, session refresh, role-based navigation, key finance workflows, error handling and logout.
2. Run a fresh Render `/health/ready` request and authenticated API smoke test that proves Neon cold-start/reconnection after idle suspension; confirm the exact deployed backend commit and database schema parity.
3. Complete live tenant A/B reads and writes, cross-tenant ID denial, same-tenant company switching with target-company permissions, and child-row parent/company integrity through the public API. Recheck runtime-role RLS behaviour using the production API, not CI alone.
4. Reconcile Render/Vercel provider auto-deploy settings with the signed managed-host release workflow; require environment approvals and prove that a Git push cannot bypass the release gate.
5. Obtain owner-approved positive RPO/RTO objectives; run and independently review a real Neon backup/restore and available PITR/time-travel recovery exercise, verify the six-hour history configuration, backup freshness, off-platform retention, monitoring alerts and secure-erasure evidence. Do not treat the previous rehearsal or synthetic CI fixtures as production PITR proof.
6. Configure and verify the tenant-lifecycle/operations worker and its protected credentials before representing automated backup, restore, offboarding or retention jobs as operational.
7. Keep production year-end close and permanent locking separate from code acceptance. Obtain the company's fiscal-year start/end, actual period statuses, approved retained-earnings mapping, final reconciliations, no-pending-journal evidence and independent approvals before executing the close and final lock.

### Module and workflow acceptance still required
- **Inventory:** warehouse-specific on-hand balances/valuation and transfers; stock counts; controlled adjustments and returns; reservations; lot/serial/expiry tracking; movement reversal; end-to-end reconciliation of stock, valuation and GL.
- **Manufacturing:** work centres/routings, capacity and production scheduling, WIP accounting, approved labour/overhead absorption, scrap/rework, quality inspection and production variance analysis.
- **Supply Chain/procurement operations:** supplier performance and qualification evidence; sourcing/tender-to-PO linkage; full contract lifecycle and exception handling; GRN register/reversal; supplier returns; AP discrepancy resolution; complete three-way-match exception handling.
- **Fixed Assets:** revaluation reversal where prior revaluation surplus is exhausted, component accounting, impairment integration, physical verification and full acquisition-to-disposal subledger reconciliation.
- **Projects:** resource planning, milestone billing, project-cost journals, task dependencies, 

Project closeout also excludes a linked GL cost journal when a posted reversal references it, even if a legacy/inconsistent original journal row still carries `Posted` status. PostgreSQL regression coverage asserts the reversed source is omitted from actual cost and remains a closeout blocker until reconciled.
project closeout and complete grant/cost-centre integration.
- **CRM & Sales:** customer pipeline/lead progression, quotations, order fulfilment, delivery, returns and end-to-end conversion/financial acceptance.
- **Payroll & HR extensions (core PR #127 scope is merged and verified):** policy-driven leave accrual, working-day/holiday calendars and leave-type balances; employee-level exception workbench and variance thresholds; off-cycle adjustments; controlled posted-payroll reversal/correction; certified current ZIMRA/NSSA filing layouts and direct authority transmission where supported. Existing schedules are management aids, not certified agency exports.
- **AP/AR extensions (PR #129 accepted and merged):** extend beyond accepted multi-invoice settlement into any remaining payment-run tax-component evidence, complex discrepancy resolution and provider-specific outbound/inbound payment certification; do not bypass existing fail-closed payment-run rules.
- **GL/Period Close (PR #130 accepted and merged):** complete production customer-specific configuration and controlled year-end close/lock only after the accounting evidence and approvals listed above; repeat exact-commit live verification after deployment.
- **Group, Public Sector, Tax, Reporting, Audit, Governance, Exceptions, Organisation and Platform Administration:** complete capability-by-capability UI/API/permission/audit/tenant-isolation/PostgreSQL/browser acceptance. Existing entities, services or endpoints alone do not establish module completion. This includes consolidation/elimination and intercompany lifecycle, public-sector budget and statutory schedules, tax calculations/filing evidence, framework-aware financial reporting/disclosures, governance approvals, exception resolution, organisation lifecycle and platform-admin control-plane separation.

### Procurement, statutory and external-provider gates
- Complete independent parsing of evaluation-report bytes and cryptographic verification of signatures/witness appointments; validate statutory windows, challenge standing/forum/fees, committee composition and contract-variation grounds/thresholds with qualified legal review.
- Validate official Zimbabwe holiday calendars before approval/use; the 2026 calendar remains draft until approved and no 2027 calendar is seeded without an authoritative notice. Complete any remaining prequalification and public-opening workflows against the approved calendar and statutory rules.
- Integrate live PRAZ/e-GP and notification providers with final delivery receipts; validate statutory identity/signatory/delegation externally; obtain issuer-verified performance-security evidence; add production third-party DMS adapters and deletion verification.
- Complete approved multi-currency FX conversion and rate provenance where authorised, including legacy PO denomination reconciliation; complete provider-backed payment disbursement. Keep unsupported currency paths fail-closed.
- Complete ZIMRA FDMS registered-device/key/API certification and any EcoCash, OneMoney, PayNow, ZimSwitch and bank-provider adapters only against current provider specifications and sandbox/production certification.
- Complete approved jurisdictional legal/accounting content and authoritative economic/objective code dictionaries, programme-performance measures and statutory government schedules. Do not present draft Zimbabwe 2026 content or unapproved jurisdiction profiles as legally certified.

**Completion rule:** each module or release gate is complete only when implementation, exact-commit backend/PostgreSQL tests, frontend build/tests, authenticated browser acceptance, permissions, audit evidence, tenant isolation, migration/recovery checks and production evidence applicable to that scope all pass. Deferred provider integrations must be labelled deferred, not silently counted as complete.

---
---

# GL and Financial Period Close engineering — 17 December 2026

**Status: GL and Financial Period Close engineering acceptance passed.** Implementation commit: `22d849951027545ec0a625254df2a08c94d3b065`. Latest documentation-inclusive PR #130 head: `baa31434b3f08d9eb85b594911636a66eec54f33`. Exact-head CI run [#50149039663](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50149039663) passed backend build and **697/697** unit/PostgreSQL integration tests (0 failed, 0 skipped), frontend typecheck/build and **65/65** unit tests, **10/10** Playwright browser tests, and migration drift/clean install/hardening/RLS prerequisite/API boot checks. No model drift or database migration was introduced. PR #130 is ready for review/merge; post-merge mainline verification remains required. No production fiscal-year close, period lock, production data/schema change or deployment was performed. The existing GL engine, journal workflow, period-close checklist and chart of accounts were extended, not replaced.

- Chart-of-accounts entry now validates account type, currency and same-company parent hierarchy; retained-earnings configuration cannot point to an inactive or non-postable account, and the configured destination cannot be deactivated or made non-postable.
- Exact period-end independent sign-off is required for AP, AR, Inventory, Fixed Assets, Payroll and Bank; bank certification must also be dated exactly at period end. The trial-balance check includes the full end date.
- Core integrity gates (balanced trial balance, no unposted journals, independently signed-off sub-ledger reconciliations, certified bank reconciliations, no critical exceptions and year-end close journal) are non-waivable. The full checklist is mandatory on every monthly close; an unset or false legacy `period.close.requireChecklist` setting cannot bypass it. Partial legacy checklists are backfilled with missing standard tasks while preserving existing evidence.
- Company fiscal-year start month drives monthly period preparation and year-end close. Missing monthly periods are created as Open; existing statuses/dates are preserved. Year-end close requires all 12 periods, the first 11 Closed/Locked, the final month Open, no pending journals and an explicitly configured active/postable Equity retained-earnings account.
- The year-end service posts the Income/Expense transfer through the existing ledger writer, with an idempotent fiscal-year reference. It refuses to close while prior-year P&L balances remain uncleared or account posting-source restrictions prohibit YearEnd postings. Once the transfer (or audited no-activity close) is recorded, all further postings, standard reversals and monthly reopen actions in that fiscal year are blocked. YearEnd transfer journals remain in the trial balance/balance sheet but are excluded from P&L, IFRS 18, segment and cash-flow operating activity. The final month is not automatically closed or locked; its close checklist, close and separate audited permanent lock remain explicit steps.
- Opening-balance verification reconstructs balance-sheet accounts from posted/reversed history before the next fiscal-year start and reports the net-debit difference; it does not create a duplicate opening journal.
- A dedicated Fiscal-year close workspace is linked from Period Close. PostgreSQL and Playwright regressions cover fiscal calendar preparation, profit transfer, idempotent retry, opening balance continuity, permissions and the period lifecycle.
- **Acceptance passed on `22d849951027545ec0a625254df2a08c94d3b065`:** backend build and 697/697 unit/PostgreSQL tests (0 failed, 0 skipped); frontend typecheck/build and 65/65 unit tests; 10/10 Playwright browser tests; migration drift, clean install, hardening and non-owner API boot. Run [#50147698907](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50147698907). The acceptance record documents detailed coverage. **Remaining:** exact-head CI for these documentation-only evidence updates, PR review/merge, and post-merge mainline verification. Production close/lock/deployment remain separate and have not occurred.
- No production schema/data/RLS mutation, production close action, production period lock, hosting-plan change or deployment is included.

See [GL and Period Close acceptance record](GL_PERIOD_CLOSE_ACCEPTANCE_2026-12-17.md).

---

# AP/AR post-merge closure — 17 December 2026

**AP/AR multi-invoice settlement scope: ACCEPTED AND MERGED.** This status supersedes earlier AP/AR entries in this tracker that describe PR #129 as open, unmerged, or awaiting exact-head CI.

- PR [#129](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/129) merged to `main` as `4c2734fe8a93d86de7f8a61be286e4bb2973fc02`.
- Exact PR-head run [#50133959216](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50133959216): backend/PostgreSQL, frontend/browser and migration/hardening jobs all passed.
- Post-merge mainline run [#50135036779](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50135036779): all three jobs passed. Playwright explicitly passed `e2e/ap-ar-settlement.spec.ts`; 5/5 browser tests passed.
- Managed Neon guarded workflow [#50135036681](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50135036681): encrypted preflight backup uploaded (artifact ID `17153369111`); guarded inventory confirmed 66/66 migrations present, PostGIS installed and four authoritative tenant assignments intact. No pending EF migration; `APPLY_RLS=false`, no RLS activation. Production readiness endpoint passed.
- Vercel remains blocked by the Free-plan deployment rate limit (retry in 24 hours). This is a frontend hosting deployment blocker, not a failed AP/AR test. No paid plan or upgrade was made.

**Closure boundary:** AP/AR settlement engineering and controlled verification are complete for the accepted scope. This does not assert that the frontend merge commit has deployed to Vercel. Production deployment remains a separate release action after the Free-plan quota permits it and the remaining release checks are satisfied. No AP/AR-specific production schema/data migration was applied.

---

## Multi-module operational workflow expansion — 17 December 2026

**Status: implementation committed on `feature/payroll-crm-grants-operational-workflows-20261217`; CI, browser acceptance and deployment remain pending.** This is a multi-module completion increment, not a declaration that Payroll, CRM, Grants or Cash & Bank are complete.

### Accounts Payable & Accounts Receivable
- AP UI now creates draft supplier invoices with supplier, currency/FX, expense account and optional tax-code detail; it exposes controlled posting with AP/VAT/WHT GL mappings.
- AP UI now records and lists bank-transfer payments allocated to a selected open supplier invoice. The existing API continues to enforce supplier holds, unresolved discrepancies, direct-payment limits and payment-run approval thresholds.
- AR UI now creates draft customer invoices with customer currency/FX, income account, tax code and VAT control mapping; it exposes permission-controlled GL posting and optional FDMS fiscalisation.
- AR UI now records and lists bank receipts allocated to an open customer invoice. Credit limits, receipt allocation and ledger posting remain enforced by the existing service/controller.
- Current invoice-entry screens expose one line per draft operation and one invoice allocation per direct payment/receipt; multi-line entry, multi-invoice settlement UX, advanced tax-component allocation and payment-run management remain further acceptance work.

### Payroll & HR
- Employee creation now validates unique company employee numbers, required identity/payroll fields, non-negative salary, active same-company department and currency.
- Department creation validates unique company name and same-company cost-centre assignment.
- Payroll period/currency/allowance validation is explicit; payroll generation is serialized by company, period and currency.
- Negative net pay is rejected instead of silently producing an invalid payroll result; allowances for inactive, foreign-company or different-currency employees are rejected.
- Approval and GL posting execute under a run-specific transaction lock. Payslip retrieval now verifies the payroll run and employee both belong to the selected company.
- Payroll UI exposes department and currency assignment, run register/detail, gross-to-net lines, payslip retrieval and six GL account mappings for approval/posting. Posting remains permission-controlled.

### CRM & Sales
- Sales-order creation validates an active same-company customer and active same-company inventory items, requires at least one line, positive quantity and non-negative price.
- Number generation, order confirmation, fulfilment, cancellation and invoice conversion are transaction-serialized. Only Draft orders can be confirmed; cancellation is restricted to Draft or Confirmed orders without an AR invoice or posted stock issue. Fulfilled/invoiced orders require controlled return and credit-note processing.
- Lead progression now enforces an explicit pipeline: New -> Contacted -> Qualified -> Won/Lost, with Lost -> Contacted as a deliberate re-opening path. Won is terminal; skipped/invalid transitions are rejected. Status changes and audit events commit atomically under a lead-scoped lock; repeated same-status requests are idempotent.
- Sales-order cancellation requires a reason, records it in the audit event, prevents cancellation after stock issue or invoice linkage, and releases a confirmed order's stock reservation without changing physical inventory.
- CRM UI exposes reason-coded cancellation for Draft and Confirmed orders alongside order confirmation, stock fulfilment and AR invoice conversion.
- Still open: quotation/quote versioning and approval, delivery-note and dispatch evidence, customer-return authorisation/receipt/inspection, return-to-inventory disposition, source-linked AR credit-note/VAT/COGS reversal, and complete end-to-end CRM browser/tenant/permission acceptance.

### Grants, Donors & NGO Management
- Grant setup validates donor, amount, date range, currency, indirect-cost rate and unique company grant number.
- Budget lines validate account ownership, amount and period uniqueness. Sub-awards require an active same-company grant and optional same-company vendor, and aggregate active sub-awards cannot exceed the award amount.
- Disbursements are serialized and cannot exceed the sub-award value. Beneficiary distributions require an active same-company grant and same-company beneficiary.
- Closeout requires a documented disposition for positive surplus and an independent user for final acknowledgement; the initiator cannot close their own checklist.
- Grants UI now surfaces budget-line maintenance, sub-award creation/register, disbursement recording, beneficiary distribution, closeout checklist and donor report summary.

### Cash & Bank
- The dedicated bank-statement evidence API now exposes company-scoped batch and imported-row registers without exposing retained original file bytes.
- A new Cash & Bank workspace uploads the original CSV with statement controls, displays immutable file hash and parsed rows, submits independent authentication, records human confirmation, supports exact posted-ledger matching or reason-coded quarantine, and requests completeness certification.
- Existing backend controls remain authoritative: uploader/authenticator separation, exact date/amount/currency/reference match, one-to-one posted journal links, period control totals and complete live-ledger population. Quarantined rows cannot be certified.

### Acceptance boundaries
- These changes do not supply missing statutory source approvals, bank-provider API verification, automatic AP settlement, payroll filing to TaRMS/NSSA, leave/benefit lifecycle, CRM quotations/delivery/returns, grant expenditure allocation policy, grant FX reporting policy, or full HR personnel records.
- Payroll statutory rates and PAYE bands remain effective-dated approved configuration. No statutory rate was hard-coded or altered in this increment.
- The Cash & Bank evidence workflow requires the existing permission and independent workflow approvals; uploading a file does not authenticate it.
- No database schema migration, production business-data change, paid service, worker, persistent disk or hosting-plan upgrade is included.
- CI and deployment evidence must be attached to the exact final commit before these capabilities are called accepted. Continue the wider module-by-module audit after this increment; the remaining GL, AP, AR, Group, Public Sector, Tax, Reporting, Period Close, Governance, Exceptions, Organisation and Platform Administration workflows still require complete UI/API/permission/audit/tenant/test acceptance.

---

## Integrated inventory, manufacturing, procurement, fixed-assets and projects increment — 16 December 2026

**Status: implementation on this feature branch; acceptance is pending CI and deployment. This is not a module-completion declaration.**

### Implemented in this batch

- Inventory UI now exposes the item register, active warehouse register, FIFO/AVCO stock receipt and issue actions, movement history, reorder exceptions, GL-account selection and manufactured-item classification. Inventory posting now validates active same-company items/warehouses/accounts and serializes each item’s stock movements; movement, valuation, GL journal and journal link commit atomically. Company-level GRNI liability, WIP asset, adjustment-gain income, adjustment-loss expense and purchase-price-variance mappings are configured in the Inventory workspace; GRNs no longer credit the item's COGS expense account. Matched PO-linked AP invoices clear GRNI and route receipt/invoice price differences to PPV.
- Manufacturing UI now exposes sequentially versioned BOM creation with component lines and scrap factors, BOM activation, standard unit-cost preview, work-order planning, release and completion with actual labour and overhead costs.
- Manufacturing API validates active same-company finished goods/components, BOM state and quantities, work-order schedule and cost-centre scope. Standard costing fails closed when BOM components are missing/inactive.
- Work-order release and completion now run inside the existing nested-safe transaction helper and serialize on a work-order advisory lock. A failure while issuing a later component rolls back earlier stock movements and GL postings; the completion receipt and status transition commit together.
- Supply Chain UI now exposes pending vendor registration, independent eligibility review, PO creation, approval/cancellation and partial goods receipt into an optional warehouse. Vendor and PO preparers cannot approve their own records; PO numbering and goods receipt use transaction-scoped locking. Goods receipt reuses the transactional PO/GRN/inventory/GL service, and matched AP invoices clear GRNI with price variance separated. Foreign-currency inventory receipts remain gated.
- Fixed Assets UI now exposes category/account setup, asset registration, depreciation schedules, monthly depreciation and controlled disposal. Category account types and same-company scope are validated. Monthly depreciation is atomic, guarded by a company/month advisory lock, and rejects duplicate period runs; disposal and its journal commit together.
- Projects UI now exposes project setup, task assignment/completion, timesheet submission and approval, and budget-to-actual review. The API validates active same-company employees, same-project tasks, manager/assignee ownership, and maker-checker timesheet approval. Submitted hourly cost rates now feed approved-timesheet actuals.
- Six PostgreSQL integration tests cover manufacturing rollback/completion, project timesheet scope/approval/costing, and fixed-asset depreciation idempotency.

### Explicitly outstanding after this batch

| Module | What is still not complete |
|---|---|
| Inventory | Warehouse is currently recorded on movements and FIFO layers, but the item balance is still company-wide; warehouse-specific on-hand valuation/availability and transfers are not a complete operational stock ledger. Stock counts, controlled adjustments/returns, reservations, lot/serial/expiry tracking and inventory movement reversal need acceptance. |
| Manufacturing | Work centres/routings, capacity and production scheduling, WIP accounting, labour/overhead absorption policy, scrap/rework, quality inspection and production variance analysis are not delivered by this batch. |
| Supply Chain | Supplier performance/qualification evidence, sourcing and tender-to-PO linkage, contract lifecycle, controlled PO change orders, supplier returns, GRN register/reversal, AP discrepancy resolution and complete three-way-match exception handling remain separate workflow gates. |
| Fixed Assets | Category, register, schedule, monthly depreciation, disposal and IAS 16 revaluation workflows are now exposed on this branch. Downward revaluation reversal through profit or loss after prior surplus is exhausted, component accounting, impairment integration, physical verification and full acquisition-to-disposal subledger reconciliation still need acceptance. |
| Payroll & HR | Department maintenance, effective-dated employee lifecycle history, leave approval/reversal, draft recalculation, persisted payroll exception snapshots, independent fingerprint-bound review, payslip retrieval and separate ZIMRA/NSSA management schedules/evidence are implemented on PR #127. Remaining acceptance: leave accrual/working-day policies, posted-run reversal, official agency file templates, evidence uploads, employee self-service, endpoint-level segregation tests and authenticated cross-tenant acceptance. |
| Projects | Project, task, timesheet and budget-to-actual workflows are now exposed on this branch. Resource planning, milestone billing, project cost journals, task dependencies, project closeout and full grant/cost-centre acceptance remain. |
| CRM & Sales | Lead progression and sales-order conversion exist in the API, but customer pipeline management, quotation/order fulfilment, delivery and returns need complete operational acceptance. |
| Other modules | GL, AP, AR, Cash & Bank, Group, Grants, Public Sector, Tax, Reporting, Period Close, Audit, Governance, Exceptions, Organisation and Admin still require a capability-by-capability UI/API/permission/test audit. Existing entities, services or routes alone are not sufficient evidence of completion. |

The above is a focused source/UI audit of the modules touched and the most visibly thin adjacent pages, not a declaration that the remaining backlog is exhaustive. Continue with integrated, multi-module production batches. Do not mark any module complete until its main workflows, exceptions, permissions, audit trail, tenant isolation, browser acceptance and PostgreSQL integration evidence all pass on the same commit.

---

## Current production RLS and recovery milestone — 16 December 2026

**Authoritative status after PR #124 merge, readiness evidence refresh and the completed application-code verification/managed-Neon workflows.** The code-verification baseline is `b012914`; subsequent commits `1213bfd` and `26116b2` are documentation-only.

- **Mainline:** latest documentation commit `26116b21c92b7e5248e8e2897b4dc0ca5e733e46`; PR #124 merged. Verified application-code baseline `b012914c413c0c0d12f4c6924be09b012664b92a` is unchanged by the later documentation-only commits. Mainline workflow [#49659872131](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49659872131) passed all three jobs: backend **673/673** tests; frontend typecheck/tests/build/dependency audit and three IFRS 18 browser acceptance tests; migration drift/clean install/hardening/non-owner RLS boot/recovery/PITR CI fixture. The prior exact-head PR #124 run [#49658776768](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49658776768) passed all three jobs before merge.
- **Managed Neon:** workflow [#49659872062](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49659872062) passed. It created and uploaded an encrypted pre-migration backup/integrity artifact, completed guarded schema reconciliation and passed post-deployment API readiness. No EF migration was pending; database remains at 66 applied migrations, latest `20261213110000_VersionDeploymentProfileApplications`. Artifact expires 14 January 2027.
- **Deployments:** Render Free deployment `dep-dcgrfvp42hec739h3u8g` remains live on application commit `35d9120`; subsequent mainline changes are documentation-only. `/health/ready` returned HTTP 200. Vercel status for `26116b2` is **success — Deployment has completed**. The earlier Free-tier rate-limit event is superseded; no paid plan was selected.
- **Production schema:** 66 EF migrations remain applied; latest migration `20261213110000_VersionDeploymentProfileApplications`. PR #123 is test-only and adds no schema migration.
- **Production RLS:** 163/164 public base tables have RLS enabled and forced, with 161 policies. Neon-managed PostGIS `spatial_ref_sys` is the only table without RLS. `__EFMigrationsHistory` and `ApexRlsContextSigningKeys` are forced-RLS with no policies, intentionally denying runtime access.
- **Runtime connection and role:** API RLS is enabled and uses the direct Neon endpoint. `apex_app` is direct-login, non-owner, non-superuser, `NOBYPASSRLS`, `NOCREATEDB` and `NOCREATEROLE`; it cannot read migration history or signing keys. Live no-context and forged-context probes fail closed.
- **Tenant integrity:** four Companies have four distinct non-null tenant assignments; no orphan or cross-tenant parent-company links; all 118 foreign-key constraints are validated.
- **Scheduler:** all eight built-in scheduled-job codes have a latest successful production execution. Control self-tests report 8/8 passed; nightly reconciliation reports 6/6 reconciled. A production duplicate-key audit found no duplicate `(CompanyId, JobCode, RunKey)` groups. PR #123 adds integration coverage for tenant-scoped `JobExecutions` writes, cross-tenant invisibility despite EF filter bypass, and signed system-scope visibility.
- **Recovery:** encrypted logical backup and isolated restore rehearsal measured 67 seconds backup-age RPO, 1 second restore duration and 64 seconds end-to-end RTO through RLS-enabled API readiness. These are measured rehearsal values, not approved service objectives. Neon Free has a six-hour PITR history window and 1 GiB change-history limit; PITR was not exercised. Automated snapshots are unavailable on this plan.
- **Remaining live production acceptance:** authenticated tenant A/B reads/writes through the deployed public API and cross-tenant identifier denial, plus end-user company switching and populated child-table parent-integrity writes against the live API. CI already covers same-tenant company switching with target-company role selection, rejects revoked/cross-tenant memberships, and tests that signed system bypass cannot insert a company-mismatched child row. These CI tests do not replace authenticated live API acceptance.
- **Deferred external capabilities:** the external tenant-lifecycle worker is unconfigured. PRAZ/e-GP, statutory identity/signatures, performance-security issuer verification, external DMS/notifications, payments, authoritative FX and independent retention/erasure remain provider-dependent gates. Core ERP workflows must continue to work independently of unavailable providers.
- **Owner decisions outstanding:** approve production RPO/RTO targets. Do not infer them from the measured rehearsal.

---


## Historical production release evidence — 13 December 2026 (superseded by the 15 December state above)

- PR #72, **Harden operations worker callback input validation**, was merged to `main` as `1bb7d500e4f723e90c0d3b245362c33d4a8d3c84`. Exact-head PR verification run [#49105471598](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49105471598) passed backend build and unit/PostgreSQL integration tests, migration drift/clean-install/rollback/reapply/RLS boot/recovery acceptance checks, and frontend typecheck/tests/build/dependency audit.
- Managed Neon production workflow [#49105947107](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49105947107) completed successfully. It created and uploaded the encrypted pre-migration logical backup and integrity sidecars (artifact ID `16671869871`, SHA-256 `39eec9ed9f1e6c2fcf63b13e4194510af9ab768e93d69b6377d62cb622deb719`). The guarded migration script verified all 65 migration IDs, PostGIS installation and four authoritative tenant assignments. No pending migration was reported by the gate.
- The migration workflow explicitly ran with `APPLY_RLS=false`. RLS activation is **not** claimed by this release; it remains a separate operation requiring the approved production prerequisites.
- Render Free web service deployment `dep-dcf8cs95efls73ee7u90` is live on the merged commit. The workflow's post-deployment `/health/ready` check passed; Render logs show repeated HTTP 200 responses.
- The earlier Vercel `build-rate-limit` status is superseded: the Vercel commit check for current main `f0b92d3ebc0261e1e6d37f426ddd62b5f74be948` now reports **success**. No paid plan or upgrade was used.
- The Render API service currently has no `OPERATIONS_WORKER_URL` or `OPERATIONS_WORKER_SECRET` configuration. Therefore the external tenant lifecycle worker is not connected and backup/restore/offboarding jobs must not be represented as operationally completed. The platform identity public-key configuration is also not present in the service environment. These external capabilities remain deferred until their providers and credentials are configured.
- The uploaded artifact is a **pre-migration backup**, not evidence of a completed isolated restore. A fresh restore drill, measured RPO/RTO and approved recovery acceptance remain outstanding.


## Historical live production state recheck — 13 December 2026 (superseded by the 15 December state above)

A read-only Neon catalog query was run against the production branch after the 65-migration workflow. It confirms:

- EF migration history: **65 rows**, latest ID `20261213100000_AddSubscriptionLifecycleIntegrity`; the current 65-ID migration inventory is applied.
- Public base tables: **163**; PostGIS is installed.
- Four companies still have four distinct, non-null tenant assignments.
- PostgreSQL RLS remains **disabled**: 0 RLS-enabled tables, 0 FORCE-RLS tables and 0 policies. The release workflow's `APPLY_RLS=false` setting remains intentional; no RLS activation is inferred.
- Existing `apex_app` runtime role is LOGIN, non-superuser, NOBYPASSRLS, owns no public tables, but still has SELECT and INSERT privileges on `__EFMigrationsHistory`. The `ApexRlsContextSigningKeys` table is absent. These are explicit prerequisites to resolve before RLS can be enabled; do not turn RLS on until the signing-key table/key, runtime grants and Render configuration are provisioned and verified together.
- Render remains on the existing Free web-service plan with automatic commit deployment enabled. The current live deployment remains on commit `1bb7d500e4f723e90c0d3b245362c33d4a8d3c84`; the recent application-log window contained repeated readiness HTTP 200 responses and no warning/error-level application events.
- The Vercel status check for current main is now successful; the earlier rate-limit status is historical.
- No production SQL writes, privilege changes, RLS activation, secret changes, or hosting-plan changes were made during this read-only recheck.

This 13 December checkpoint is superseded by the 14 December production-derived isolated restore and RLS/API rehearsal recorded in the current status above. The rehearsal is not a live production PITR drill and does not establish owner-approved production RPO/RTO targets. The external tenant lifecycle worker and platform identity public key remain unconfigured; worker-dependent backup/restore/offboarding and dedicated platform identity must remain explicitly unavailable rather than shown as operational.

## Purchase-order currency control finding — 2 December 2026

- Confirmed `Vendor.Currency` exists but `PurchaseOrder` has no currency or FX snapshot.
- `SupplyChainService.CreatePurchaseOrderAsync` sums quantity × unit cost into `PurchaseOrder.Total` without reading vendor currency or validating against company functional currency; PO approval adds no denomination check.
- `PublicSectorService.CommitAsync` commits that unqualified total. AP posting realises `ApInvoice.Subtotal × ExchangeRate` in base currency. Thus the encumbrance and AP realisation may not share a proven denomination basis.
- This is a confirmed control gap, not an assumption that every existing PO is foreign currency. Historical PO denomination cannot safely be reconstructed from the current vendor master.
- Implemented on PR #28: PO currency is snapshotted at creation and checked at approval/AP matching. `PublicSectorService.CommitAsync` now fails closed unless the PO denomination equals `Company.BaseCurrency`, because the commitment aggregate is base-currency denominated. A PO in functional currency that differs from base currency cannot be committed until an approved PO-to-base FX snapshot and provenance model exists; legacy POs with null currency are not silently inferred.
- Outstanding: implement approved FX rate source/provenance, realised FX variance handling and controlled reconciliation of legacy POs. Contract amendment-to-commitment adjustments remain blocked until a verified contract-to-PO link and independent approval process exist.

---
## Purchase-order approval and payment-schedule inspection — 2 December 2026

- Confirmed `SupplyChainController.ApprovePo` transactionally approves the PO and creates its budget commitment against `approved.Total` and the PO's fund centre.
- Confirmed goods receipt intentionally does not release commitment; AP posting is the realisation point.
- Flagged existing PO cancellation endpoint for a separate atomicity review: PO status mutation and commitment cancellation are not visibly wrapped in one explicit outer transaction in the controller.
- Repository search found prepayment amortisation schedules but no contract payment-milestone schedule or amendment-aware payment-run linkage. Do not repurpose `PrepaymentSchedule` for procurement contracts.
- Contract payment schedule integration therefore requires a separately designed entity/workflow, not a speculative update to an unrelated prepayment schedule.

---
## Commitment posting and release call-chain verification — 2 December 2026

- Traced `ApService` posting: the GL journal, invoice Posted state and commitment realisation execute inside the invoice posting transaction. AP realisation uses `Subtotal × ExchangeRate` rounded to base currency.
- Traced `PublicSectorService.RealiseCommitmentAsync`: the existing advisory lock key is `public-sector-commitment:{companyId}:{commitmentId}`. Amendment application must acquire this same lock inside its transaction to serialize against AP posting.
- Traced PO release, explicit release and cancellation. These methods can release/cancel active commitments with non-zero realised amounts; they are not safe substitutes for amendment-specific partial decommitment.
- Confirmed `CK_Commitments_RealisedAmount` enforces `0 <= RealisedAmount <= Amount`; reductions below realised expenditure must fail closed.
- Identified a currency-basis gap requiring inspection of PO creation/approval: PurchaseOrder has no currency/FX fields, `CommitAsync` commits `PurchaseOrder.Total`, while AP realisation is base currency. No implicit foreign-currency amendment conversion is permitted.
- These are source-inspection findings, not a financial-adjustment implementation. Adjustment ledger, contract-to-PO link, same-lock transactional application, migration, PostgreSQL tests and payment-schedule integration remain outstanding.

---
## Contract amendment financial integration — 2 December 2026

- Inspected the existing public-sector budget-control service. Approved POs already create a `Commitment` through `PublicSectorService.CommitAsync`; posted AP invoices realise that commitment through `RealiseCommitmentAsync`. This is the existing encumbrance ledger and must be reused rather than duplicated.
- PR #28's procurement amendment events still do not identify a PO, commitment, budget allocation, payment schedule or GL source. No automatic financial effect is currently claimed.
- Added the financial-integration specification to `docs/PROCUREMENT_STANDSTILL_IMPLEMENTATION_DESIGN.md`: explicit executed-contract-to-PO linkage, append-only signed commitment adjustments, independent approval, budget revalidation, reduction floors against realised AP, FX provenance, idempotency/concurrency, payment-schedule safeguards and the GL/encumbrance boundary.
- **Repository inspection finding:** `Commitment` remains a mutable aggregate (`FundCentreId`, `PurchaseOrderId`, `Amount`, `RealisedAmount`, `Status`, `CommittedDate`, `ReleasedDate`); `PurchaseOrder` has no procurement-lifecycle event link. The aggregate is not amendment history.
- **Implemented on PR #28, verification pending:** added `CommitmentLedgerEntry` and migration `20261202210000_AddCommitmentLedgerEntries`. Commitment creation, posted-AP realisation, explicit release and PO cancellation now append sequenced history rows in the same database transaction as the existing aggregate mutation. PostgreSQL rejects UPDATE, DELETE and TRUNCATE of the history table. An insert trigger serializes writers and enforces consecutive sequence numbers, legal event transitions, commitment-company ownership, and exact reconciliation of each movement to the aggregate's outstanding balance. The migration backfills existing commitments as explicitly labelled `OpeningBalance` snapshots (without inventing pre-migration events), so legacy commitments can continue to be realised/released under the ledger guard. Posted AP realisations now retain the AP invoice number and ID as their source reference. The permission-protected `GET api/v1/public-sector/commitments/{id}/ledger` endpoint exposes company-scoped history newest-first, with bounded `page`/`pageSize` parameters (maximum 500 rows per request). PostgreSQL tests cover creation, partial/final realisation, sequence/order, outstanding balance snapshots, UPDATE/DELETE/TRUNCATE rejection and cross-company read/insert rejection. This is an append-only movement history for existing commitment operations; it is not yet a commitment-adjustment command or amendment-to-PO integration.
- **Still outstanding / not implemented:** add independently approved contract-to-PO linkage; implement positive/negative commitment adjustment events with authority and budget revalidation; apply an accepted executed amendment against the linked PO and commitment under the same commitment lock and transaction; handle FX provenance and legacy denomination reconciliation; integrate approved payment-schedule changes only where a real schedule model exists; add concurrency, RLS, clean-install, rollback and full CI verification. Legal variation grounds, delegated authority and security issuer validation remain separate gates.
- Do not treat amendment financial integration as complete and do not merge PR #28 on the strength of this design/documentation increment.

---
# ApexERP readiness tracker

> **Mainline status correction — 2 December 2026:** PRs #17–#21 are merged. Main is `d5ef6eab027c61b632718fa2c92bbee5570fb3b7`. CI run [#46879204036](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46879204036) passed all three jobs, including **454 backend tests**, frontend checks/build and migration drift/clean-install/hardening/boot checks. IPSAS 24 transfer pairing and same-period source-linked reversal accounting are implemented. Provider-grade bank signature verification, cross-period reversal treatment, Treasury configuration and independent assurance remain open. This is not statutory release certification.


Maps every section of *APEXERP: Enterprise Readiness and Accounting Controls Enhancement Specification v1.0* to the repository, and says how each item was checked.

## Zimbabwe public procurement regulatory update (28 November 2026)

- Added `docs/ZIMBABWE_PUBLIC_PROCUREMENT_REQUIREMENTS.md`, mapping the PPDPA Act [Chapter 22:23] and PRAZ tendering guidance to the existing tender workflow.
- Implemented immutable audit events for tender creation, bid submission (including late rejection), evaluation start, bid scoring (before/after scores and weights), and approved award finalisation (selected bid and approval-workflow reference).
- Added PostgreSQL regression assertions for evaluation/award audit records, bid score before/after values, and late-bid submission evidence. PR #24 subsequently added atomic, non-overwritable award finalisation and was merged after all backend/PostgreSQL, frontend and migration/RLS CI jobs passed.
- PR #26 merged the versioned, sourced Zimbabwe holiday-calendar service, maker-checker approval, 20/40 working-day enforcement for API-created competitive tenders, Gazette-date exclusion under Interpretation Act section 33(2), recorded calendar-version provenance and a 15-working-day prequalification deadline calculator. All backend/PostgreSQL, frontend and migration/RLS checks passed. The 2026 calendar is a draft until independently approved. No 2027 calendar is seeded because its official annual holiday notice has not been verified; a deadline crossing into a year without an approved calendar fails closed. Full prequalification workflow remains outstanding.
- Working branch `feature/procurement-public-bid-opening-20261202` adds scheduled public-opening arrangements, post-deadline and post-scheduled-time bid access with audit, immutable opening records, witness/attendance and bid read-out particulars, and a hard gate preventing evaluation before the opening record. It also removes bid contents from ordinary tender listings. CI is pending; do not mark complete until all checks pass.
- PR #49, stacked on PR #48, adds hash-chained bidder requests for retained public-opening minutes and separately evidenced fulfilment. Requests are restricted to bidders in the immutable opening record, cannot predate the opening, and require independent fulfilment recording. Idempotency, duplicate-reference, repeat-fulfilment and maker-checker controls are covered. CI run [#47634843190](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47634843190) passed all three jobs, including **514 backend/PostgreSQL tests**, frontend typecheck/tests/build and migration/RLS/backup-restore checks. This is evidence tracking, not proof of an external document-delivery provider.
- Working branch `feature/procurement-standstill-notice-contract-20261202` now records an immutable `TenderAwardFinalised` event at the actual award-decision transaction, providing the section 68 deadline anchor.
- **Write-enabled frontend increment:** the public-sector page submits procurement lifecycle commands through a JSON-backed action form. It supports proposed-award notice, information request/determination/response, challenge/determination/hold lifting, contract draft, security verification, contract execution, award-publication evidence/review, and now amendment proposal/review/execution. The authenticated user is server-derived; related event IDs are selected from the immutable event register; idempotency keys are retained before sending. This remains a JSON-backed operational interface rather than guided field-by-field forms.
- **Lifecycle UI and section 68 controls:** the public-sector page provides a read-only lifecycle assessment and a JSON-backed command form. The backend records the award-decision anchor, proposed-award notice, approved-calendar standstill, section 67(2) request/determination/response, challenge/hold, contract draft/security/execution and section 68 publication/Authority-copy evidence with independent review. The publication deadline uses Zimbabwe-local award date plus one calendar month (not 30 days); a daily tenant-scoped scheduler raises fingerprinted overdue/late control exceptions. These are manual evidence attestations only: no PRAZ/e-GP API, cryptographic publication receipt, issuer-verification or notification-provider integration is claimed.
- **New contract amendment/variation increment:** the branch now records amendments as immutable events linked to the original executed contract. It requires a separate proposal with reason, revised value/term, document digest and approval-authority evidence; independent accept/reject review; and execution of a matching signed amendment by a third actor. Sequential amendments are blocked until the prior amendment is reviewed and executed. Idempotent retries are tested, including replay of a proposal after execution. Required-security contracts must carry a security-revalidation evidence reference. This is not yet a complete variation-control or accounting integration: the system does not validate statutory variation grounds/thresholds or delegated authority, verify security with an issuer, or update PO commitments, budget encumbrances, payment schedules or GL balances. CI for the latest branch head is pending.
- **Procurement lifecycle control status:** committee appointment/composition and below-threshold PMU routing are implemented with evaluation gates; opening minutes requests and independently evidenced fulfilment are hash-chained; Section 73 challenge/hold workflows are implemented; contract amendment execution, contract-to-PO linkage, atomic PO change orders, append-only commitment adjustments and contract-backed payment milestones are implemented. Section 69 file governance is implemented on PR #53. The invitation-only vendor portal now includes public supplier self-registration with email verification, one-tender invitations, server-side bid-document upload into the tenant-scoped evidence repository, and server-calculated SHA-256 verification against stored bytes. Emergency delegated authority now requires independent post-use review by an active governance approver. External statutory identity, signatory/delegation registry, performance-security issuer, notification, PRAZ/e-GP and third-party DMS integrations remain provider-specific. Physical signature and witness evidence is captured but not cryptographically verified. Do not treat these internal controls as legal certification.
- **Contract-to-PO financial integration:** the accepted contract link is the basis for a controlled PO change-order. The change-order workflow snapshots the contract/amendment, PO lines, vendor, fund centre, currency and commitment; requires independent review and a further independent executor; revalidates under budget/PO/commitment locks; applies PO and append-only commitment-ledger adjustments in one transaction; and enforces realised-AP floors and approved budget overrides. Contract-backed payment milestones are separately proposed, independently reviewed and certified against AP invoices. One executed contract can be allocated across multiple independently approved POs; each PO has its own commitment and milestone ceiling, while aggregate current PO allocation cannot exceed the latest executed contract value. A payment-provider disbursement connector remains outstanding.
- **Purchase-order denomination control implemented on PR #28:** `PurchaseOrder.Currency` is an immutable ISO currency snapshot; creation and approval reject public-sector fund-centre POs not denominated in company functional currency; legacy unknown currency remains null rather than inferred; AP invoice capture must match the PO currency; commitment creation additionally requires PO currency to equal company base currency. This is a fail-closed same-currency policy, not foreign-currency conversion. Approved PO FX snapshots and evidence-based legacy reconciliation remain future work only if foreign-currency public-sector commitments are authorised. The design document was corrected to reflect these implemented controls.
- **Remaining procurement gaps:** independent parsing of evaluation-report bytes and cryptographic verification of physical signatures/witness appointments; live PRAZ/e-GP and notification-provider integrations with final delivery receipts; legal validation of statutory windows, challenge standing/forum/fees, committee composition and variation grounds/thresholds; external statutory signatory/delegation validation; provider-verified performance security; multi-currency FX conversion with approved rate provenance; production third-party DMS adapters and deletion verification; WAL archive and object-store version-retention/secure-erasure verification; payment-provider disbursement; and expanded cross-tenant/concurrency acceptance coverage. The source-backed legacy opening-schedule backfill, 15-working-day prequalification workflow and bid-submission eligibility gate are implemented and verified by CI run #2037: all three jobs passed and backend/PostgreSQL tests were 518/518 (0 failed, 0 skipped). Earlier backfill verification also passed run #2012 (517/517). PR #53 implements internal Section 69 file governance; it does not certify statutory compliance or external provider integrations.

- Section 68 publication duties are modelled separately: publish in the same manner as the original procurement notice and send a copy to the Authority for publication on its website. SI 2025-77 amended section 68 to expressly include direct procurement, restricted bidding, framework agreements and consultancy services. External PRAZ/e-GP publication remains unintegrated; manual evidence entry is not proof of a live Authority publication.

## Zimbabwe IPSAS regulatory update (28 November 2026)

- Zimbabwe's current prescription framework is SI 137 of 2026, which replaces SI 41 of 2019. The 2026 regulations include IPSAS in the prescribed standards; IFAC still describes public-sector accrual IPSAS implementation as phased / partially adopted. See [IFAC's Zimbabwe jurisdiction profile](https://www.ifac.org/about-ifac/membership/profile/zimbabwe).
- The [IPSASB 2026 Handbook](https://www.ipsasb.org/publications/2026-handbook-international-public-sector-accounting-standards-board-pronouncements) is now the current international handbook reference (standards published through 31 January 2026).
- Added `docs/ZIMBABWE_IPSAS_REPORTING_REQUIREMENTS.md` to map the Treasury Circular No. 3 of 2025 reporting set and supporting schedules to existing ApexERP capabilities, with explicit implementation gaps. The circular is for the 2024 reporting year and is not asserted to be the current 2026 submission instruction.
- The Zimbabwe 2026 statutory-pack baseline already contains ZIMRA's published ZWG monthly PAYE bands. Added a PostgreSQL regression that pins all six monthly thresholds, rates and deductions to the official ZIMRA source URL. The pack remains Draft/baseline-only; this test does not constitute legal approval or authorise activation.
- Extended the same PostgreSQL regression to pin all six 2026 USD monthly PAYE thresholds, rates and deductions to ZIMRA's USD table as well. ZIMRA separately states that mixed ZWG/USD remuneration uses the USD tax tables and tax due is apportioned; the exact conversion/apportionment policy remains an explicit unimplemented statutory gap, not an assumed calculation. See [ZIMRA PAYE guidance](https://zimra.co.zw/domestic-taxes/individual/pay-as-you-earn-paye).
- IPSAS 24 implementation now includes versioned original/final budgets; accrual actuals; source-certified cash actuals from bank/AR/AP; expected-source register certification; record-level allocations/exclusions and live revalidation; immutable source-submission revisions; certified actual reversal/replacement; approved cash FX provenance; AR/AP opening/closing control-balance checks; explicit invoice-line, tax-component and cost-centre settlement allocations; VAT/WHT mappings and budget-treatment policies; separate WHT remittance evidence; independently approved variance explanations; and automated basis, timing, entity and presentation reconciliation candidates for the registered reporting entity. The Zimbabwe Appendix 5 export captures Treasury classification, Notes and Comment Ref fields and the core statement columns. Cash-budget comparisons require complete source certification and approved revenue/expense reconciliation to accrual financial statements; the cash-flow bridge independently checks source coverage, each operating/investing/financing section and the Statement of Cash Flows cash reconciliation. Cash-flow bridge adjustments are scoped to the selected budget version, budget period, registered entity and matching cash-flow section, preventing cross-version/year aggregation. The tax/remittance controls and cash-flow bridge hardening passed historical PR #17-era workflow #46149077075 (342/342 backend tests plus frontend and migration/RLS/backup checks); current mainline verification is workflow #46879204036. Remaining boundaries: modified-cash recognition is implemented for GoodsReceived only; other event classes remain disabled pending approved policies and source adapters; external cashbook CSV ingestion, authenticated source-population retrieval, record-level reconciliation, exact account-code/budget-line mapping and certification-time revalidation are implemented, but this is not cryptographically authenticated live bank connectivity; governed two-leg cross-account transfer pairing and same-period source-linked compensating reversal accounting are implemented and tested on mainline; provider-grade bank cryptographic authentication and cross-period reversal treatment remain outstanding; VAT/WHT treatment is implemented in the relevant workflows; the separate ECOT operator-level register/quarterly manual filing workflow and DSWT intermediary-withholding workflow are both on mainline, but neither is enabled as an IPSAS 24 tax actual source without approved public-sector budget-treatment mapping and policy; no automated multi-entity/partial-entity subset ledger adapter; the accessible Appendix 5 is in Treasury Circular 3/2025 for 2024 transitional statements; PAAB SI 137/2026 prescribes IPSASB standards but does not supply a 2026 local budget-comparison template, so Treasury must confirm the 2026 template, classifications, reporting-entity scope and consolidation schedules in writing; statutory issue approval, legal review and audit opinion remain outside code completion. See `docs/IPSAS24_IMPLEMENTATION.md` and `docs/IPSAS24_AR_AP_TAX_ALLOCATION_DESIGN.md`. Mainline is not yet release-certified for statutory IPSAS 24 reporting.

| Mark | Meaning |
|---|---|
| ✔ **Verified** | Executed in the build environment: unit tests, real PostgreSQL 16, shell scripts, or the frontend type-check, tests and production build |
| 🟢 **Built** | Implemented, wired into the API/UI, and type-checked against the real entity model. It runs for the first time on your machine (`dotnet build`, `dotnet test`, then use). It was **not executed** against EF Core and PostgreSQL here |
| ⛔ **Needs input** | Cannot be completed from here: it depends on something only you or a third party holds |

## Historical branch verification (28 November 2026)

The following feature-branch checks are retained as historical evidence only. They do not describe the current mainline baseline. Use the **Current mainline code verification** row below for the latest engineering verification. The IPSAS 24 status above reflects the later transfer-pair and source-linked reversal work; those controls do not remove the remaining statutory release gates.

| Check | Current result |
|---|---|
| Backend build and unit/PostgreSQL integration tests | **Pass** on commit `f0c6672311776a03b9acc9da3382850a136b3951`, workflow [#46046590970](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46046590970). This includes the new payment retry concurrency and invalid-signature/provider-normalisation tests. |
| Frontend type-check, tests and production build | **Pass** on workflow #46049897283, including the FX-rate source UI and consolidation translation-evidence table. |
| EF Core migration drift, clean database install, hardening scripts and RLS runtime boot | **Pass** on workflow #46046590970. No manual migration generation is required for the current committed model. |
| PostgreSQL integration scenarios | **Executed in CI** against real PostgreSQL, including organisation hierarchy, public-sector fund/commitment scenarios, payment webhook concurrency and tenant evidence boundaries. |
| Dashboard operations-count change | **Pass** on workflow [#46046778338](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46046778338). |
| Current mainline code verification | **Pass** on mainline commit `d5ef6eab027c61b632718fa2c92bbee5570fb3b7`, workflow [#46879204036](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46879204036): backend build and **454/454 tests**, frontend type-check/tests/production build, EF migration drift, clean PostgreSQL install, hardening scripts, least-privilege RLS runtime boot and backup/restore checks all passed. Regression coverage now includes source-linked cashbook reversal creation, independent certification, reversal-row source-population mapping and record-level reconciliation. Regression coverage includes IPSAS 24 tax and WHT allocations, cash actual source completeness, actual reversals/replacements, FX provenance, AR/AP control balances, automatic basis/timing/entity/presentation reconciliation and independent approval. |
| Production Vercel deployment | **Previously deployed frontend remains available; latest commit deployment is not verified.** Vercel's latest commit check was blocked by the Free-tier daily build-rate limit. This is not a code-test failure; do not upgrade the plan or claim the latest source commit is live. |
| Managed Neon encrypted backup and isolated restore/rehearsal | **Verified on a production-derived isolated copy**; latest measured rehearsal: 67-second backup-age RPO, 1-second restore duration and 64-second end-to-end RTO. Neon PITR was not used/verified; owner-approved production RPO/RTO targets remain open. |
| Live payment provider certification | **Not verified**. Provider-neutral signed webhook processing is implemented; provider-specific protocols, credentials and sandbox certification remain external prerequisites. |
| Approved jurisdiction statutory content | **Not verified**. The Zimbabwe 2026 baseline remains Draft / baseline-only and cannot be published until specialist legal review and complete schedules are supplied. Publication for non-Zimbabwe jurisdictions is routed through a country-specific activation-adapter contract. The Zimbabwe adapter is implemented; no other country's production adapter or legally approved content is supplied yet, so those jurisdictions remain blocked unless a separately registered and tested adapter is provided. |

## Part II: Accounting engine

| Spec | Item | Status | Where |
|---|---|---|---|
| GL-001, 003, 005, 006, 008 | Balanced, open period, numbering, immutability, atomic posting | ✔ existing + database triggers verified | `GlPostingService`, `001_append_only_guards.sql` |
| GL-002 | Postable accounts and per-source restrictions | 🟢 | `GlAccount.IsPostable/AllowedSourcesCsv`, `PUT gl/accounts/{id}/posting-rules` |
| GL-004 | Rate validation vs rate on file, max age, rounding-difference account | 🟢 (company settings `gl.fx.*`) | `GlPostingService.ApplyFxControlsAsync` |
| IAS 21 FX evidence | Effective direct/inverse rate, effective date, source and source reference retained in rate records; revaluation preview/journal and consolidation result expose applied quote evidence | ✔ workflow #46102023511 (320 backend tests) verifies FX provenance, CTA balance, same-day override precedence, strict group-period enforcement, cross-currency balance elimination, linked P&L elimination, mismatch exceptions and orphaned posted intercompany journal detection with affected balances retained | `ExchangeRate`, `FxRevaluationService`, `ConsolidationService`, GL FX Rates UI |
| Indirect non-controlling interest | NCI must compound ownership percentages through the full group chain and reconcile to consolidated net assets | ✔ PostgreSQL regression verifies 80% × 70% effective ownership, 44% indirect NCI, 56% group equity and the consolidated accounting equation in #46052352753 | `ConsolidationService`, `ConsolidationFxIntegrationTests.cs` |
| GL-007 | Idempotent posting | 🟢 `Idempotency-Key` header on any POST, stored in the same transaction; fingerprint ✔ | `IdempotencyFilter`, `IdempotencyRecord` |
| 4 | Accruals: create, approve, post, auto-reverse, match to invoice, ageing | 🟢 (+ integration tests) | `AccrualService`, Automation screen |
| 4.4 | Prepayments: schedule, approval, idempotent monthly posting | 🟢 (+ integration tests); maths ✔ | `PrepaymentService` |
| 5 | IFRS 15: contracts, price allocation, billing, contract liability/asset, point-in-time, modification | 🟢; allocation ✔ | `RevenueService` |
| 6 | IAS 36 impairment with evidence and approval; component link; capitalisation threshold setting | 🟢; calculation ✔ | `ImpairmentService`, `FixedAsset.ParentAssetId`, setting `assets.capitalisationThreshold` |

## Part III: Governance

| Spec | Item | Status | Where |
|---|---|---|---|
| 7 | Segregation of duties on journals and workflows | ✔ existing | |
| 7.3 | Conflict detection on role creation (blocks unless a justified exception is recorded), conflict report, tenant rules | 🟢; rules ✔ | `GovernanceService`, `AdminController`, Governance screen |
| 7.4 | Delegation, time-bound emergency access with independent review, recertification report | 🟢 | `ApprovalDelegation` |
| 8 | Approval matrix: limits by role, higher roles cover lower amounts, delegation honoured, applied to journals, accruals, prepayments, contracts, impairments, write-downs, credit notes, ECL, payment runs, petty cash | 🟢; matrix ✔ | `CheckApprovalAuthorityAsync` |
| 8.5 | Material-field change invalidates approval | ✔ rule; 🟢 used where re-checks occur (payment run release re-validates) | |
| 9 | Versioned, approved materiality; risk scoring; exception life-cycle with independent review and evidence for high/critical | 🟢; scoring and life-cycle rules ✔ | `ControlMonitoringService` |
| 15 | Continuous monitoring: 10 detectors, unique fingerprints, owners and due dates, nightly job | 🟢 | `RunDetectorsAsync`, `controls.detect` job |

## Part IV: Security and integrity

| Spec | Item | Status |
|---|---|---|
| 10 | Query filters on all tenant entities | ✔ existing (checked mechanically; new entities included) |
| 10.3 | Row-level security | **Active in production**: 163/164 public base tables RLS enabled and forced, 161 policies; managed PostGIS `spatial_ref_sys` is the sole exception. API uses direct Neon endpoint and `apex_app`; live no-context/forged-context probes fail closed. Authenticated public-API tenant A/B acceptance remains open. |
| 11 | Account lockout with back-off | 🟢; policy ✔ |
| 11 | Rotating refresh tokens, reuse detection, revocation, logout, password change ends sessions, deactivation revokes sessions | 🟢 (+ integration tests) |
| 11 | MFA (TOTP, recovery codes, admin reset), encrypted seeds | 🟢; TOTP and encryption ✔ |
| 11 | HttpOnly refresh cookie, access token in memory only, no tokens in localStorage, CSRF header, silent renewal | 🟢 API; ✔ frontend tests |
| 11 | Rate limiting (sign-in, webhooks, global) and security headers (API and web) | ✔ pattern verified; 🟢 wired |
| 12 | Audit append-only at database level; client IP on every row; correlation id | ✔ triggers; 🟢 IP and correlation id |
| 12.3 | Evidence: upload with SHA-256, tamper warning on download, no delete; cross-company attach/list/download isolation exercised against PostgreSQL | ✔ workflow #46104593988 | `EvidenceService` |
| 13.4 | Statement-to-source drill-down (account postings, journal, source document, audit trail, evidence) | 🟢 Audit workspace |

## Part V: Reporting and intelligence

| Spec | Item | Status |
|---|---|---|
| 13 | Five-statement suite, integrity check | ✔ existing |
| 13.3 | Reconciliation of AP, AR, inventory, fixed assets, payroll, bank to the GL; explain and independent sign-off | 🟢 `ReconciliationService` |
| 13.5 | Accounting policy versions and policy stamp for reports | 🟢 |
| 14 | Executive dashboard: financial position (ageing, DSO, DPO), control health, period close, compliance, operations, with links | 🟢 |
| 24 | Reconciliation, period-close and audit workspaces; accessible tables, tabs and notices; CSV export with spreadsheet-injection protection | ✔ build and tests (export logic ✔) |

## Part VI: Modules

| Spec | Item | Status |
|---|---|---|
| 16 | Three-way match with tolerances; blocks posting and payment; override with authority and reason | 🟢; match ✔ |
| 16 | Duplicate invoices (database unique index, normalised numbers, amount+date detector) | 🟢 |
| 16 | Payment runs with independent authorisation, re-check at release | 🟢 |
| 16 | Supplier bank-detail change control with payment hold and independent verification | 🟢 |
| 16 | Supplier statement reconciliation; withholding-tax schedule | 🟢 |
| 16 | Create-supplier/customer endpoints no longer bind entities (over-posting fixed) | 🟢 |
| 17 | Credit limits (blocks posting, overrides with approval), credit notes with VAT, ECL matrix and provision with approval, customer statements | 🟢; credit and ECL maths ✔ |
| 18 | Bank reconciliation certification (preparer ≠ reviewer), petty cash (imprest, vouchers, replenishment), 13-week forecast | 🟢; forecast ✔ |
| 19 | IAS 2 NRV write-down, obsolescence, write-off with approval | 🟢; NRV ✔ |
| 20, 21 | Grants and public-sector budget rules | ✔ PostgreSQL tests cover fund hierarchy, atomic PO commitment, budget rejection/rollback, duplicate commitments, GRN item/quantity validation and atomic rollback, concurrent GRN over-receipt prevention, commitment remaining active after GRN, partial/final AP invoice realisation, over-realisation rejection, late bids, release, posted-GL actuals, year-end carry-forward/lapse and closed-budget controls. The Vote/Programme/Sub-Programme schedule reports appropriation, carry-forward, commitments, realisation, encumbrances, posted GL actuals and fund-centre variance. **New:** controlled allocations by expense GL account and optional cost centre; only approved allocations appear in the dimensional variance report; approval requires an independent workflow and cannot exceed the fund-centre appropriation plus carry-forward. PostgreSQL regression verifies that a cost-centre line reports only its own posted actuals and excludes pending allocations. **New:** a classification schedule reports approved allocations and posted actuals across Vote/Programme/Sub-Programme, tenant-defined GL account SubType economic classifications and cost-centre objective dimensions. PostgreSQL regression verifies these dimensions. Official economic/objective code dictionaries, programme-performance measures, additional government schedules and statutory forms remain dependent on an approved jurisdictional reporting standard. |

## Part VII: Architecture and database

| Spec | Item | Status |
|---|---|---|
| 22.3 | Correlation ids and structured request logging; API versioned (`/api/v1`) | 🟢 |
| 23.2 | Database constraints, append-only triggers, optional RLS | ✔ SQL |
| 23.3 | New entities and schema migrations | ✔ EF model snapshot, migration drift check and clean PostgreSQL install pass in CI; public-sector dimensional budget allocation migration `20261128020000_AddPublicSectorBudgetAllocations` is included and applied in workflow #46104593988 |
| 23.4 | Migration policy | 🟢 CI: drift check, clean install, hardening scripts twice, least-privilege RLS boot, backup round-trip; latest workflow #46104593988. Stale `schema.sql` removed; `export-schema.sh` generates it |
| 26 | Background jobs | 🟢 `ScheduledJobs` (once per company per run key; retry ×3) |
| 27 | Pagination | 🟢 journals, AP and AR invoices (`page`/`pageSize`, old behaviour without them) |

## Part IX: Zimbabwe integrations

| Spec | Item | Status |
|---|---|---|
| 25.1 | Fiscal device key (persistent, loaded from `FDMS_DEVICE_KEY_PEM`), honest "not fiscalised" records when unset, verifiable signatures, gateway interface | 🟢 |
| 25.1 | Submission to ZIMRA | ⛔ needs the registered device, its key and ZIMRA's current API specification: implement `IFdmsGateway` |
| 25.2 | Statutory rates as effective-dated, approved configuration with source reference; payroll uses them (falls back to old defaults) | 🟢 |
| 25.3, 25.5 | Payment integration pipeline: HMAC/replay checks, duplicate-delivery protection, atomic receipt + GL + invoice allocation, retry claim/lease recovery, dead-letter queue and exception reconciliation | ✔ backend and PostgreSQL concurrency tests pass; provider-specific sandbox certification remains pending |
| 25.3 | Provider-specific formats (EcoCash, OneMoney, PayNow, ZimSwitch, bank APIs) and outbound payments | ⛔ provider-specific protocol adapters, credentials and sandbox tests still require each provider's specification; current signed-JSON adapter is a provider-neutral contract, not live certification |

## Part XI to XII: Testing and production

| Spec | Item | Status |
|---|---|---|
| 28.4 | Tests A to H as runtime self-tests (nightly) and in the integration suite | 🟢 |
| 28.5 | CI/CD: build, tests, vulnerability reports, audit gate, migration job, staged deploy with approval and automatic rollback | 🟢 workflows validated as YAML; need your GitHub Environments |
| 29 | Backup, encryption, retention, off-site hook, restore test, RPO/RTO evidence | ✔ encrypted Neon logical backup and isolated restore rehearsal; measured rehearsal RPO/RTO recorded above. ⛔ owner-approved targets, actual Neon PITR exercise, retention/erasure acceptance and signed recovery approval remain open. Neon Free PITR window is 6 hours with a 1 GiB change-history limit; automated snapshots are unavailable. |
| 29 | Production compose: health checks, limits, log rotation, database not published, backup service | 🟢 |
| 29 | Monitoring and runbooks | 🟢 `docs/OPERATIONS.md` |
| | npm advisories | Production: 1 high (PostCSS inside Next; fix is Next 16, a major upgrade). Dev only: Vitest chain (fix is Vitest 5, major). Left deliberately; upgrade and re-run tests |

## Acceptance (spec 31)

| ID | Status |
|---|---|
| AR-001 Balanced journals | 🟢 unit and integration tests exist; run them |
| AR-002 Atomic posting | 🟢 integration test exists; run it |
| AR-003 Duplicate prevention | 🟢 idempotency + duplicate invoice index |
| AR-004 Closed periods | 🟢 integration test exists; checklist added |
| AR-005 Tenant isolation | ✔ query filters/RLS checks; PostgreSQL evidence covers company-scoped evidence, scheduled-job tenant context and financial-report source isolation. CSV exports are client-side serialisations of the authenticated report response, not a separate server data source. No shared application cache or asynchronous export worker is currently present; future queued payloads must carry and validate company/tenant identity. |
| AR-006 Segregation of duties | 🟢 |
| AR-007 Approval integrity | 🟢 |
| AR-008 Statement reconciliation | 🟢 |
| AR-009 Sub-ledger reconciliation | 🟢 |
| AR-010 Audit evidence | 🟢 |
| AR-011 Database integrity | ✔ triggers, constraints; 🟢 migration job |
| AR-012 Automated schedules | 🟢 |
| AR-013 Backup and recovery | ✔ restore test; real RTO to be measured on your data |
| AR-014 Production integrations | ⛔ provider-specific sandbox certification, ZIMRA device registration and production SMTP/provider credentials remain external prerequisites |
| AR-015 Operational monitoring | 🟢 health, dashboard, correlation ids, runbooks |

**Classification (spec 32).** The module rows below describe implementation and test evidence; they are not blanket customer-acceptance certificates. Current production RLS, Render deployment, scheduler and recovery evidence is authoritative in the 15 December milestone at the top of this tracker. Remaining release gates include authenticated public-API tenant acceptance, owner-approved RPO/RTO, PITR verification, worker/retention decisions, provider certification or explicit scope-out, jurisdictional legal approval and final independent business/security sign-off. Do not treat a green CI run as production deployment or statutory certification.


- **Procurement lifecycle UI verification:** workflow [#46917283907](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46917283907) passed: backend 463/463 tests, frontend typecheck/tests/production build, migration drift, clean database installation and RLS hardening. Frontend request-builder tests cover all 12 action definitions, related-event mapping, idempotency-key preservation and invalid request-body rejection.


- **Scheduled-job tenant isolation verification:** `ScheduledJobsTenantIsolationIntegrationTests` proves a job is given the owning active tenant/company context, can see only that tenant's company graph, and is skipped when the owning tenant is inactive. Workflow [#46918315930](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46918315930) passed with backend **464/464**, frontend typecheck/tests/build, migration drift, clean install, RLS and backup/restore checks.


- **Commitment adjustment increment (PR #28):** added a permission-protected transactional adjustment endpoint. Adjustments are append-only ledger entries with signed deltas and idempotency; reductions cannot fall below realised expenditure; increases beyond available budget require an exact, independently approved budget-override workflow. This does not change the PO total and is not yet wired to executed contract amendments. PostgreSQL regression/concurrency tests and integrated PO change-order workflow remain outstanding.

- **Procurement decision replay hardening (3 December 2026):** amendment review, amendment execution and contract-to-PO link review retries now require the same actor and exact original decision/instrument payload. Conflicting reuse of an idempotency key is rejected; the original event remains immutable. PostgreSQL integration assertions cover changed reviewer, changed decision, changed executor and changed signed-document digest. These tests are added but not yet executed on the current head. This does not implement the separately approved PO change order or amendment-to-PO/commitment orchestration.

- **Signed commitment-ledger database enforcement:** corrected the EF constraint and model snapshot to permit signed commitment amount deltas; extended the PostgreSQL append-only trigger to reconcile Adjusted events against the prior outstanding balance and current active commitment. The same trigger continues to validate realisation, release and cancellation separately. Build and PostgreSQL migration/test verification are pending on the latest head.

- **Commitment-ledger EF drift correction (3 December 2026):** CI identified the convention-created `IX_CommitmentLedgerEntries_CommitmentId` foreign-key index as missing from the migration and model snapshot. Added the index to the migration and snapshot; the existing unique `(CompanyId, CommitmentId, Sequence)` index remains in place. Verification is running in GitHub Actions run #1785. Do not treat migration readiness as passed until drift, clean install and hardening steps complete.

- **Commitment-ledger verification (3 December 2026):** First complete backend execution reached 491 tests: 476 passed, 15 failed. The failures identified regression issues in company base-currency lookup under the tenant EF filter, AP validation ordering for deliberately empty-line negative tests, missing authenticated actor context in older public-sector integration fixtures, and a legacy AP-linked PO fixture without its now-required currency. Corrected the company lookup to use the exact company ID while retaining database RLS, restored PO currency validation precedence, supplied authenticated actors in the affected tests, and set the AP-linked fixture's immutable currency. The standstill date assertion now uses a deterministic 2 December 2026 clock. Run #1792 is verifying the correction set; this area remains unverified until backend and migration jobs pass.
## Procurement change-order orchestration — verified 3 December 2026

This section supersedes the earlier entries above that describe PO change-order execution and amendment-to-commitment orchestration as outstanding.

- Implemented the end-to-end one-contract/one-PO change-order lifecycle in ProcurementLifecycleService: proposal, independent review, signed execution, append-only lifecycle events and audit records.
- A proposal is bound to the latest executed contract amendment and an independently accepted contract-to-PO link. It snapshots the PO header, complete line schedule, vendor, fund centre, currency, commitment amount/realised amount and line hash.
- Existing PO lines must be supplied exactly once. Item identity is retained; received quantities cannot be reduced; a received line cannot be repriced; new lines must reference active company inventory items at review and execution; revised PO total must reconcile to the amendment value and cannot fall below realised AP expenditure.
- Review is independent of the proposer, original contract executor, contract-link proposer/reviewer and amendment proposer/reviewer/executor. Execution is a further actor, independent of all prior actors, and requires the exact reviewed SHA-256 digest, signed instrument evidence and signatory/authority evidence.
- Execution revalidates under the existing budget → PO → commitment advisory locks, then applies PO header/line changes and the signed commitment adjustment inside one outer database transaction. Failed budget override and stale snapshots leave the commitment and PO unchanged.
- Positive increases above available budget require an exact, independently approved PublicSectorBudgetOverride workflow for the same PO, fund centre, executor, delta and reason. Successful increases and reductions append signed Adjusted ledger entries; realised AP expenditure is preserved.
- Idempotency is actor and signed-instrument-payload bound. PostgreSQL concurrency coverage verifies that concurrent same-key execution attempts create one execution event and one commitment movement.
- Added eight PostgreSQL integration tests in ProcurementChangeOrderIntegrationTests: successful atomic execution/replay; failed override rollback; exact approved override success; received-line repricing/quantity restrictions; concurrent execution; stale PO snapshot; realised-AP floor; and original contract executor segregation.
- Added public-sector lifecycle UI actions and frontend source-event mapping/tests for proposal, review and execution. The operational interface remains JSON-backed rather than guided field-by-field forms.
- The workflow does not create a payment schedule or GL journal. It supports one contract linked to one PO; multi-PO allocation remains unsupported. Legal variation grounds/thresholds, formal delegation-register validation, cryptographic signatory verification, provider-verified performance security and external PRAZ/e-GP integration remain external/legal acceptance gates.

**GitHub Actions run #1822 passed on commit `1a2a4307bd97e738c1fc974843031f9852d79090`:**
- Backend build and **499/499 unit/PostgreSQL integration tests passed**.
- Frontend typecheck, tests, production build and dependency audits passed.
- EF model/migration drift check and clean PostgreSQL database installation passed.
- Hardening scripts were idempotent; least-privilege runtime role and API boot with RLS passed.
- Backup/restore round-trip and RLS rollback verification passed.

PR #28 remains draft and unmerged. `main` remains unchanged.


## Procurement lifecycle consolidation — 6 December 2026

- PR #53 now contains the Section 69 file-governance work, source-backed legacy schedule backfill, prequalification workflow, dedicated staff bid-capture permission, and the committee amendment/recusal controls originally developed on PR #52.
- Committee appointment amendments are append-only and restricted to before evaluation; they supersede the latest appointment, preserve the statutory roster composition, and cannot reinstate recused or previously conflicted members. Independent post-appointment recusals immediately remove the member from scoring. Effective committee composition and active-user status are rechecked before evaluation and scoring.
- Bid capture is staff-mediated and protected by public-sector.tenders.bids.submit, distinct from public-sector.tenders.award. No anonymous bidder endpoint is exposed.
- Award finalisation now allows only the enumerated pre-award evidence events (opening minutes, committee/PMU route, prequalification and Section 69 file-register records); post-award notices, challenges, contract, publication and payment events remain blocked until award finalisation.
- CI run #2054 identified one test failure caused by the pre-award allowlist omitting prequalification/file-register events (518 passed, 1 failed). The allowlist correction is on the current branch; run #2055 is the verification run. Do not mark this consolidated batch verified until all three jobs pass.
- Internal status: the controlled method catalogue and structured evaluation-report workflow are implemented and tested. The report snapshot binds eligible bids, amounts, currency, scores and locked weights; the Section 69 register verifies stored bytes/digests and independent review. Independent parsing of the report's contents and cryptographic signature verification remain acceptance work.
- Remaining external/legal gates: public vendor self-registration, full DMS binary upload/byte verification and final notification-delivery receipts; live PRAZ/e-GP integrations; external statutory identity/signatory verification; independent performance-security issuer confirmation; qualified e-signature/physical witness verification; and production DMS/object-store/WAL/backup expiry and secure-erasure controls.

PR #52's committee changes are included in PR #53; keep PR #52 draft and do not merge it separately. PR #53 remains draft and unmerged. main is unchanged.


### Structured evaluation-report control — 6 December 2026

- Added a Section 69 file-version-bound evaluation-report attestation and independent review workflow.
- The server snapshots all timely eligible bids and the locked price/technical/local-content score weights; recalculates weighted totals; checks the recommended vendor against the authoritative ranking; and records criteria, responsiveness, arithmetic, currency and signed-report evidence references.
- Award approval and final award now require the latest accepted, retained, non-held report version, an accepted independent structured review and an unchanged bid/score/weight/ranking snapshot. Any new report revision or changed bid snapshot invalidates the earlier attestation.
- Added separate permissions for report submit and review, separate API routes, and PostgreSQL regression coverage for incorrect recommendation, missing attestation, revision invalidation and accepted review.
- The report/signature evidence references are still human-reviewed references: cryptographic signature verification, independent parsing of report bytes, authoritative criteria/standard-document catalogue and per-bid calculation-evidence verification remain acceptance work.
- Current head CI run #2069 is verifying the new workflow; do not mark this batch verified until all three jobs pass.


## Procurement method and standard bidding-document register — 6 December 2026

- Implemented company-scoped versioned catalogue records with method/category/scope, declared working-day rule, PRAZ standard-document reference/version/SHA-256, legal-source and evidence references, and effective dates.
- Added separate method-catalogue draft/manage and independent-approval permissions; self-approval is prohibited.
- Added tender-level selection of an approved/effective version before any bid is received; the selection cannot be overwritten through the normal endpoint. Once a company has an approved catalogue entry, bid receipt and evaluation are blocked until the tender selects a current approved/effective version.
- Added PostgreSQL integration tests for tenant/company isolation, digest validation, effective dates, maker-checker separation, version increments and idempotency.
- Verified by workflow [#47661940024](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47661940024): 524/524 backend/PostgreSQL tests and all frontend/migration jobs passed. The catalogue is not legal validation of source documents, and method-specific deadline enforcement beyond existing competitive bidding remains open.


- **Procurement method catalogue verification — 6 December 2026:** workflow [#47661940024](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47661940024) passed: backend/PostgreSQL **524/524**, frontend typecheck/tests/build, migration drift, clean install, hardening, RLS/non-owner runtime boot and backup/restore. The test suite includes maker-checker, effective dates, digest validation, company isolation, idempotency, approval replay and fail-closed bid/evaluation gates when an approved catalogue exists.


- **Bid currency integrity:** public opening now rejects a bid currency that differs from the approved procurement estimate currency; evaluation revalidates the opening register's complete bid set and currency before scoring. Regression test added. Multi-currency tenders remain unsupported pending an independently approved date-specific FX conversion workflow; no FX rate is fabricated.


- **Bid-currency and evaluation evidence control (6 December 2026):** opening rejects mixed currencies and currencies inconsistent with the approved estimate; bid-security currency codes are validated; scoring/award progression revalidates the opening register against the complete bid population and exact amounts; evaluation-report snapshots now bind bid currency. Tests cover opening, scoring, award and post-attestation tampering. Multi-currency FX conversion remains outstanding pending an authoritative rate source and independent approval workflow. Workflow #47663762424 (#2121) passed 524/524 backend/PostgreSQL tests, frontend typecheck/tests/build and migration/RLS/backup checks. Follow-up workflow [#47663778219](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47663778219) also passed all three jobs, including **524/524 backend/PostgreSQL tests**, frontend checks/build and migration/RLS/backup verification. It covers the final evaluation-snapshot and legacy-sentinel corrections.


- **Bid currency verification — 6 December 2026:** workflow [#47663762424](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47663762424) passed all three jobs: backend/PostgreSQL **524 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build passed; migration drift, clean install, hardening, RLS runtime boot and backup/restore passed. This run verified the mixed-currency opening rejection, bid-security currency validation and PMU empty-opening compatibility. Workflow [#47667172573](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47667172573) passed all three jobs, including backend/PostgreSQL 525/525, frontend checks/build and migration/RLS/backup verification. It includes the multi-PO allocation and amendment reconciliation changes.


- **Restricted vendor portal (6 December 2026):** added tender/vendor-scoped, expiring hashed-token invitations, revocation on reissue, anonymous read access limited to the invited tender, one-bid submission with evidence reference/digest, exact retry semantics and SMTP invitation dispatch when configured. The supplier UI is `/vendor-portal`; the API validates the same vendor eligibility, prequalification, method-selection and deadline rules as staff capture. PostgreSQL integration coverage added. Remaining boundary: existing vendors only; no public registration, binary file upload/byte verification, or final SMTP delivery receipt.


### Multi-PO contract allocation and milestone controls — 6 December 2026

- Replaced the one-contract/one-PO restriction with multiple independently reviewed allocations against one executed contract.
- Each PO must belong to the same company and awarded vendor, use the contract currency and the active matching commitment, and have its own approved total. Pending and accepted allocations are serialised and cannot exceed the latest executed contract value; duplicate PO allocation is rejected.
- Payment milestones reference the latest accepted allocation for the specific PO. Each PO has its own remaining milestone capacity, and aggregate current PO totals cannot exceed the current contract value. Partial encumbrance remains valid; payment cannot exceed the approved PO/contract ceilings.
- Every accepted PO allocation must be reconciled through its own independently reviewed and executed PO change order before a subsequent contract amendment can be proposed. The latest accepted allocation per PO is used for that reconciliation.
- PostgreSQL regression coverage allocates an amended contract across two POs (700 + 400), verifies independent acceptance, duplicate and over-allocation rejection, and separate 700/400 payment milestones.
- Verified by workflow [#47667172573](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47667172573): backend/PostgreSQL 525 passed, 0 failed, 0 skipped; frontend and migration/RLS/backup jobs passed. Workflow [#47667453494](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47667453494) passed all three jobs, including 525/525 backend/PostgreSQL tests, frontend checks/build and migration/RLS/backup verification. It also covers hashed-token persistence and tamper rejection.

### Restricted vendor portal — 6 December 2026

- Invitation-only supplier portal at /vendor-portal; API endpoints are tender/vendor/company scoped and rate-limited.
- Tokens are high-entropy, stored only as SHA-256 hashes, expire within 1–168 hours, are sent in a request header rather than a URL, and are revoked when a replacement invitation is issued, including after bid submission.
- Suppliers can view only their invited tender and submit one bid with a document-storage reference and supplied SHA-256 digest. Exact retries replay the original submission; changed payloads are rejected. The normal vendor eligibility, prequalification, procurement-method and server-side deadline checks remain in force.
- SMTP invitation sending is optional and requires VendorPortal:BaseUrl and SMTP configuration. The result is explicitly labelled AcceptedBySmtpRelay; it is not treated as proof of final delivery.
- Boundaries: existing vendor records only (no public registration); the portal records a DMS reference and digest but does not upload or independently hash binary document bytes; provider delivery receipts remain outstanding.


## Procurement readiness reconciliation — 6 December 2026

This section supersedes earlier readiness statements in this tracker that describe the vendor portal's public registration and binary evidence upload as outstanding.

### Verified internal capabilities
- Vendor self-registration, email verification, staff-controlled eligibility approval, tender invitation access, server-side binary evidence upload and server-calculated SHA-256 verification are implemented. Email verification alone does not grant procurement eligibility.
- AP direct settlement revalidates active supplier/payment hold, invoice supplier/status/currency/match state, positive allocations and procurement milestone certification under deterministic invoice and PO/commitment locks.
- The AP currency-mismatch regression and corrected vendor-registration eligibility test passed in GitHub Actions workflow [#47679393450](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/47679393450). Backend/PostgreSQL, frontend, migration drift, clean install, RLS, hardening and backup/restore jobs all passed.
- The standalone AP hardening PR #33 and committee integration PR #52 are closed as superseded by the consolidated procurement review branch. Neither was merged independently.

### Remaining acceptance and deployment gates
- External PRAZ/e-GP and statutory identity/signatory verification require authoritative API specifications, trust configuration and credentials.
- Qualified digital-signature verification requires the approved trust anchors, revocation policy and signature format. Uploaded signature evidence is not itself cryptographic validation.
- Independent performance-security issuer confirmation requires issuer-side verification channels or APIs.
- Third-party DMS, final notification-delivery receipts and outbound payment disbursement require provider specifications, credentials and sandbox/production access. The first-party evidence repository and SMTP relay acceptance are not substitutes for provider-side delivery/issuer confirmation.
- Multi-currency bid evaluation remains fail-closed until a date-specific FX source, evidence record and independent approval workflow are implemented. No exchange rate is inferred.
- Object-store version expiry, immutable-copy/WAL retention and secure-erasure verification must be configured and tested in the target hosting environment.

These are not marked complete by internal mocks, evidence references or successful local database tests. PR #53 remains draft and unmerged; `main` is unchanged.


## Procurement control hardening and verification — 8 December 2026

- Corrected the sequential PO change-order regression expectation to match the immutable opening-balance event semantics.
- Hardened AP settlement at the service boundary: validates positive allocations, active supplier/payment holds, invoice supplier/status/currency/match state and procurement milestone certification; acquires deterministic invoice and sorted PO/commitment locks before settlement.
- Corrected the vendor self-registration test so email verification does not grant procurement eligibility; staff approval remains separate and requires current statutory evidence.
- Hardened asset verification batches: batch numbering is transaction-locked; scans and closure share a batch lock; cross-company batch access, blank/oversized and duplicate tags, and scans after closure are rejected; completion is idempotent.
- Re-verifies the retained evaluation-report object bytes, byte length, SHA-256 and storage-verification evidence at report attestation/review and award-readiness checks. A tampered or unavailable retained object fails closed.
- Enforces procurement-method-specific working-day minimums at method selection and again at bid receipt/evaluation against the latest approved calendar. The catalogue cannot shorten the statutory schedule.
- Added PostgreSQL regression coverage for the above controls and corrected test fixtures for effective dates and independent storage-verifier injection.

**Verification:** GitHub Actions run [#48012603007](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48012603007) passed on code head `20868f6d306e71815d3e8ddf5cb6fdfb0cbf3ae8`:
- Backend build and PostgreSQL/unit tests: **528 passed, 0 failed, 0 skipped**.
- Frontend typecheck, tests, production build and dependency checks: passed.
- Migration drift, clean PostgreSQL install, hardening idempotency, least-privilege runtime role, API boot with RLS, backup/restore and RLS rollback: passed.

The remaining acceptance gates are provider/legal/deployment dependent: cryptographic signature and trusted signatory verification; external PRAZ/e-GP and statutory identity; independent performance-security issuer confirmation; third-party DMS/notification/payment-provider receipts; authoritative date-specific FX source and approval workflow; and production object-store version expiry, immutable backup/WAL retention and secure-erasure verification. These are not represented as complete without provider specifications, trust anchors, credentials and deployment configuration. PR #53 remains draft and unmerged; `main` is unchanged.

**Final branch-head verification — 8 December 2026:** the documentation-only readiness reconciliation commit was also exercised by workflow [#48013641055](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48013641055) on PR head `54045c1cdf02815ce6e33745c025a069a6db8f02`. All three jobs completed successfully: backend build and PostgreSQL/unit tests **528 passed, 0 failed, 0 skipped**; frontend typecheck/tests/production build passed; migration drift, clean install, hardening, RLS runtime boot, backup/restore and rollback checks passed. The NuGet vulnerability audit reported no vulnerable direct or transitive packages. Existing compiler/analyser and Node deprecation warnings remain non-failing and are not represented as fixed.

## External acceptance and production gate implementation — 8 December 2026

- Added `scripts/procurement-deployment-gate.sh`: production deployment now has a fail-closed preflight for strong production secrets, HTTPS origins, RLS, encrypted/off-site backup configuration, WAL archive command/retention, object-store expiry/immutable retention configuration, provider endpoints/credentials/trust bundles and a detached-signature-approved acceptance manifest.
- The acceptance manifest requires explicit accepted evidence references for PRAZ/e-GP, statutory identity, qualified signatures, performance-security issuer confirmation, third-party DMS, final notification delivery, payment disbursement, authoritative FX, object-store retention, WAL retention and secure erasure. Its detached signature is verified against a public key whose SHA-256 fingerprint is separately pinned.
- Added `scripts/test-procurement-deployment-gate.sh` and a blocking CI step. The test creates an ephemeral signed fixture and verifies successful validation plus rejection of missing provider credentials, disabled RLS and tampered manifest bytes. This tests gate behavior only; it is not provider acceptance.
- Production Compose now forces API RLS on and configures PostgreSQL `wal_level=replica`, `archive_mode=on` and `archive_timeout=300`; an operator-supplied tested `POSTGRES_WAL_ARCHIVE_COMMAND` is mandatory. The deployment guide requires RLS hardening to be applied before API startup.
- Documented provider configuration groups, signed-manifest requirements and deployment sequence in `docs/OPERATIONS.md`.

**Not falsely marked complete:** the live provider adapters and their contract-specific sandbox/live tests still cannot be implemented or accepted without the provider API specifications, credentials, trust roots, callback contracts and sandbox access. In particular, the first-party internal evidence and authority adapters are not PRAZ/e-GP, statutory identity, qualified signature, security issuer, third-party DMS, delivery-receipt, payment-disbursement or authoritative FX integrations. Production object-store version expiry, immutable copies, actual WAL delivery/PITR and secure-erasure receipts also require the selected hosting/provider configuration and external test evidence. The signed manifest must remain unaccepted until those real tests have been executed by authorised operators.

### Production database isolation follow-up — 8 December 2026

- Replaced the production API's use of the database-owner login with a dedicated `apex_app` role. `scripts/provision-runtime-role.sh` idempotently creates/rotates the role, grants only schema usage, DML, sequence and function access, sets migration-owner default privileges, and asserts the role is not superuser, `BYPASSRLS`, database creator or role administrator.
- Production Compose runs the provisioner as a one-shot dependency and connects the API using `APEX_RUNTIME_PASSWORD`; database-owner credentials remain confined to migration/backup/provisioning operations.
- CI's PostgreSQL RLS boot job now uses the same provisioner script as production rather than duplicating SQL grants. This gives the runtime-role provisioning path a live PostgreSQL integration check.
- Updated `.env.example` and operations guidance for the runtime password, mandatory production RLS, and WAL archive command.
- Verification is pending on the current branch head; no pass is claimed until the updated migration/RLS job, including the shared provisioner script, completes successfully.



---

## Procurement external integration readiness — 8 December 2026

- Added [the procurement external-integration readiness and placement blueprint](PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md). It defines safe interim workflows, exact existing extension ports and proposed adapter locations, connector-specific acceptance packs, pre-integration test layers, failure-injection requirements and provider acceptance evidence.
- This is an integration design and readiness control, not evidence that any external provider has accepted or connected. Mandatory PRAZ/e-GP, statutory identity, qualified signature, security issuer, third-party DMS, notification, payment, FX, object-retention, WAL/PITR and secure-erasure gates remain open until their real provider/target-environment tests pass.
- Dependency remediation is version-specific against the current frontend lockfile: nested Next.js PostCSS 8.4.31, cross-spawn 7.0.6 and tinypool 1.1.1. The blueprint records safe target versions and compatibility constraints; no dependency is marked fixed until npm regenerates the lockfile and the complete suite passes.


---

## Frontend dependency remediation — 8 December 2026

- Replaced the vulnerable Vitest 2 toolchain with Vitest 4.1.12. Vitest 4 removes Tinypool from its worker architecture, eliminating the critical Tinypool dependency rather than overriding it across a major-version boundary.
- Upgraded the frontend toolchain to Vite 7.3.7 and ESLint 9.39.2; moved CI to Node 22.12.0 to satisfy current Vite/Vitest engine requirements.
- Added npm overrides for PostCSS 8.5.34 (including Next.js's pinned nested PostCSS) and cross-spawn 7.1.2.
- Updated frontend CI to regenerate the lockfile from the manifest, apply non-breaking npm audit fixes, run the production and complete dependency audits as blocking checks, and upload the generated lockfile/audit evidence.
- **Pending verification:** the package manifest and CI changes are committed, but the regenerated lockfile has not yet been persisted to the branch. No new GitHub Actions run has been returned for the current head SHA, so these dependency changes are not yet verified and no vulnerability is marked remediated. The lockfile artifact must be committed after the workflow succeeds, followed by verification of the committed head.


---

## Procurement consolidated status and current verification boundary — 8 December 2026

**Scope:** PR #53, branch `feature/procurement-file-governance-20261206`. This entry supersedes older procurement notes where they describe an earlier implementation state. It does not change the base branch or authorise merge/deployment.

### Implemented internally

- Section 69 tender file register with confidentiality-classified reads and granular permissions.
- Authority-referenced retention schedules, document-type matching, effective-date checks, calculated expiry and disposal eligibility.
- Append-only legal-hold placement/release events, tender-wide or document-specific scope, and independent release control.
- First-party `APEX-EVIDENCE` storage verification by re-reading stored bytes and checking tenant/company/tender scope, byte length and SHA-256 at registration, review and disposal.
- First-party `APEX-EVIDENCE-AUTHORITY` checks for active company identity, procurement-evidence permission, action-bound evidence and current unrevoked delegations. This is internal authorisation/evidence validation, not a statutory registry lookup.
- Controlled disposal that revalidates retention, legal holds, authority and object integrity; erases online stored content transactionally; preserves digest/byte-count tombstone and immutable disposal event; and denies ordinary downloads with HTTP 410 and an audit event.
- Procurement method and standard bidding-document catalogue with versioning, independent approval, effective-date checks and fail-closed tender selection gates.
- Tender schedule backfill, prequalification, bid-submission permissions, vendor portal, bid currency controls, immutable opening/evaluation snapshots, structured evaluation-report attestation/review and award-readiness revalidation.
- Committee appointment amendments and recusal controls; AP settlement revalidation and deterministic locking.
- Production deployment preflight requiring production configuration, RLS, off-host/encrypted backup and WAL settings, provider credentials/trust material and a signed acceptance manifest. CI fixtures test acceptance/rejection behaviour only.
- Production runtime database role is separated from the database owner; CI provisions the restricted `apex_app` role and boots the API with RLS enabled.

### Verification evidence — distinguish tested head from current head

The last complete full verification explicitly recorded in this PR is workflow [#48015961396](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48015961396), on code head `ba6660f0748f31ed4ea87ccaa7baa9423a60cb7f):

- Backend build and PostgreSQL integration suite: **528 passed, 0 failed, 0 skipped**.
- Frontend typecheck, tests and production build: passed.
- EF model/migration drift, clean PostgreSQL install, hardening idempotency, least-privilege runtime-role provisioning, API boot with RLS under the non-owner role, backup/restore round-trip, signed deployment-gate self-tests and RLS rollback: passed.

This is not a current-head result. Later dependency-manifest/workflow changes have not received a fresh complete run. Do not carry forward the 528-test pass as evidence for the current dependency state.

### Dependency remediation — not yet fixed/verified

The frontend manifest now requests Vitest 4.1.12, Vite 7.3.7, ESLint 9.39.2, PostCSS 8.5.34 and cross-spawn 7.1.2. The committed lockfile is stale relative to that manifest: it still records Vitest 2.1.9, Vite 5.4.21, root PostCSS 8.5.32, nested Next.js PostCSS 8.4.31 and cross-spawn 7.0.6. The lockfile also retains the old root manifest ranges for ESLint, PostCSS and Vitest.

Required to close:
1. Regenerate and review `frontend/package-lock.json` against the updated manifest using the intended Node/npm toolchain.
2. Inspect the resolved dependency tree and full/production `npm audit` output; correct all fixable findings without an unreviewed forced major upgrade.
3. Commit the lockfile and restore deterministic CI installation with `npm ci`; do not mutate the lockfile during the verification job.
4. Run frontend typecheck, tests, production build, production/full dependency audits, and the complete backend/PostgreSQL, migration/RLS, hardening, backup/restore and deployment-gate suite on the exact final PR head.
5. Record the exact head SHA, run URL, test counts, audit result and any remaining accepted exceptions here and in the PR summary.

### External acceptance — outstanding / externally blocked

| Gate | Current state | Evidence required to close |
|---|---|---|
| PRAZ / e-GP | Internal export/operator evidence only; no live acceptance | Provider specification, credentials, sandbox contract tests, publication/submission receipts and independent acceptance |
| Statutory identity / appointment / delegation | Internal company identity and delegation checks only | Authoritative registry integration, trust configuration and independently verified registry response |
| Qualified signatures / revocation | Uploaded bytes/digests and signer claims can be retained; no qualified validation | Trusted PKI roots, certificate/revocation and timestamp validation, provider test vectors and accepted signature profile |
| Performance-security issuer | Instrument metadata and issuer-contact evidence only | Independent issuer confirmation of authenticity, amount, beneficiary, currency and validity |
| Third-party DMS | First-party tenant-scoped evidence repository works internally | Provider contract/sandbox, object version and retention proof, deletion receipt and independent byte verification |
| Notifications | Outbox/manual dispatch; submission is not delivery | Authenticated provider delivery/bounce receipts reconciled to notification events |
| Payments | Approved instructions and reconciliation controls; no external disbursement acceptance | Bank/payment-provider sandbox and production acceptance, settlement/reversal receipts and reconciliation |
| Authoritative FX | Controlled manual provenance workflow; no authoritative feed acceptance | Approved rate provider/source, credentials, effective-dated rates, independent approval and variance tests |
| Object retention / immutability | Local evidence and retention policy controls only | Target object-store versioning/object-lock configuration, retention expiry and provider evidence |
| WAL / PITR | Production archive configuration and CI backup/restore tests | Continuous target-environment WAL archive validation and isolated point-in-time restore drill with measured RPO/RTO |
| Secure erasure | Online content disposal/tombstones; backup copies may persist | Provider/operations evidence covering replicas, snapshots, WAL and backup expiry/erasure |

### Current state and release decision

- **Implemented internally:** the controls listed above, subject to exact-head verification.
- **Fixed and verified on a later head:** only items with a corresponding completed CI run and explicit evidence; do not infer from historical results.
- **In progress:** dependency lockfile remediation and current-head verification.
- **Outstanding:** all external acceptance gates in the table and production-specific recovery/retention evidence.
- **Merge:** **NOT APPROVED**.
- **Production deployment:** **BLOCKED**.
- **Main branch:** unchanged by this PR; PR remains draft and unmerged.

The integration placement, interim operating rules and provider test packs are maintained in `docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md`. Operational deployment sequencing and environment configuration are in `docs/OPERATIONS.md`.


### CI dependency-remediation evidence correction — 8 December 2026

- Found and corrected a workflow artifact-path defect: the frontend job runs with `working-directory: frontend`, so the previous `frontend/package-lock.json` and `frontend/npm-audit.json` artifact paths incorrectly pointed to a nested `frontend/frontend` directory.
- Workflow commit `1fb4e8cb265bd182b064eab91ed873be43941f4c` now uploads the lockfile and audit evidence using paths relative to the frontend working directory.
- The job now captures the complete resolved dependency tree, explicitly inspects PostCSS, cross-spawn and Tinypool, and records separate full-tree and production audit JSON files.
- **Status: workflow correction committed; execution not yet verified.** No claim is made that the lockfile has been regenerated, advisories have been cleared, or frontend tests/build have passed on this change. A fresh Actions run and review of the generated artifacts remain mandatory.


### Manual verification trigger — 8 December 2026

- Added the `workflow_dispatch` trigger to `.github/workflows/build.yml`, preserving the existing `push` and `pull_request` triggers. This makes the same full backend, PostgreSQL, migration/RLS, backup/restore, frontend and dependency-audit workflow manually runnable from GitHub Actions when a branch event has not started it.
- Workflow change commit: `6e526bf7bc319ad9bfcdac16a0b85fe437fe100a`.
- The connected GitHub integration available in this session has no workflow-dispatch operation. It can inspect runs and rerun existing failed jobs, but cannot start a new manual run. The current head still has no associated pull-request or push run. Therefore this trigger is committed but the run is not executed or verified here.
- Next verification remains: start the workflow against this PR branch, inspect the generated lockfile/audit artifacts, persist and review the lockfile, then rerun the full suite on the exact final commit. Merge remains NOT APPROVED; production deployment remains BLOCKED.


### PR workflow activation correction — 8 December 2026

- PR #53 is stacked on `feature/procurement-file-register-section69-20261206`. GitHub evaluates pull-request workflow triggers from the base branch; the base branch's workflow did not include the current procurement verification workflow or its manual trigger, and its push trigger covered only `main`.
- Updated the PR base branch workflow in commit `2f3c5b09c2912dda1c1f61bb4ce921bad42a1925` to use the full procurement verification pipeline and explicitly run on pushes to the PR #53 head branch, while preserving pull-request and manual triggers.
- This addresses workflow activation configuration; it does not itself constitute a test run. The frontend lockfile remains unverified until npm generates and the audit/test pipeline validates it. No test pass is claimed by this entry.


### Verification attempt after workflow activation correction — 8 December 2026

- PR head after the workflow-base and tracker updates: `1c1aa81c09db1bdd9c5906cf3f363c92e83371c6`.
- Queried GitHub Actions for both `push` and `pull_request` runs associated with that exact SHA. GitHub returned no runs for either event.
- The connected GitHub integration exposes run inspection and rerun operations, but no operation to dispatch a new workflow. There is no existing run to rerun. Therefore no new backend, PostgreSQL, frontend, migration/RLS, dependency-audit or deployment-gate test result can honestly be reported from this session.
- The lockfile remains stale in the repository. The workflow can generate and audit a candidate lockfile when it runs, but that artifact has not been produced or reviewed. Do not mark the dependency remediation complete or approve merge/deployment on the basis of historical CI runs.


### PR head workflow trigger and branch divergence check — 8 December 2026

- Updated `.github/workflows/build.yml` on the PR head itself in commit `2037f90165c3fcc5283467f9a79fd619745f05ed`, adding `feature/procurement-file-governance-20261206` to the push trigger. This complements the workflow correction on the stacked base branch and ensures the head branch's own workflow definition includes its push trigger.
- Queried Actions for both `push` and `pull_request` events on that exact commit; neither query returned a run. No test result is inferred from the trigger configuration.
- Compared the current PR refs: the head is 336 commits ahead and 6 commits behind the base, with GitHub reporting the PR as not mergeable. This is a separate integration issue requiring branch reconciliation; the available GitHub actions do not expose a safe merge-base/update-branch operation. No force update or retargeting was attempted.
- The frontend package lock remains inconsistent with the manifest (notably ESLint 8 vs 9, PostCSS 8.4 vs 8.5, Vitest 2 vs 4, and missing root Vite declaration). The workflow's lockfile-generation step is configured, but there is no generated artifact until CI actually executes.


## Statutory procurement threshold and committee-routing reconciliation — 8 December 2026

- PR #50 records the statutory evaluation route from the evidenced estimate and FX basis. Above-threshold tenders require an appointment event with one non-voting PMU adviser and at least three distinct voting members covering requirements/technical specifications, finance and additional technical/legal/financial/commercial expertise. Appointment evidence and conflict declarations are mandatory; conflicted members cannot vote.
- The threshold source is S.I. 5 of 2018 as amended by S.I. 219 of 2020, regulation 10(2) and (7)-(9), read with the PRAZ Zimbabwe Procurement Guidelines, Module 6 (issued 29 May 2019). CI evidence for PR #50 is recorded in workflow #47636912313 (515 backend/PostgreSQL tests; frontend and migration/RLS checks passed).
- Thresholds remain code-versioned pending a dynamic, independently approved schedule and written legal/PRAZ confirmation of the equal-to-or-above boundary. Legacy tenders without an evidenced estimate/threshold assessment remain blocked until source-backed backfill is complete.
- Committee appointment amendments and post-appointment conflict/recusal changes are implemented in the current branch, but formal external signatory-authority verification and legal/PRAZ confirmation remain outstanding.


---

## Final CI, lockfile and stacked-branch reconciliation — 8 December 2026

This entry supersedes the earlier pending-verification and stale-lockfile statements above. Those earlier entries remain as historical records of the state before the final dependency and branch corrections.

### Exact verified implementation head

- PR #53 verified implementation head: `fb4b0c14e1962b5bf382108d2563080a0b115766`.
- PR #53 stacked base: `feature/procurement-file-register-section69-20261206`, at `349159519de15c620875b5873dbc6634cac597e1`.
- GitHub comparison: **358 commits ahead, 0 behind**; PR #53 reports **mergeable / clean**.
- PR #51 head: `349159519de15c620875b5873dbc6634cac597e1`; its base is `feature/procurement-evaluation-committee-controls-20261206` at `2304ff0697e9cc38ddb0b04e7411ecd9b3dc9608`. GitHub comparison: **27 commits ahead, 0 behind**; PR #51 reports **mergeable / clean**.
- The stacked order is preserved. Neither PR was retargeted to `main`; `main` was not modified.

### Dependency lockfile — committed and verified

- The generated `frontend/package-lock.json` is committed in `d662354b9b26024ea37b70bb0de4fe1b921ce89b`; its Git blob is `62dcf5d7763eb23ebfe8e653e968ebd895a22c83`.
- Lockfile version 3 records the manifest's current root versions: ESLint 9.39.2, PostCSS 8.5.34, Vite 7.3.7 and Vitest 4.1.12.
- The verification workflow no longer deletes/regenerates the lockfile or applies `npm audit fix`. It runs `npm ci` against the committed lockfile and then `git diff --exit-code -- package-lock.json` to prove the clean install did not modify it.
- Production and full-tree `npm audit` both report **0 vulnerabilities**. The resolved dependency tree reports no problems.

### Final CI evidence

Both final workflow runs completed successfully on the exact implementation head above:

- Pull-request run [#48032534392](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48032534392): all three jobs passed.
- Push run [#48032527229](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48032527229): all three jobs passed.
- Backend/PostgreSQL suite: **528 passed, 0 failed, 0 skipped**.
- Frontend: committed-lockfile `npm ci`, lockfile immutability check, dependency-tree inspection, typecheck, tests, production build, production audit and full-tree audit all passed.
- Migration/operations: EF model/migration drift, clean PostgreSQL install, hardening idempotency, least-privilege runtime role, API boot with RLS, backup/restore, production-gate positive/negative self-tests and RLS rollback all passed.

### External procurement acceptance — still outstanding

Internal controls and CI fixtures do not prove provider acceptance. The following still require real provider specifications, credentials/trust material, sandbox or production test access, and independently retained receipts:

- PRAZ/e-GP publication/submission and authenticated Authority receipts.
- Statutory identity, appointment and delegation registry responses.
- Qualified signature, timestamp and certificate-revocation validation.
- Independent performance-security issuer confirmation.
- Third-party DMS integration and provider-side retention/deletion evidence.
- Notification delivery/bounce receipts, payment settlement/reversal receipts and authoritative FX-source acceptance.

### Production DR and retention — still outstanding

CI verifies the backup/restore scripts, configured copy/prune hooks and fail-closed deployment gate. It does **not** prove production recovery or retention. Closure requires evidence from the selected production environment:

- Successful encrypted off-site backup delivery and independently verified restore.
- Continuous WAL archive delivery and an isolated point-in-time recovery drill.
- Measured and approved RPO/RTO, including restore duration and data-loss window.
- Object-store versioning/object-lock, immutable retention and expiry evidence.
- Legal-hold interaction, authorised disposal and secure-erasure evidence covering replicas, snapshots, WAL and backup copies.

### Release decision

- **Engineering verification:** passed on the exact implementation head.
- **Branch synchronisation:** complete; PR #51 and PR #53 are zero commits behind their respective stacked bases.
- **PR #53:** remains draft and unmerged.
- **Merge approval:** **NOT APPROVED** pending the required external acceptance evidence and release governance decision.
- **Production deployment:** **BLOCKED** pending real provider acceptance and production DR/retention evidence.
- **Main branch:** unchanged.


### Documentation-only status reconciliation

The README and this tracker were reconciled after the successful runs above. This commit changes documentation only; it does not modify application source, tests, dependency manifests or the committed lockfile. External provider acceptance and production-environment DR/retention evidence remain open and fail-closed.


### Restore verification hardening — 8 December 2026

- `scripts/restore-test.sh` now rejects unsafe scratch-database identifiers and malformed/negative backup-age limits before SQL or arithmetic; requires the checksum sidecar; fails if a restored database is empty, the ledger is unbalanced, or an existing audit log has lost its append-only trigger; and cleans up the scratch database and temporary decrypted dump on failure as well as success.
- Added `scripts/test-restore-test.sh` negative regression tests and wired them into the migrations/operations CI job.
- This is repository-side recovery-script hardening only. It does not constitute a production restore, WAL/PITR drill, measured production RPO/RTO, object-store retention proof or secure-erasure acceptance.
- Verification of this batch is pending the CI run on the resulting branch head; no pass is claimed until all jobs complete.


## Signed production acceptance evidence hardening — 8 December 2026

- Upgraded the procurement deployment acceptance manifest from schema v1 to v2.
- Bound the signed manifest to an explicit immutable `PRODUCTION_ENVIRONMENT_ID`.
- Required an evidence bundle directory and a relative evidence file for each of the eleven release controls.
- The manifest now pins every evidence file by SHA-256 and records its verification method, test-run reference, verification timestamp and expiry.
- The gate verifies detached signature, pinned signer fingerprint, target-environment identity, safe relative paths (including symlink containment), evidence-file existence/digest, strict UTC timestamps, and current approval/evidence validity windows. Evidence cannot outlive the signed manifest.
- Extended CI negative tests for missing secrets, disabled RLS, altered evidence bytes, missing evidence files, wrong production environment and expired evidence.
- CI fixtures are synthetic verifier tests only. No external provider acceptance, production object-store/WAL retention, PITR or secure-erasure result is claimed by this change.
- **Verification pending:** fresh GitHub Actions run on the resulting PR #53 head. Merge remains not approved; production deployment remains blocked until real external and target-environment evidence is independently accepted.


## Signed acceptance evidence v2 — CI verification result — 8 December 2026

- Tested PR #53 head: `01e85770952eb805df8cb00abb3c02e71f5cb4ed`.
- Pull-request workflow [#48039149571](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48039149571) completed successfully; all three jobs passed.
- Backend build and PostgreSQL integration tests: **528 passed, 0 failed, 0 skipped**.
- Frontend: deterministic `npm ci`, committed-lockfile immutability, typecheck, Vitest suite, production build, production dependency audit and full-tree dependency audit all passed.
- Database/deployment: EF model/migration drift check, clean PostgreSQL migration installation, hardening idempotency, least-privilege runtime-role provisioning, API boot under RLS/non-owner role, backup/restore round-trip, restore-input negative tests, acceptance-manifest v2 positive/negative tests and RLS rollback all passed.
- The new gate self-test confirmed rejection of missing provider credentials, disabled RLS, altered/missing evidence files, wrong production environment and expired evidence. Its successful fixture is synthetic and does not represent external acceptance.
- The separate push workflow [#48039136548](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48039136548) was still completing its backend job at the time of this tracker update; the PR-required run above is fully green.
- Compiler warnings remain non-blocking: EF Core obsolete check-constraint configuration and nullable-reference warnings in existing service/controller code. These are not test failures and should be handled in a separate warning-remediation batch.

**Release decision unchanged:** PR remains draft/unmerged; merge is not approved and production deployment remains blocked pending real external provider acceptance and production object-store/WAL/PITR/RPO/RTO/secure-erasure evidence.


## Core ERP with deferred external integrations — 8 December 2026

The deployment model has been changed from "every listed provider must be live before the ERP can run" to **core ERP first, optional integrations enabled independently**.

### Core operation available without third parties
- Existing first-party tenant-scoped evidence repository remains the procurement DMS fallback.
- Internal users, company roles, permissions and controlled delegations remain available without statutory identity registry connectivity.
- Procurement packets can be prepared, reviewed and exported locally; external publication/receipt is not asserted.
- Existing AP payment-run authorisation and manual bank execution/reconciliation remain the interim route; an instruction is not treated as settlement.
- Approved manual FX rates remain possible with provenance, maker-checker and transaction snapshot.
- Notification intents can remain in the outbox for controlled manual dispatch; queueing is not delivery.
- Ordinary internal approvals and ERP workflows continue; signature/security-dependent contract execution remains blocked where the applicable legal/contract rule requires external verification.

### Optional integration switches (all default false)
- `PRAZ_EGP_ACCEPTANCE_REQUIRED`
- `STATUTORY_IDENTITY_ACCEPTANCE_REQUIRED`
- `QUALIFIED_SIGNATURE_ACCEPTANCE_REQUIRED`
- `PERFORMANCE_SECURITY_ACCEPTANCE_REQUIRED`
- `THIRD_PARTY_DMS_ACCEPTANCE_REQUIRED`
- `NOTIFICATION_DELIVERY_ACCEPTANCE_REQUIRED`
- `PAYMENT_DISBURSEMENT_ACCEPTANCE_REQUIRED`
- `AUTHORITATIVE_FX_ACCEPTANCE_REQUIRED`
- `OBJECT_STORE_RETENTION_ACCEPTANCE_REQUIRED`
- `SECURE_ERASURE_ACCEPTANCE_REQUIRED`

When a switch is false, the signed manifest must mark that control `deferred` or `disabled`. When true, provider configuration/trust material and accepted digest-pinned evidence become mandatory for that capability. The deployment gate rejects unknown switch values and rejects enabled capabilities without credentials or signed evidence. CI regression coverage exercises default-off success, missing-provider-credential rejection, enabled-but-unaccepted rejection, accepted provider fixture, and continued RLS/WAL/environment/evidence fail-closed behaviour.

### Controls that remain production requirements
- Production identity/configuration, HTTPS, strong secrets, least-privilege runtime role and PostgreSQL RLS.
- Encrypted off-host backups and retention controls.
- WAL archive delivery configuration and positive retention; a real isolated PITR drill and measured RPO/RTO remain required before production release approval.
- Signed, environment-bound acceptance manifest and current evidence for mandatory core controls.

Object-store immutability, third-party DMS, independent secure-erasure verification and the other external connectors are no longer unconditional ERP startup/release prerequisites. Deferred capabilities must not be represented as completed, and the specific business action remains blocked whenever law, contract or policy requires that external assurance.

**Implementation status:** deployment gate, signed manifest template, negative/positive regression tests, operating guide, integration blueprint and this tracker updated. CI execution is pending for the resulting source head; no new test pass is claimed yet. Main remains unchanged; PR #53 remains draft/unmerged.


### Core ERP and deferred-integration verification — 8 December 2026

- Optional third-party integrations remain independently deferrable; their acceptance switches default to `false`. The core ERP uses documented first-party/manual workflows, while only the transaction that requires an unavailable statutory/provider action is blocked.
- Replaced 46 obsolete EF Core check-constraint mappings with the supported table-builder API and tightened nullable handling in AP/AR settlements, procurement attestation parsing, public-sector reconciliation, DSWT reconciliation and external cashbook import.
- Pull-request workflow [#48045212605](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48045212605) passed all three jobs on head `9bb8d3b0fad62eb872e48969732c730a89353733`: **528 backend/PostgreSQL tests passed, 0 failed, 0 skipped**; frontend typecheck/tests/build and both dependency audits passed; migration drift, clean install, hardening idempotency, least-privilege RLS runtime boot, backup/restore and deferred-integration gate tests passed.
- Backend build output contained **zero C# compiler warnings** after this cleanup. CI restore testing covered 162 tables and completed its isolated restore in 2 seconds; these are CI measurements, not production RPO/RTO evidence.
- Still required before production approval: target-environment WAL/PITR recovery drill with measured RPO/RTO, encrypted/off-host backup operational proof, monitoring/alert validation and any external connector acceptance needed for the particular business process. No provider acceptance or physical-erasure claim is inferred from CI.

PR #53 remains draft and unmerged; `main` is unchanged. Production approval remains subject to core production operational evidence, not the mere absence of optional third-party integrations.


### Bank-statement timestamp integrity hardening — 8 December 2026

- The first-party CSV bank-statement parser now requires an ISO-8601 date-time containing a time component and an explicit UTC designator (`Z`) or numeric UTC offset (`±HH:mm`). Offset values beyond the ISO-8601 maximum of ±14:00 are rejected.
- Accepted offset timestamps are normalized to UTC before statement-period checks, matching, fingerprinting and downstream ledger reconciliation. This prevents a timezone-less timestamp from being silently interpreted using the server's local timezone.
- Added regression tests for timezone-less rejection, valid non-UTC offset normalization and invalid +14:30 rejection. No schema migration or third-party bank integration is required.
- Code head: `7e0143574e01462650639abbd56a475f0b81963e`. The previous exact-head run `#48045980742` passed 528 backend/PostgreSQL tests, frontend build/typecheck/tests, zero npm audit findings, migration drift/clean install, RLS runtime boot and deployment-gate tests. That run predates this timestamp change and does **not** verify the new tests.
- No Actions run is currently associated with the timestamp-hardening head. The new parser tests remain **pending execution**; do not treat this change as CI-verified until a full run on this exact or later code head passes.


## Bank-statement timestamp strictness — 8 December 2026

- The first-party CSV importer now parses transaction timestamps using an explicit ISO-8601 allowlist (seconds with optional fractional seconds and a mandatory UTC designator or numeric offset). Locale-style dates are rejected even if they contain a timezone marker; accepted offsets are normalized to UTC before period validation and fingerprinting.
- Added regression coverage for fractional-second acceptance and locale-style date rejection, alongside the existing missing-offset, offset-normalization and out-of-range-offset tests.
- This is an internal import-integrity control; it requires no bank API, provider credentials or schema migration. Verification is recorded against the exact CI head below only after the workflow completes.


## Production release gate correction — 8 December 2026

- The production deploy job now runs the signed acceptance preflight after GitHub Environment approval and before SSH deployment.
- The gate requires both accepted WAL-retention evidence and a completed target-production PITR drill. The signed `pitrRecovery` control must include a digest-pinned evidence file, verification/test references, UTC drill completion timestamp, measured RPO seconds and measured RTO seconds.
- Measured RPO/RTO must be within the positive integer `PRODUCTION_RPO_TARGET_SECONDS` and `PRODUCTION_RTO_TARGET_SECONDS` deployment targets. Missing, stale, unsigned, tampered, wrong-environment or out-of-target evidence blocks production deployment.
- CI regressions cover missing PITR evidence and RPO/RTO target breaches. CI fixtures are synthetic and only test gate logic; they cannot satisfy production acceptance.
- All ten optional provider switches remain independently controlled through GitHub Environment variables and default to false when unset. Deferred providers do not block core ERP deployment; legally dependent actions remain blocked until their capability is accepted.
- **Production evidence remains an environment action:** the target-environment recovery drill, evidence signing/key custody, GitHub Environment secrets/variables and reviewer configuration must be supplied/performed by the production operator. No production drill or RPO/RTO result is claimed by this code change.


## Production PITR release gate and exact-head verification — 8 December 2026

- Added mandatory signed `pitrRecovery` evidence to the production acceptance gate. It requires a digest-pinned evidence file, verification/test references, UTC drill completion time and measured RPO/RTO values.
- Added positive integer RPO/RTO targets. The gate rejects missing PITR evidence, invalid measurements and results exceeding either target.
- Wired the production deployment workflow to unpack the signed evidence bundle and run the production gate after environment approval but before SSH deployment.
- Updated operating instructions for the production environment bundle, signer fingerprint, target environment ID and recovery targets.
- The ten third-party integration switches remain independent and default-off. They are not required for core ERP deployment; transactions requiring an unaccepted external capability remain fail-closed.
- Regression coverage passed for deferred integration success, missing PITR evidence rejection, RPO/RTO over-target rejection, enabled-provider credentials/evidence, RLS, environment binding, and tampered/missing/expired evidence.
- Fixed the bank-statement timestamp regression fixtures so the test rows contain actual CSV line breaks rather than literal backslash-n characters.
- Exact head `7951de0916a63721f0896d404bde3accb059a7da`: push workflow [#48059900491](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48059900491) and pull-request workflow [#48059911283](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48059911283) both passed all three jobs.
- Backend build succeeded; **533/533 backend/PostgreSQL tests passed**, zero failed/skipped. Frontend typecheck, tests, production build and both npm audits passed. Migration drift, clean install, hardening, least-privilege RLS boot, backup/restore and signed production-gate tests passed.
- **Not claimed:** CI uses synthetic evidence only. No target-production PITR drill or production RPO/RTO measurement has been performed by this change. The production GitHub Environment secrets/variables, signed evidence bundle and required reviewers still need to be configured by the environment owner. Until that real evidence exists, production deployment correctly remains blocked.


## PITR measurement correction — 8 December 2026

- Corrected `scripts/pitr-restore-test.sh`: measured RPO is now calculated from the declared incident/recovery-start boundary to the latest replayed transaction timestamp. It is no longer calculated from drill completion, which incorrectly mixed restore duration into data-loss measurement.
- Measured RTO now ends only after the isolated instance has promoted, the restored schema is present and any configured recovery-data assertion has passed. This makes RTO include recovery validation rather than stopping before it.
- The recovery report records the UTC recovery-start/incident boundary, completion time, target time, replay timestamp, backup identity, measured RPO/RTO and restored table count.
- Commit: `4cf784eeff5a6f73e36f6c50ba3deeecbea24079`.
- **Verification pending:** GitHub Actions must complete on this exact or later head. The synthetic PostgreSQL drill validates script behaviour only. A target-production drill using the actual off-host backup/WAL archive and production configuration is still required; its signed evidence cannot be generated from CI fixtures.
- Production deployment remains fail-closed until the target-environment WAL retention and PITR evidence is signed, digest-pinned and within the approved RPO/RTO objectives. Optional integrations remain default-off and are not a core ERP deployment prerequisite.


## PITR replay-boundary fail-closed hardening — 8 December 2026

- Added explicit assertions that the latest replayed transaction timestamp cannot be later than either the requested PITR target or the declared incident boundary. A future replay timestamp now fails the drill instead of being clamped to zero RPO; this detects target-boundary violations and clock-skew/invalid evidence.
- The recovery JSON report now records the target epoch alongside the UTC target and last replay timestamp.
- Commit: `798c6585a82246b0376c218ed4c6dcc4989c572b`.
- CI verification for this exact head is pending. Production acceptance still requires an independently witnessed drill using the actual production off-host physical backup and WAL archive.


## WAL archive monitoring implementation — 8 December 2026

- Added `scripts/wal-archive-health.sh` to inspect PostgreSQL `pg_stat_archiver` and fail closed unless WAL archiving is enabled, an archive command is configured, the last successful archive is within the configured freshness threshold, no disallowed archive failures exist, and timestamps are not in the future.
- Added configurable freshness/failure thresholds and an optional machine-readable JSON health report. The probe emits a non-zero exit code for monitoring systems to alert on; it does not expose database credentials in its report.
- Added shell regression fixtures for healthy status, archive mode disabled, missing archive command, stale archive, failed archive count and future timestamp/clock skew; wired them into GitHub Actions.
- This verifies monitoring-script behaviour only. It does not prove that production WAL is stored off-host or immutable, nor does it replace the signed production PITR drill and measured RPO/RTO evidence. Production deployment remains blocked until those target-environment controls are accepted. Optional provider integrations remain independently deferred.
- **Verification:** pending GitHub Actions on the new commit; no pass is claimed until the workflow completes.


## Continuous WAL monitoring scheduler — 8 December 2026

- Wired the WAL archiver health probe into the production backup service's long-running loop. It now executes every 60 seconds by default, independently of daily logical and physical backup scheduling.
- Added Docker Compose configuration for the archive freshness threshold, permitted archiver failures and monitoring interval. Failed checks produce explicit `ALERT` log entries while the loop continues to monitor.
- Added a scheduler regression proving two health checks occur over two iterations while logical and physical backups execute once for the UTC day; wired it into CI.
- Remaining environment action: forward backup-container logs to the production monitoring/alerting platform and configure alert delivery. A successful health probe is not a substitute for off-host WAL-retention evidence or the signed target-production PITR drill.
- **Verification:** pending GitHub Actions on the updated head.


- Follow-up scheduler hardening: the last attempted UTC backup day is persisted on the backup volume, preventing duplicate daily backup launches after a backup-container restart. If the marker cannot be persisted, the scheduler alerts and does not start the backup pair.


## Production backup, PITR and deployment enforcement — 8 December 2026

- Added daily encrypted/checksummed physical PostgreSQL base backups with streamed WAL, alongside logical dumps; added an explicit off-host physical-backup retrieval command and PostgreSQL WAL restore command.
- The backup service no longer depends on the primary database being healthy, so its recovery tooling remains available during a database outage.
- Added an isolated PITR recovery drill with source-unavailable mode, explicit UTC recovery target, checksum verification, off-host base-backup retrieval, WAL replay, recovered-data assertion, and measured RPO/RTO. The script records recovery start/incident boundary and completion in its JSON report.
- Added a PostgreSQL HBA policy for authenticated physical replication from private Docker bridge networks. The production deploy process synchronizes the release scripts, Compose files and HBA policy to the host while preserving the host's secret `.env`.
- Production deployment now runs the signed acceptance preflight before SSH and requires WAL-retention and PITR evidence bound to the target environment. It validates that WAL archive/restore commands use PostgreSQL's `%p`/`%f` placeholders. A failed logical or physical pre-deployment backup stops the release before the image is changed.
- Optional third-party integrations remain independently disabled by default. Their absence does not block unrelated core ERP operation; a transaction that requires an unaccepted external action remains fail-closed.
- **Exact code verification:** code head `834b731b46ed79638aee7f3e640759411046cc51`; push workflow [#48069548377](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48069548377) and PR workflow [#48069561844](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48069561844) both passed all three jobs. Backend/PostgreSQL tests: **533 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build passed; npm audits reported zero vulnerabilities; migration drift, clean install, RLS, hardening and restore checks passed.
- **End-to-end CI PITR fixture:** physical backup capture, encryption/checksum, WAL archive, restore-command replay, target-time boundary assertion and data validation passed. Fixture measurements: RPO **4 seconds**, RTO **3 seconds**. These are synthetic CI measurements and are not represented as production recovery objectives or evidence.
- **Still an environment acceptance action:** run the same drill against the actual production off-host physical backup and WAL archive, set owner-approved positive RPO/RTO targets, sign the evidence manifest and configure the production GitHub Environment secrets/variables and required reviewers. Until that evidence is independently accepted, production deployment remains blocked. CI does not substitute for it.
- Documentation commits after the verified code head trigger a fresh full CI cycle; their exact-head result is recorded only after completion.


## PITR report-generation CI defect correction — 8 December 2026

- CI run [#48067215692](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48067215692) exposed a report-generation defect after the isolated PostgreSQL recovery had promoted successfully: the jq report template referenced `targetEpoch` without declaring the corresponding `--argjson` input.
- Corrected `scripts/pitr-restore-test.sh` to bind the already validated `TARGET_EPOCH` into the report generator. The recovery boundary logic and RPO/RTO calculations were not weakened.
- This is a genuine CI failure and is not marked passed. The corrected script and the WAL-monitor/scheduler regressions require a fresh full workflow run on the current head.
- The production gate remains fail-closed pending independently signed target-environment PITR and WAL-retention evidence.


## Production alert delivery and CI queue controls — 8 December 2026

- Added authenticated HTTPS webhook delivery for critical WAL, logical-backup, physical-backup and scheduler-marker failures. Endpoint and bearer token are configurable via production environment secrets; credentials and response bodies are redacted from logs.
- Added mock-client regression coverage for webhook payload delivery, bearer authentication and rejection of non-HTTPS endpoints. CI runs this test with WAL monitor and scheduler regressions.
- Added workflow concurrency cancellation so superseded commits do not leave an avoidable queue of duplicate full builds; newest PR head remains the required verification target.
- Production receiver URL/token still need to be provisioned in the production secret store and a live delivery receipt retained. A mock test is not external delivery evidence.
- GitHub Environment protection rules and environment secrets cannot be provisioned through the repository connection available to this session. The repository administrator must configure the `production` environment, required reviewers and protected secrets before production approval can be evidenced.
- Actual production off-host WAL retention and independently witnessed PITR RPO/RTO evidence cannot be generated from CI fixtures. These require access to the production PostgreSQL/WAL/object-store environment and an independent witness.


## Latest verification supersedes earlier pending snapshots — 8 December 2026

- **Exact tested head:** `834b731b46ed79638aee7f3e640759411046cc51`.
- Push workflow [#48069548377](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48069548377) and PR workflow [#48069561844](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48069561844) both passed all three jobs.
- Backend/PostgreSQL suite: **533 passed, 0 failed, 0 skipped**. Backend build completed with no C# compiler warnings. Frontend typecheck, tests and production build passed; dependency audits reported zero vulnerabilities. Migration drift, clean install, RLS runtime role, hardening, backup/restore, signed deployment-gate and external-integration deferral checks passed.
- End-to-end CI PITR fixture: encrypted/checksummed physical base backup, WAL archive, restore-command replay, requested recovery-time boundary, recovered-data assertion and report generation all passed. CI measurements: RPO **4 seconds**, RTO **3 seconds**. These are synthetic CI results, not production acceptance evidence.
- WAL archiver health regressions passed for disabled archiving, missing command, stale archive, archiver failures and clock skew. Backup scheduler regression passed: failed logical/physical backup attempts are retried; the daily marker is persisted only after both succeed; a restarted service does not repeat a completed day's backups. Ops-alert payload, bearer-authentication and HTTPS checks passed.
- PITR report generation now includes the numeric target epoch required by the signed evidence schema. The previous CI failure caused by the missing report field was corrected and the latest full push and PR workflows pass.
- **Release boundary unchanged:** PR #53 remains draft/unmerged; main is unchanged. Production deployment remains blocked until the actual production off-host physical backup and WAL archive are used in a source-unavailable PITR drill, measured RPO/RTO meet owner-approved targets, and the resulting evidence is independently signed and accepted. CI fixtures do not satisfy that production requirement. Optional provider integrations remain independently deferred and do not block unrelated core ERP workflows.


---

## Managed Neon Free recovery path — 8 December 2026

The user has explicitly selected **Neon Free only**; paid Neon plans and paid backup services are excluded.

- Added `scripts/neon-free-backup.sh`: rejects pooled Neon hostnames, requires SSL, creates a PostgreSQL custom-format logical dump over a direct connection, validates the archive, encrypts it with AES-256-CBC/PBKDF2 and creates a SHA-256 checksum and keyed HMAC authentication sidecar.
- Added `scripts/test-neon-free-backup.sh` and wired it into the full build workflow to test direct-host enforcement, encryption/decryption, checksum validation, HMAC verification and ciphertext tamper detection.
- Added `.github/workflows/neon-free-backup.yml`: daily 02:15 UTC and manual execution, encrypted artifact retention for 30 days, and a separate isolated PostGIS/PostgreSQL restore job. The successful restore now emits a machine-readable evidence artifact with workflow URL, backup artifact digest, backup completion timestamp, measured backup-age RPO, restore-and-validation RTO and restored table count.
- Documented the managed Render + Vercel + Neon topology, required GitHub secrets, Free-plan history setting and recovery limitations in README and Operations.
- This managed-Neon path does not use PostgreSQL server-side WAL archiving or physical `pg_basebackup`; those controls in `docker-compose.prod.yml` are for self-hosted PostgreSQL only. The Free-plan Neon history window is limited to up to 6 hours and must be set above the current 0-hour value. No paid plan is required.
- **Managed-Neon recovery gate correction:** `scripts/procurement-deployment-gate.sh` now requires explicit `PRODUCTION_DATABASE_RECOVERY_MODE`. In `managed_neon` mode it requires the direct unpooled TLS Neon URI, the backup passphrase, a 1–6 hour Neon Free history-window setting, and signed `neonBackupRestore` plus `neonHistoryWindow` evidence. It does not require PostgreSQL server-side WAL archive commands, physical base-backup retrieval or a self-hosted PITR report. In `self_hosted_postgres` mode, the original WAL/physical-backup/PITR requirements remain mandatory.
- Added `.github/workflows/deploy-managed-host.yml` for the actual Render + Vercel + Neon topology. It requires the signed managed-Neon acceptance bundle and GitHub production-environment approval, triggers Render and Vercel deployment hooks, then checks both HTTPS health endpoints. The existing `deploy.yml` explicitly selects `self_hosted_postgres` and remains for Docker Compose deployments only.
- **Still required before production recovery acceptance:** configure `NEON_DIRECT_DATABASE_URL` and `APEXERP_BACKUP_PASSPHRASE` as GitHub Actions secrets, reuse the existing authorised database credential without changing or rotating it, set Neon history to 6 hours, execute the real workflow, inspect its recovery-evidence artifact, approve RPO/RTO targets and have an independent reviewer sign the evidence bundle. GitHub artifact storage is quota-limited and retention is 30 days.
- The daily independent backup is not continuous WAL/PITR. Its backup-age RPO can approach 24 hours before the next successful run. Neon history is a separate short-term managed recovery feature; the gate records its configured duration but does not claim that the logical restore test proves a Neon Time Travel restore. Actual RPO/RTO remain unmeasured until a real run. CI fixtures are not production evidence.
- **Exact-head verification passed:** PR workflow [#48091487314](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48091487314) on `dde94db5bc8d2fe7d33a46fd716288d539bedc42` passed all three jobs: **533 backend/PostgreSQL tests passed, 0 failed, 0 skipped**; frontend typecheck/tests/build passed; migration drift, clean install, RLS runtime boot, hardening, CI backup/restore and managed-Neon/self-hosted recovery-gate regressions passed, including backup timestamp consistency and stale-backup rejection at deployment. Later main-only workflow trigger changes are under verification.
- PR #53 is now retargeted to `main`, ready for review, and contains the complete preceding procurement stack plus Section 69 file governance (89 changed files). Squash merge is the intended integration method. `main` remains unchanged.
- **Still required before production deployment:** the real production backup/restore evidence, Neon history setting, signed acceptance bundle, owner-approved RPO/RTO, independent reviewer, GitHub production-environment approval, Render/Vercel deploy hooks and health checks. Disable provider-side automatic Git-push deployments before merge so the signed production gate cannot be bypassed. Optional external integrations remain deferred and do not block unrelated core ERP operation.

## Managed-Neon deployment gate alignment — 8 December 2026

- Corrected the production gate's database recovery profile mismatch. The current managed topology must select `PRODUCTION_DATABASE_RECOVERY_MODE=managed_neon`; self-hosted Compose selects `self_hosted_postgres`.
- Managed Neon now validates direct/unpooled TLS backup connectivity, Free history-window configuration (1–6 hours), a signed backup/restore evidence control, a signed history-window evidence control, the actual workflow run URL, backup artifact digest, backup completion timestamp, successful isolated restore, and measured backup-age RPO / restore RTO against approved targets.
- Self-hosted PostgreSQL retains mandatory WAL archive, physical base-backup, off-host retention and signed PITR evidence. Those settings are no longer imposed on Neon.
- Added managed-host deployment workflow for Render and Vercel deployment hooks, production-environment approval and HTTPS API/frontend health checks. Existing Compose deployment workflow explicitly selects the self-hosted profile.
- Added regression coverage for both recovery modes, including rejection of pooled Neon endpoints, zero-hour history settings, missing Neon restore evidence, missing self-hosted PITR evidence, RPO/RTO overruns and existing signature/evidence tampering controls.
- **Not yet production accepted:** the actual Neon GitHub secrets and 6-hour history must be configured; a real backup/restore must run and produce its evidence artifact; owner-approved RPO/RTO and independent signature must be supplied; Render/Vercel deploy hooks and health endpoints must be configured and exercised. Disable provider-side automatic Git-push deployments before merge so the signed production gate cannot be bypassed. No credential rotation is required or authorised.
- PR #53 is already retargeted to `main`, marked ready for review and green on its latest exact head. It includes the full preceding procurement stack and file-governance work; squash merge is intended to add it as one mainline commit.


## Managed-Neon evidence freshness hardening — 8 December 2026

- The managed-Neon acceptance gate now binds measured RPO to the backup-completion and restore-start timestamps, and measured RTO to restore-start and restore-completion timestamps in the actual recovery evidence artifact.
- At deployment time, it recalculates the age of the accepted backup and blocks if that backup has become older than the owner-approved RPO target. A signed restore drill cannot remain valid indefinitely while its source backup becomes stale.
- The recovery workflow emits `restoreStartedAtUtc` alongside `restoreCompletedAtUtc`; CI includes regressions for inconsistent metrics and a backup that is stale at deployment time.
- These checks are implementation-level controls. A real Neon backup/restore, Free history-window evidence, approved RPO/RTO, and independent signature are still required before production deployment.

## Managed production recovery and deployment authorisation — 8 December 2026

- Corrected the managed-host recovery profile for the actual Render + Vercel + Neon topology. The managed-Neon gate requires real backup/restore evidence and Neon history-window evidence; self-hosted WAL archive and physical base-backup controls apply only to self-hosted PostgreSQL.
- The Neon backup workflow is restricted to `main` for scheduled and post-merge runs. It performs an encrypted logical backup, verifies SHA-256 and keyed HMAC, restores into isolated PostGIS/PostgreSQL, and checks EF migration history, tenant RLS policies, PostGIS and seven core ERP tables. The workflow emits restore-start/restore-completion timestamps, measured backup-age RPO, restore RTO and artifact digest.
- The managed production deployment workflow is restricted to `main` and versioned release tags. It requires a signed acceptance bundle and the GitHub `production` Environment, then triggers Render/Vercel deployment hooks and validates HTTPS health endpoints.
- At deployment time, the gate recalculates the age of the accepted Neon backup and rejects it if it has become older than the owner-approved RPO target. It also verifies that the measured RPO/RTO match the backup/restore timestamps.
- **Not represented as complete:** this session cannot read or configure GitHub Actions secrets, Render/Vercel deploy hooks, Neon project settings, or GitHub Environment protection rules. It cannot run the real backup until the production connection and encryption passphrase are configured as Actions secrets. It cannot create an independent review or sign a production acceptance manifest on behalf of the authorised reviewer.
- **Release distinction:** CI success validates code and synthetic fixtures only. Production authorisation still requires (1) a successful main-branch Neon backup and isolated restore artifact, (2) owner-approved RPO/RTO values, (3) configured Neon history-window evidence, (4) a signed, digest-pinned acceptance bundle from the authorised independent reviewer, (5) required reviewers on the GitHub `production` Environment, (6) verified Render/Vercel deploy hooks and health endpoints, and (7) confirmation that provider-side automatic deployments cannot bypass this workflow.
- Existing production database credentials are reused unchanged; no password rotation or `.env` disclosure is required. No paid Neon plan is assumed.


## PR #53 merged; first live Neon backup attempt — 8 December 2026

- PR #53 was squash-merged into `main` at `c3b0eba9b71c6be257edc3cc1504bc62c213ef02`. The merge is complete; it is not production deployment authorisation.
- Exact final PR workflow [#48092421524](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48092421524) passed all three jobs: **533/533 backend/PostgreSQL tests**, frontend typecheck/tests/build and full/production dependency audits, and migration drift/clean install/RLS/hardening/backup/restore/deployment-gate verification.
- The main-branch Neon backup workflow was triggered automatically as intended: [run #48093499291](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48093499291). It failed at the backup preflight because `NEON_DIRECT_DATABASE_URL` and `APEXERP_BACKUP_PASSPHRASE` were empty or missing from GitHub Actions repository secrets. No database dump, encrypted backup artifact, restore, or production recovery evidence was generated. The logs exposed no secret values.
- Corrective code change: the Neon workflow push trigger is now limited to changes in the workflow or backup script, plus the daily schedule and manual dispatch. This avoids running the production backup job on ordinary documentation/application commits. The jobs remain main-only.
- **Next external configuration:** add the two repository secrets using the existing authorised direct/unpooled Neon TLS connection credential (no password rotation) and a separate encryption passphrase of at least 24 characters; then rerun the Neon backup workflow and verify the isolated restore artifact.
- **Still not production-authorised:** the Neon Free history window has not been independently evidenced; business-approved RPO/RTO values are not yet configured; the signed independent acceptance bundle and GitHub `production` Environment reviewer protection are not verified; Render/Vercel deploy hooks and health endpoints are not configured/verified here. Vercel has returned a deployment-rate-limit failure with a 24-hour retry window. No paid plan will be used as a workaround.
- No passwords were changed and no `.env` contents were disclosed. The gated managed-host deployment workflow was not invoked by the merge; provider-side automatic deployment is not verified. The Vercel GitHub status reported a 24-hour deployment rate limit, so inspect Render/Vercel deployment histories and deployed commit identities before any further release.


## Neon backup succeeds; restore compatibility correction — 8 December 2026

- Repository Actions secrets are now populated: the live backup job received both `DATABASE_URL` and `BACKUP_PASSPHRASE` (values remain masked and are not recorded here).
- Rerun attempt 2 of [workflow #48093499291](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48093499291): encrypted Neon logical backup **passed**, checksum/HMAC sidecars and encrypted artifact upload **passed**.
- Isolated restore **failed** at `pg_restore` because the archive executes `SET transaction_timeout = 0`, which the PostgreSQL 16 restore service does not recognise. This is a restore-target major-version mismatch, not a missing-secret or encryption failure.
- Corrective branch `fix/neon-restore-postgres-version` aligns the isolated restore service to PostgreSQL 17/PostGIS 3.5. This change must pass CI and a new live backup/restore run before the recovery evidence control can be marked complete.
- Production remains gated until a successful full restore artifact, measured RPO/RTO, signed independent acceptance, configured GitHub production-environment reviewers, and verified Render/Vercel hooks and health checks exist. No secret values or `.env` contents are stored in repository documentation.


## Neon restore extension compatibility correction — 8 December 2026

The PostgreSQL 17 restore target resolved the earlier PostgreSQL 16 transaction_timeout incompatibility. The next live restore then reached pg_restore and failed because the Neon source database includes the pg_session_jwt extension, which is not shipped in the standard PostGIS container. This extension supplies JWT session functions used by PostgreSQL RLS and must not be silently omitted or replaced with permissive stubs.

The corrective workflow change uses the Debian-based PostgreSQL 17/PostGIS 3.5 image and installs the upstream-compatible pg_session_jwt 0.5.0 PostgreSQL 17 package from the signed Pigsty APT repository before restoring. The extension is portable to PostgreSQL deployments; the restore must still prove that the actual dump restores its extension objects and tenant policies. The extension install step and a new live run remain unverified until CI and the main-only Neon workflow complete.

Live evidence: [Neon workflow run #48111585978](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48111585978). Encrypted backup, checksum/HMAC sidecars and artifact upload passed. Restore failed at CREATE EXTENSION pg_session_jwt; no recovery-evidence artifact was emitted. Production recovery acceptance remains open.


### Historical pre-staging Neon Auth grant audit — 14 December 2026 (remediation completed 15 December)

- **Production finding:** the unused Neon `authenticated` role retained 648 direct CRUD privilege entries across 162 public tables, explicit EXECUTE grants on 33 functions, and six default-ACL privilege entries (four table, one sequence and one function) for future objects. Neon Auth and the Data API are disabled, but these grants remain until the existing runtime-role provisioner is executed.
- **Engineering correction:** `scripts/provision-runtime-role.sh` now revokes the legacy role's direct public-schema table, sequence and function grants and the corresponding defaults for the current schema owner. It asserts that table/sequence privileges, explicit function grants and future default ACLs are absent.
- **Verification:** CI now recreates the legacy grant/default-ACL state, executes the same provisioner twice, checks the existing `apex_app` password is unchanged, and probes future table/sequence creation. Production grants remain unchanged pending the full RLS activation preconditions and a fresh production backup.
- **Status at the time of this audit:** production remediation was outstanding. The 15 December production ACL remediation is complete; see the authoritative current status at the top of this tracker.


## Historical full engineering and production recheck — 14 December 2026 (superseded by the 15 December status above)

- PR #107's runtime-role provisioner hardening is merged to main. Mainline commit `2ca742c80f65922a7d158bd3c74c4368bbd53907` passed all three CI jobs in [run #49394814402](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49394814402), including backend PostgreSQL integration tests and migration/hardening/recovery fixtures.
- Managed Neon workflow [#49394814494](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49394814494) completed the encrypted pre-migration backup, guarded schema migration and API readiness check. Backup artifact ID `16810592525`, SHA-256 `ebbb3aad45ad23a4bb971605e92c7efb82dee2c5c8f0ba52b6ce9c0058eaf5`. Production migration history: 66 rows; latest `20261213110000_VersionDeploymentProfileApplications`.
- Current production catalog: 163 public base tables (162 application tables excluding managed PostGIS `spatial_ref_sys`); the existing RLS generator/explicit policy rules classify all 162 application tables. Four companies are assigned to four existing customer organisations; no cross-tenant parent-company links were found.
- Production RLS remains disabled: 0 enabled/forced tables, 0 policies, and no signing-key table. `apex_app` is non-superuser, NOBYPASSRLS, does not own public tables and can be assumed by `neondb_owner`; it still has SELECT on EF migration history. The retired `authenticated` role retains 648 table CRUD grant entries, 33 function EXECUTE grants and six future-object default-ACL entries. These are measured production findings, not completed remediation.
- Render remains on the Free plan and still lacks the RLS HMAC key and enablement flag. No production grant revocations, signing-key writes, RLS policy changes, or Render secret changes were made. The next controlled operation must use a fresh backup, run the existing RLS SQL and runtime-role provisioner, provision one matching strong HMAC secret in Neon and Render, and verify runtime permissions and tenant boundaries before enabling production RLS.
- Vercel provider status remains `build-rate-limit`; frontend CI passed. The API's currently live deployment remains the existing application commit `aef4b67592f74a3ddb00832a421dd84a83fd0c5d`; newer mainline commits in this cycle were documentation-only. Do not claim the frontend has deployed the latest docs commit or treat a provider rate limit as a code-test failure.
- Remaining critical work: controlled production grant remediation and RLS activation; independent tenant-isolation/API acceptance; verify frontend deployment; operational worker and retention controls; measured backup recovery acceptance and RPO/RTO; external integrations and statutory provider acceptance; final signed production acceptance.


## Pre-staging read-only production recheck — 15 December 2026 (superseded by the current status above)

### Mainline verification and deployment

- Mainline commit: `ffa44faf24f753f3d77d24926b8c93853b3529f7` (PR #113 merge).
- GitHub Actions mainline workflow [#49473795127](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49473795127) passed all three jobs: frontend typecheck/tests/build and browser acceptance; backend build plus unit/PostgreSQL integration tests; and migration drift, clean-install, rollback/reapply, hardening idempotence, signed-context/non-owner runtime boot checks.
- Managed Neon production migration workflow [#49473795097](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49473795097) completed successfully.
- Render Free web service `ApexEnterpriseMS` is live on `ffa44faf24f753f3d77d24926b8c93853b3529f7`; the service is unsuspended and readiness endpoint is `/health/ready`. Vercel status check for the same commit is successful.

### Current read-only Neon production findings

- Production migration history contains 66 rows; latest recorded migration is `20261213110000_VersionDeploymentProfileApplications`.
- The public schema contains 163 base tables, including managed PostGIS `spatial_ref_sys`.
- All four existing companies have non-null, distinct tenant assignments (four distinct tenants).
- PostgreSQL RLS remains deliberately inactive: zero RLS-enabled tables, zero FORCE-RLS tables and zero policies. The private `ApexRlsContextSigningKeys` table and the `apex_rls_context_valid`, `apex_rls_bypass_allowed` and `apex_rls_allowed` helper functions are absent.
- `apex_app` exists and is non-superuser, NOBYPASSRLS, NOCREATEDB and NOCREATEROLE. The owner membership has a verified SET path. However, `apex_app` still has SELECT, INSERT, UPDATE and DELETE privileges on `__EFMigrationsHistory`; this is not acceptable for the final RLS posture.
- The Render service's directly configured environment-variable names do not include `APEX_RLS_CONTEXT_HMAC_KEY` or `Security__RowLevelSecurity__Enabled`.
- No production SQL writes, ACL changes, signing-key writes, RLS activation, Render secret changes or plan changes were made during this recheck.

### Disposition and next gate

Production RLS activation remains a separate controlled gate, but prerequisite staging is now complete as recorded at the top of this tracker. The remaining production operations are to install the reviewed helper functions/policies, set the Render RLS flag to true and deploy, then complete live tenant/system-scope acceptance. The rollback sequence is to set the API flag false and redeploy before running `002_row_level_security_disable.sql`. Do not enable RLS as part of an ordinary deployment.

### Stale pull-request audit

- PR #105 is superseded by merged PRs #111/#112; do not merge its earlier runtime-role grant variant.
- PR #59 is stale: its branch is 456 commits behind main, and current main already accepts PostgreSQL URI input for safe normalization with updated tests. Do not merge the old draft.
- PR #58 is 456 commits behind and diverged; its child-table RLS, JournalLine filtering and related safeguards have since evolved on main. Do not merge the old cumulative draft.
- Procurement PR #29 is 334 commits ahead and 465 behind main, is not mergeable, and its stacked follow-ups #34–#51 depend on that old branch chain. Main already contains later versions of the lifecycle service, UI helper and integration tests. Do not merge the stale chain; any genuinely missing changes must be isolated against current main and independently tested.

### Remaining production acceptance work

1. Complete the controlled production least-privilege and RLS prerequisite sequence, only under its separate approval gate.
2. Verify signed tenant/company context, populated child-table reads/writes, forged-context denial, company switching, system access and background jobs through the actual Render runtime identity.
3. Complete a target-specific isolated backup restore and independently measured RPO/RTO evidence within the Neon Free plan's actual recovery limits.
4. Verify worker/scheduled-job execution, monitoring and retention behaviour on the existing Free hosting/database configuration.
5. Complete statutory/external provider acceptance and final business/security/change-authority sign-off. Keep unsupported external integrations explicitly gated rather than simulating success.

---

## Payroll & HR leave workflow increment — 17 December 2026

**Status: implementation on feature branch; acceptance is pending exact-head CI and review. This is not a Payroll & HR completion declaration.**

- Added company-scoped leave-request listing and submission to the existing Payroll API.
- Server validates active employee membership in the current company, valid date ranges, duration limits, annual leave balance and overlapping pending/approved requests.
- Added pending-request approval/rejection. A requester cannot decide their own request; annual leave balance is deducted only on approval and is checked again at decision time.
- Added leave-request submission and review to the existing Payroll & HR page; it reuses existing employee records and does not introduce a separate HR application.
- Corrected payroll-page statutory-rate wording so it reflects the approved, effective-dated company/currency configuration rather than presenting fixed statutory percentages.
- No database migration was introduced; the existing LeaveRequests and Employee.LeaveDaysBalance schema is reused.

**Still outstanding in Payroll & HR:** department maintenance beyond current create/list support; employee amendment, transfer, termination and reactivation lifecycle; leave cancellation/reversal and calendar-day versus working-day policy configuration; transactional concurrency acceptance for simultaneous leave submissions/approvals; complete payroll run review/exception handling; statutory returns/filing evidence; employee self-service and payslip access controls; dedicated PostgreSQL integration and browser acceptance tests for the new leave routes/UI. This increment must pass backend build, frontend typecheck/build, PostgreSQL integration, tenant isolation and browser acceptance on the exact PR head before merge or deployment.


## Payroll & HR operational controls increment — 17 December 2026

**Status: implementation expanded on PR #127 branch; exact-head CI and acceptance remain pending. Payroll & HR is not complete and must not be merged or deployed on this evidence alone.**

### Implemented in this increment

- Department maintenance now supports company-scoped creation, listing, amendment and activation/deactivation. Names are checked for duplicates under a department-name transaction lock; manager, cost-centre, branch, fund-centre and grant references are checked against the current company; deactivation is blocked while active employees remain assigned.
- Employee maintenance now supports company-scoped profile amendment and activation/deactivation (including reactivation). Employee numbers are checked for company-level uniqueness; department assignment must reference an active department in the current company; salary and leave balance cannot be negative.
- Leave submission and decision now take transaction-scoped PostgreSQL advisory locks. Submission serializes by company/employee before checking overlaps and balance; decisions serialize by leave request and employee before updating status and balance.
- Leave cancellation is now an explicit terminal status appended to the existing integer-backed workflow enum. Cancelling an approved annual leave request restores the previously deducted balance inside the same transaction; pending requests can also be cancelled. Rejected/cancelled requests no longer block later date ranges. Repeated decisions/cancellations fail closed because only pending requests can be decided and only pending/approved requests can be cancelled.
- Payroll run review now reports missing/foreign employee references, duplicate employee lines, negative values, gross/net arithmetic mismatches and a missing journal link on a posted run. The approve-and-post endpoint re-runs these checks while holding the payroll-run approval lock and refuses posting when any exception remains.
- Payroll statutory-return preparation now aggregates posted payroll runs for a selected month/currency, validates the company Zimbabwe TIN, employee NSSA identifiers and linked journals, and stores a hash-verified immutable snapshot in the existing append-only AuditLogs table. Separate immutable audit events record operator-confirmed submission, acknowledgement/rejection and partial payment evidence references. This is a manual evidence workflow only; no external portal submission or document upload is claimed.
- Payroll & HR UI now loads and displays leave requests, supports department creation, employee activation/deactivation, leave approval/rejection/cancellation and payroll review exceptions before posting.
- Added PostgreSQL integration tests for transaction-lock serialization of overlapping leave checks and Payroll employee company-scope filtering; added a permission-convention test for Payroll write/read and dedicated payroll posting access; added a Playwright browser acceptance test covering department creation, employee deactivation and leave approval reversal.
- No paid hosting/database dependency was added. No production data or deployment was changed.

### Remaining work before Payroll & HR can be accepted

| Area | Outstanding acceptance |
|---|---|
| Department lifecycle | Validate all optional organisational references (branch, fund centre, grant), department manager reassignment rules, concurrent duplicate creation and department-level permission separation. |
| Employee lifecycle | Add effective-dated employment events (hire, transfer, promotion, salary change, suspension, termination and rehire), termination date/reason, historical salary/department snapshots, bank-detail change controls and employee master-data field-level permissions. Current active/inactive switch is not a complete employment history. |
| Leave | Add policy-driven working-day/calendar-day calculation, leave entitlement accrual, leave-type-specific balances, cancellation approval policy, concurrent multi-request balance acceptance and audit evidence tests against PostgreSQL. |
| Payroll review | Add persisted per-employee calculation exceptions, correction/recalculation workflow, variance thresholds, maker-checker payroll review, off-cycle/adjustment runs and reversal/correction of posted payroll journals. Current review is a pre-post integrity gate, not a complete exception case-management workflow. |
| Statutory returns | Separate agency-specific PAYE/AIDS Levy and NSSA return layouts, year-to-date reconciliation, uploaded evidence documents and correction/amendment history. The current monthly summary is derived from posted payroll runs and records operator-supplied evidence references only; it does not upload files or transmit to ZIMRA/NSSA. Existing VAT/WHT and DSWT filing workflows remain separate. |
| Tests and isolation | Run exact-head backend build/tests and PostgreSQL integration tests with `APEX_TEST_DB`; run frontend typecheck/build and Playwright; add endpoint-level tests for cross-company identifiers, roles/permissions, maker-checker, leave race conditions, cancellation balance restoration and payroll posting refusal. The new tests have been added but have not yet passed in this cycle. |
| Release | Update release notes with verified test IDs and exact commit only after CI and acceptance pass. Deploy only after successful exact-head verification; no deployment is authorised by this implementation update. |

The API routes continue to derive company scope from the authenticated `CompanyId` and explicitly constrain employee, department, leave and payroll-run reads/writes to that company. This is code-level scope evidence only; it does not replace the required PostgreSQL RLS and authenticated cross-tenant acceptance tests.

## Payroll & HR full-cycle implementation update — 17 December 2026

**Status: expanded implementation on PR #127; exact-head verification is not yet complete. No merge or deployment has occurred.**

- Department lifecycle: company-scoped create/list/update and activation/deactivation; manager, cost-centre, branch, fund-centre and grant references are validated against the current company. Duplicate department names and amendments are serialized; create/update changes are audit logged. The Payroll page now exposes department edit and status controls.
- Employee lifecycle: company-scoped profile amendment, quick status transitions and an effective-dated lifecycle event workflow for transfer, promotion, salary change, suspension, termination and rehire. Before/after values and reasons are recorded in the append-only audit log; history is available from the employee register. Lifecycle changes are serialized per employee. Suspension/termination fail closed while pending or future approved leave remains or the employee manages an active department.
- Leave: submission, decision and cancellation are serialized with transaction-scoped PostgreSQL advisory locks. Annual balance is checked at submission and approval; approved annual leave cancellation restores the balance in the same transaction. Self-approval and reversal by the original approver are blocked. The current duration policy is inclusive calendar days; accrual, working-day calendars and leave-type-specific balances remain unimplemented.
- Payroll review: integrity exceptions are recalculated before posting. An independent reviewer now records an immutable review event bound to a SHA-256 fingerprint of the draft run and its lines. Posting requires an unchanged fingerprint and a different user from both preparer and reviewer. Current exception findings are persisted as immutable run-level snapshots bound to a fingerprint; draft recalculation invalidates stale review evidence. A dedicated per-employee correction queue, variance thresholds, off-cycle runs and posted-run reversal remain outstanding.
- Statutory filing: posted-run monthly snapshots validate the company TIN, employee NSSA identifiers and linked journals, and are hash-verified in append-only audit records. Manual submission, acknowledgement/rejection and payment evidence references are captured. The UI exposes the evidence workflow. It does not upload documents or transmit to ZIMRA/NSSA; separate ZIMRA and NSSA management schedules and year-to-date totals are now generated from the immutable snapshot. These are not certified official filing layouts; current agency templates and evidence-file upload still require implementation and validation.
- Acceptance: added PostgreSQL tests for leave-lock serialization, employee lifecycle lock serialization and company-scoped employee queries; expanded permission-convention coverage; expanded Playwright acceptance for department edit, employee lifecycle history/rehire, leave reversal and statutory filing evidence. These tests must pass on the final PR head before the cycle is accepted.
- No database migration, paid service dependency, production data mutation or production deployment was introduced in this increment.

### Remaining acceptance gates

1. Complete policy-driven leave accrual, working-day/calendar configuration, leave-type balances and endpoint-level race/reversal tests.
2. Add persisted per-employee payroll exceptions, correction/recalculation and variance review; support controlled reversal/correction of posted payroll journals without editing posted evidence.
3. Validate PAYE/AIDs Levy and NSSA agency-specific return layouts against current official specifications; add year-to-date reconciliation and controlled evidence-file upload using existing document storage where supported.
4. Add endpoint-level tests for cross-company employee/department/leave/payroll identifiers, independent reviewer/preparer/poster segregation, leave cancellation balance restoration and posting refusal after payroll data changes.
5. Complete the exact-head backend/PostgreSQL, frontend, browser and migration CI run; review the final diff and merge only after all required checks pass. Deploy only after successful verification and the existing production release gates.

**Release status:** PR #127 remains open. The branch is not production-ready until the above acceptance evidence is recorded against one exact commit. No production deployment is authorised by this documentation update.

## Payroll & HR cycle status after implementation expansion — 17 December 2026

**Status: feature implementation expanded; exact-head verification and release acceptance are still pending.**

- Department creation, listing, amendment and deactivation are available in the Payroll page. Company-scoped organisational references are validated; duplicate names and amendments are serialized; changes are audit logged. A department cannot be deactivated while it retains a manager or active employees.
- Employee profile changes and effective-dated transfer, promotion, salary change, suspension, termination and rehire events are available with before/after audit history. Reactivation is routed through Rehire. Lifecycle and leave actions share an employee-activity lock so a concurrent status change cannot race a leave submission/decision.
- Approved leave cancellation restores the annual balance atomically. Neither the requester nor the approver can unilaterally reverse an approved request. Inclusive calendar days remain the current calculation policy; accrual and working-day calendars are not yet configured.
- Draft payroll recalculation replaces draft lines and records before/after fingerprints. Review checks detect changed employee salary/currency values and persist exception observations. Independent review evidence is fingerprint-bound; a separate user must post. Posted runs remain immutable; reversal/correction journals are still outstanding.
- Statutory snapshots now contain monthly and YTD amounts. ZIMRA PAYE/AIDs Levy and NSSA employee/employer management schedules are separate. Submission, acknowledgement/rejection and payment evidence are agency-specific; payment caps are enforced against each agency's snapshot liability. The schedules are explicitly management schedules, not a claim of official agency-template compliance. Evidence is stored as operator-supplied references, not uploaded files.
- PostgreSQL tests cover leave-lock serialization, employee-lifecycle lock serialization and company isolation for employees, departments and leave requests. Permission-convention tests cover the added routes. Playwright covers department editing, employee history/rehire, leave reversal and separate statutory schedules/evidence. The final exact-head CI run remains the release gate.

### Outstanding before merge and deployment

1. Complete leave entitlement accrual, leave-type balances and working-day/holiday policy configuration.
2. Add per-employee payroll exception resolution/variance thresholds, off-cycle adjustments and controlled reversal/correction of posted payroll journals.
3. Validate the management schedules against current ZIMRA/NSSA official filing templates; implement document uploads through an existing approved storage capability and preserve rejected-return amendment lineage.
4. Add endpoint-level tests for leave cancellation balance restoration, self-approval/reversal denial, payroll preparer/reviewer/poster separation, changed-data review invalidation and cross-company identifier denial.
5. Run backend build and PostgreSQL integration tests, frontend typecheck/tests/build and Playwright, plus migration drift/clean-install/hardening checks on the same final PR commit. Review and merge only after every required check passes.

**Release:** PR #127 remains open. No production merge or deployment has been performed in this cycle. No paid service dependency or schema migration has been introduced.


## Payroll & HR implementation closure update — 17 December 2026

**Implementation status: scope delivered on PR #127; exact-head acceptance remains the release gate.**

- **Departments:** company-scoped create, list, edit and deactivation; validates manager, cost centre, branch, fund centre and grant ownership; duplicate-name and update operations use transaction locks and audit evidence.
- **Employees:** profile amendment, status control, dated hire/transfer/promotion/salary-change/suspension/termination/rehire events and audit history. Rehire is the only reactivation path. Employee profile/lifecycle changes share the employee-activity lock used by leave operations.
- **Leave:** submission, approval, rejection and cancellation/reversal use transaction-scoped locks. Annual balance is checked before approval and restored atomically on approved cancellation. Requester self-approval and unilateral reversal by requester/approver are denied. Current duration is inclusive calendar days; leave accrual, working-day calendars and leave-type-specific balances are not part of this implementation.
- **Payroll review and correction:** run-level validation findings can be persisted as immutable, fingerprint-bound exception evidence. Draft recalculation re-evaluates current employee salary/currency and statutory configuration, preserves existing allowances, and supports controlled per-employee allowance correction. Recalculation invalidates prior review evidence. Independent review is bound to the recalculated fingerprint and a different user must post. A dedicated employee-level exception case queue, variance thresholds, off-cycle runs and posted-journal reversal remain outstanding.
- **Statutory returns:** immutable monthly and YTD snapshots, separate ZIMRA and NSSA management schedules, agency-specific submission/acknowledgement/payment evidence, and company-scoped evidence-file upload/list/download are implemented. Evidence uploads use the existing evidence-storage service, retain SHA-256 metadata and are verified on download. These schedules are management aids, not certified agency filing layouts, and the app does not transmit filings to either authority.
- **Regulatory boundary:** ZIMRA's 2024 notice states that its new PAYE return replaced Form P2 from January 2024; ZIMRA's 2025 Employee Management Module notice describes employee registration and earnings declarations. NSSA requires monthly P4 employee contribution returns and P4A remittance advice; P4 is filed through the NSSA self-service portal. The current management schedules must therefore not be represented as direct portal submissions or official form exports until the applicable current templates and specifications are validated. References: https://www.zimra.co.zw/public-notices?download=3706%3Apublic-notice-12-of-2024-on-submission-of-new-paye-return ; https://www.zimra.co.zw/public-notices?download=4216%3Apublic-notice-05-of-2025-submission-of-new-paye-return ; https://www.nssa.org.zw/contributions/ ; https://www.nssa.org.zw/record-keeping/
- **Acceptance coverage:** PostgreSQL integration coverage includes leave and employee lock serialization and company-scoped employee/department/leave visibility. Permission-convention tests cover the new Payroll routes. Playwright covers department maintenance, employee lifecycle/rehire, leave reversal, payroll exception recording/recalculation/review, agency schedules and statutory evidence upload. All must pass on the exact final PR head.

### Final acceptance still required

1. Complete the exact-head backend build and PostgreSQL integration suite, frontend typecheck/unit tests/build, Playwright browser acceptance and migration drift/clean-install/hardening checks.
2. Confirm runtime-role RLS and cross-company denial for all Payroll endpoints and evidence download; confirm maker-checker and reversal controls at API level.
3. Complete the outstanding policy-driven leave accrual/working-day configuration and employee-level payroll exception workbench/variance thresholds if those are required for the first production customer configuration.
4. Validate the management schedules against the current official ZIMRA/NSSA formats before representing them as official filing exports; portal transmission remains a separate integration.
5. Merge and deploy only after the exact-head acceptance checks pass and the existing free-tier production constraints are verified. No paid plan, database migration, production data change, merge or deployment is introduced by this implementation update.

## Payroll & HR verification record — 17 December 2026

**Verified PR head:** `4c534966412a9ec99b03aa149ea11ee99e3bab4c`  
**GitHub Actions run:** [#50046442464](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50046442464)  
**Result:** All three jobs succeeded on this exact PR head:
- Backend build, unit tests and PostgreSQL integration tests.
- Frontend typecheck, unit tests, production build and Playwright browser acceptance.
- Migration drift, clean-install, rollback/reapply, RLS runtime-role, backup/PITR and release-hardening checks.
  
The PostgreSQL suite includes company isolation for employees, departments, leave requests, payroll runs and included payroll lines, plus tenant-scoped statutory evidence upload/download and SHA-256 verification. The browser suite covers department maintenance, employee lifecycle/rehire, leave reversal, payroll exception recording/recalculation/independent review and ZIMRA/NSSA schedules/evidence upload. **No schema migration was generated.**

The requested Payroll & HR implementation scope is delivered on PR #127. The remaining items in the prior section are future capability extensions or external regulatory-format integrations, not silently treated as completed: policy-driven leave accrual/working-day calendars, a dedicated employee-level exception queue and variance thresholds, posted-payroll reversal, and certified agency filing templates/direct transmission. The current ZIMRA/NSSA outputs are explicitly management schedules; uploaded evidence files are stored and SHA-256 verified through the existing evidence service.

**Deployment status:** Not yet merged or deployed. The current PR head is verified. Merge and production deployment remain conditional on the updated documentation commit passing the same exact-head checks and confirmation of the existing free-tier production service configuration.


**Free-tier hosting blocker:** the Vercel preview status for this PR reported `build-rate-limit` and linked to an upgrade-to-Pro page. No upgrade has been made and no paid service will be introduced. This is an external hosting quota failure; the three application CI jobs above passed. Keep the PR open and do not trigger production deployment until Vercel permits a preview/production build under the existing Free-plan allowance.


## AP/AR acceptance record — 17 December 2026

**PR #129:** [Complete AP/AR multi-invoice settlement acceptance](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/129)  
**Verified source commit:** `bea1f9a22fcfecd4e9a093e86abab0c832d886aa`  
**GitHub Actions:** [run #50132666569](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50132666569)  
**Result:** all three jobs passed on the same commit.

- Backend build and PostgreSQL integration suite: **691 passed, 0 failed, 0 skipped**.
- Frontend clean install, lockfile integrity, typecheck, unit tests and production build: passed.
- Playwright browser acceptance: passed, including multi-invoice AP payment, AP VAT component allocation, multi-invoice AR receipt and AR VAT component allocation.
- Migration checks: no model drift; clean install; rollback/reapply; least-privilege runtime role; signed RLS context; backup/PITR and hardening checks all passed.

**AP delivered:** multi-invoice same-supplier/currency direct payments; exact bank-to-invoice allocation totals; explicit invoice-line/VAT component allocation for tax-bearing and partial multi-line settlements; WHT excluded from supplier cash. Existing payment-run workspace now supports currency selection and partial amounts, excludes invoices already in an open run, and retains independent authorisation/release revalidation.

**AR delivered:** multi-invoice same-customer/currency receipts; exact receipt-to-invoice totals; explicit invoice-line/VAT component allocation; active customer, invoice ownership, posted/partial status, currency, positive amount and outstanding-balance validation.

**Control boundaries:** the existing payment-run item schema does not persist settlement-component evidence. The service therefore rejects tax-bearing invoices and partial multi-line invoices from payment runs at preparation; those require direct payment with explicit component evidence. No unreleasable payment run is accepted. Existing AP/AR posting, GL, supplier holds, three-way match, procurement milestones, credit limits, credit notes, ECL and statement-reconciliation workspaces are reused.

**Database and deployment:** no schema migration was generated and no production data/schema was changed by this branch. This record is branch acceptance evidence only; PR #129 remains subject to final documentation-commit CI, merge and post-merge verification.


## GL and Financial Period Close acceptance — 17 December 2026

**PR #130:** [GL and Financial Period Close](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/130)  
**Verified implementation commit:** `22d849951027545ec0a625254df2a08c94d3b065`  
**Implementation verification:** [GitHub Actions run #50147698907](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50147698907) — all three jobs passed.

- Backend build and PostgreSQL integration: **697 passed, 0 failed, 0 skipped**. Coverage includes configured non-January fiscal year, retained-earnings transfer, idempotent close, prior-year posting/reversal/reopen blocking, opening-balance continuity, P&L reporting, mandatory six-subledger reconciliation evidence, independent certification, final-month closure and permanent lock.
- Frontend: clean install/lockfile integrity, typecheck, unit tests, production build and dependency audits passed; **65 unit tests passed across 6 files**.
- Playwright: **10 browser tests passed**, including fiscal-year close workspace configuration/preparation/posting/opening-balance verification and permission denial, plus period-close acceptance.
- Migrations and hardening: no model drift or schema migration; clean install, rollback/reapply, append-only/RLS hardening, least-privilege runtime-role API boot, backup/restore and PITR CI fixtures passed.
- Chart-of-accounts hierarchy, posting-source restrictions and existing journal lifecycle controls were reviewed; maker-checker, one-time reversal, immutable history and company isolation tests passed.

**Documentation follow-up:** acceptance record and readiness tracker include the implementation SHA, final PR head and exact-head evidence. The final documentation-inclusive head `baa31434b3f08d9eb85b594911636a66eec54f33` passed all three jobs in [run #50149039663](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50149039663). PR #130 remains draft/open pending final review and merge.

**Production boundary:** no production fiscal-year close, period lock, schema/data/RLS change, merge or deployment has occurred. Existing free-tier hosting constraints remain unchanged; no paid plan is authorised. Production execution remains a separate controlled release step.

## Enterprise module exact-head verification — 18 December 2026

**Branch:** `feature/enterprise-module-final-verified-fix-20261218`  
**PR:** [#139](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/139) (open, draft, not merged)  
**Verified implementation head:** `100548973eaadb1c3dc27e465351eb4b4dea17e5`  
**CI run:** [#50191875144](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50191875144) — all three jobs passed.

| Acceptance area | Exact-head result |
|---|---|
| Backend Release build | Passed |
| PostgreSQL integration | 721 passed; 0 failed; 0 skipped |
| Authenticated Organisation and Platform Administration HTTP tests | Passed within backend suite |
| Group, Exceptions and Public Sector concurrency tests | Passed within PostgreSQL suite |
| Frontend typecheck, unit tests and production build | Passed |
| Dependency audits | Production and complete dependency-tree audits passed |
| Playwright | 13 passed; includes Organisation and Platform Administration workflows |
| Migration drift and clean install | Passed; 66 migrations applied |
| Migration rollback/reapply | Passed; 63 after rollback, 66 after reapply; PostGIS removed/restored as expected |
| Append-only, RLS and runtime-role checks | Passed |
| Isolated physical PITR recovery | Passed; measured rehearsal RPO 4s / RTO 3s |

This run verifies the implementation head only. The subsequent documentation-only commit must receive a fresh exact-head run before the updated readiness record is treated as final.

**Still outstanding before production release:** complete the remaining module-family acceptance matrix where workflows are not yet exhaustive; independently verify live-production RLS/runtime-role activation and production recovery evidence; clear the existing Vercel Free-plan build-rate quota without introducing a paid dependency; complete required environment approvals and deployment controls; and review/approve PR #139. No production database, production tenant data, merge or deployment was changed by this verification cycle. Do not infer live Neon RPO/RTO from the isolated CI rehearsal.


## Enterprise module exact-head verification update — 18 December 2026

**Current PR head verified:** `18e5a3ff92664cbf6d4b5d1085567c7e79320c71`  
**PR:** [#139](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/139) (open, draft, not merged)  
**Exact-head GitHub Actions:** [run #50199615816](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50199615816) — all three jobs succeeded on this commit.

- Backend Release build and PostgreSQL integration suite: **722 passed, 0 failed, 0 skipped**.
- Frontend typecheck, unit tests, production build and production/full dependency audits: passed.
- Playwright: **13 passed**. The run includes Organisation branch administration, Platform Administration plan/tenant provisioning and rejection of tenant-admin credentials, plus the existing GL close, period close, AP/AR, IFRS 18 and Payroll & HR browser scenarios.
- Migration lifecycle: model/migration drift check passed; **66** migrations applied to a clean database; rollback/reapply passed (63 then 66 migration records, PostGIS removed then restored).
- RLS/runtime-role, append-only hardening, production migration guard, backup/restore and isolated CI PITR checks: passed.
- The exact-head CI run is test evidence only. It does not establish that every workflow in all ten module families is exhaustive or independently accepted.

**Module acceptance disposition:** CRM, Grants, Group, Exceptions, Organisation, Platform Administration, Tax, Reporting, Governance and Public Sector have targeted implementation and regression coverage. The ten workstreams are **not declared complete**. Remaining capability-level acceptance includes full CRM quote/fulfilment/returns lifecycle; complete Grants award/restriction/sub-award/beneficiary/closeout lifecycle; Group intercompany matching, consolidation/elimination and NCI reconciliation; Public Sector tender-to-GRN and IPSAS 24/cash-basis statutory lifecycle; Tax AR/AP posting, DSWT/ECOT registers, remittance/filing and jurisdictional review; Reporting full framework-specific statement/disclosure tie-outs, exports and reproducibility; Governance delegation, approval matrix, recertification and emergency-access expiry; Exceptions source-linked safe retry/idempotency and full resolution evidence; Organisation invitation/membership, capacity, activation/deactivation and subscription lifecycle; and Platform Administration support grants, tenant lifecycle, plan enforcement, operational checks and recovery.

**Release boundary:** PR #139 remains draft and unmerged. The Vercel check is still blocked by the Free-plan build-rate quota. Live production API/browser acceptance, production tenant A/B isolation, live RLS/runtime-role verification, production recovery/PITR, provider deployment-gate verification and operational approvals remain separate release blockers. No production records/settings were changed. The next documentation-inclusive commit must pass the same exact-head workflow before this update is treated as final.


## Reporting & BI — consolidation, management reporting and export reproducibility increment — 18 December 2026

**PR:** [#141](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/141) (draft/open; not merged).  
**Implementation scope:** current branch adds the capabilities below on top of the existing ledger reconciliation and immutable full-statement snapshot work.

- **Consolidated statement of financial position:** presents assets, liabilities and equity in the parent functional/presentation currency, includes the balancing current-result/group-attribution bridge and NCI, and exposes an explicit accounting-equation difference and balanced status. Comparative point-in-time consolidation now returns account-level movements between two explicitly selected dates. Period alignment is enforced independently for both dates.
- **Consolidated profit or loss:** new period-specific GL aggregation translates foreign-operation income and expenses at effective posting-date exchange rates, retains rate source/reference evidence, eliminates only linked and reconciled source/mirror journals, and reports unmatched, invalid, mismatched and orphaned intercompany P&L journals as exceptions. NCI profit attribution uses effective ownership through the full subsidiary chain.
- **Management reporting:** new company-scoped management performance endpoint compares explicitly selected current and comparative periods from posted/reversed GL activity, excludes year-end transfer journals, and returns revenue, expenses, operating result, monthly trend, journal count and account breakdown in the company's functional currency. The Reporting workspace displays these measures and includes them in its CSV export.
- **Filters and security:** new endpoints use reports.financial.read or group.consolidation.read; date windows are validated; service-level negative tests reject another legal company in the tenant and a company in another tenant. Browser workflows cover comparative consolidation, consolidated P&L and management KPIs.
- **PDF/Excel reproducibility:** XLSX ZIP entries now use a fixed timestamp and snapshot PDF generation uses the snapshot's original UTC timestamp. A backend test asserts byte-for-byte identical PDF and XLSX output for identical sealed report data.

**Acceptance evidence added:** PostgreSQL tests cover foreign-currency P&L translation, linked intercompany P&L elimination, unmatched/orphaned and mismatched balances, management KPI comparisons, year-end exclusion, tenant/company denial and reproducible exports. Permission reflection tests cover the new API routes; Playwright tests cover the Reporting and Group workflows.

**Verification boundary:** exact-head CI for the current PR head 986a6a7acde89c1291072dac853cfc02b1e25c7b is run [#50205284043](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50205284043), currently pending at the time of this update. Do not mark these new changes verified until backend/PostgreSQL, frontend build, migrations and Playwright all pass on the documentation-inclusive final head.

**Still open:** complete consolidated cash-flow, changes-in-equity and notes/disclosure statement integration; comparative consolidated profit-or-loss reporting; framework-specific consolidated presentation; full authenticated HTTP tests (the current new tests include service-level isolation and route-permission checks, not a complete live authenticated API matrix); controller-level PDF/XLSX export-content parity from a sealed snapshot; and exact-head CI. No production records, settings, RLS policies, merge or deployment were changed.


### Reporting authenticated API acceptance extension — 18 December 2026

A PostgreSQL-backed authenticated HTTP integration test has now been added for the new Reporting & BI routes. It provisions a parent and EUR subsidiary, signs requests with a tenant-bound reviewer identity, and exercises the consolidated statement of financial position, comparative consolidated position, consolidated profit-or-loss and management-performance endpoints. The fixture verifies posting-date FX evidence, the accounting equation, NCI allocation and current/comparative GL performance. It also checks that a read-only financial-report role cannot call group consolidation routes and that a token claiming a different tenant/company is rejected.

The test is committed on PR #141 but is **not yet verified**. It must pass in the final exact-head PostgreSQL/API run. The earlier statement that authenticated HTTP coverage was entirely absent is superseded by this new test; full endpoint and negative-case breadth remains open.



### Reporting & BI final engineering verification — 18 December 2026

**Verified code head:** `1219bbf723355f512e5b26276c7ebadeb0b3f08b`. Exact-head GitHub Actions run [#50211913922](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50211913922) passed all three jobs:

- Backend build and PostgreSQL integration: **733 passed, 0 failed, 0 skipped**.
- Frontend typecheck, unit tests, production build and dependency audits: passed.
- Playwright browser acceptance: **19 passed**.
- Migration/model drift check, clean application of the full migration chain, rollback/reapplication, production SQL generation, signed RLS context, non-owner runtime-role boot, backup/restore, PITR fixture and fail-closed release gate: passed.

**Defects corrected before this passing run:** management reporting now enforces the authenticated legal-company scope; malformed snapshot JSON is asserted using the correct derived JSON exception type; the authenticated reporting fixture provisions an active tenant subscription; read-only API acceptance uses a JWT role that matches the persisted user role; the migration-gate fixtures match the 67-entry inventory; and the browser snapshot assertion uses an unambiguous status locator.

**Reporting acceptance now covered:** authenticated consolidated position, comparative consolidated position, consolidated profit-or-loss, management-performance, foreign-exchange rate evidence, reversed-period rejection, sibling-company and cross-tenant rejection, and permission denials for group consolidation and PDF export. Browser coverage verifies comparative consolidation, FX evidence, management reporting, snapshot reopening and export controls.

**Still open — do not mark the whole Reporting & BI module complete:** consolidated cash-flow, changes-in-equity and notes/disclosure statement integration; comparative consolidated profit-or-loss; framework-specific consolidated presentation/disclosures; controller-level PDF/XLSX content parity against one sealed snapshot; and broader IFRS, IFRS for SMEs, US GAAP and IPSAS statement/disclosure acceptance. The successful run verifies the code head above; this documentation update is a later commit and requires its own exact-head CI run. No production data, paid plan, mainline merge or deployment was changed.



### Reporting & BI — exact-head verification update — 18 December 2026

**Verified PR #141 head:** `8166f56987a2fb4b0d2dc6adcb1109290d5c3b97`. GitHub Actions [#50220960281](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50220960281) passed all three jobs (backend/PostgreSQL, migrations/hardening/recovery, and frontend/browser/dependency audits). The backend TRX artifact confirms **733/733 passed, 0 failed, 0 skipped**. The authenticated Reporting API test now verifies PDF and XLSX controller responses against a sealed snapshot after the underlying ledger changes, including deterministic repeated bytes, document content/hash parity, snapshot retrieval, mismatched-period rejection, and negative company/tenant/permission cases.

**Still open:** consolidated cash-flow, consolidated changes-in-equity, consolidated notes/disclosures, comparative consolidated P&L acceptance, framework-specific consolidated presentation/disclosures, and independent accounting review. Existing company-level cash-flow, equity and notes services are not proof that these statements are integrated into a group-consolidated pack. The exact-head CI result does not certify production Neon RLS/runtime-role, live backup/PITR, operational approvals or deployment. PR #141 remains open and unmerged.


## Reporting & BI exact-head verification — PR #141 — 18 December 2026

**Verified head:** `3ef1b20afe425139e5cc50790ec60155cb4634c7`  
**GitHub Actions:** [#50223067671](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50223067671) — all three jobs passed.

- Backend/PostgreSQL: **733 passed, 0 failed, 0 skipped**.
- Frontend typecheck, unit tests, production build, dependency audits and IFRS 18 browser workflow: passed.
- Playwright: **19 passed**.
- Migration drift, clean install, rollback/reapply, RLS/hardening/runtime-role checks and CI backup/restore/PITR fixture: passed.
- Authenticated reporting API acceptance includes comparative consolidated P&L and invalid period-order rejection.
- PDF/XLSX controller parity is covered against one immutable sealed snapshot, including byte equality and content/hash parity.

**Remaining reporting acceptance:** consolidated cash-flow, changes-in-equity and notes/disclosures; a translated/eliminated consolidated statement pack; consolidated five-statement reconciliation; framework-specific presentation/disclosure matrices and independent accounting review. The existing individual-company statement pack does not meet the group-consolidated requirement.

**Release boundary:** PR #141 remains draft, open and unmerged. This CI run does not establish live Neon production RLS/runtime-role activation, production backup/PITR, operational approvals or deployment readiness. No production data or settings were changed.


## Group-level Reporting & BI implementation increment — 18 December 2026

PR #141 now includes an integrated group statement-pack API with consolidated cash flow, changes in equity, legal-entity notes/disclosures, five-statement reconciliation, and group PDF/XLSX exports. Cash-flow movements use transaction-date FX; opening/closing cash use their relevant balance-sheet dates. Matched internal cash settlements are eliminated only when both linked cash journals reconcile in presentation currency. Cash-to-position reconciliation uses company/account identity, not chart-code matching. Equity includes owner/NCI profit attribution and entity-level CTA allocation by effective ownership. PostgreSQL authenticated API tests cover the group pack, cash settlement elimination, note schedules, and PDF/XLSX export parity.

**Not complete:** notes remain entity schedules in functional currencies; cross-currency note aggregation, complete framework-specific disclosures, recipient-classified dividend movements and independent accounting review remain outstanding. The pack reports these limitations and must not be treated as complete or framework-certified. Exact-head CI for the latest code is pending; no new test is marked passed until that run succeeds. PR #141 remains draft/unmerged and production release gates remain open.


### Group Reporting & BI — note FX translation and dividend attribution update — 18 December 2026

Implemented source-date-aware group note translation for invoice-currency AR/AP balances (closing rate), share capital and segment journal movements (transaction-date rate), intercompany disclosures (transaction-date rate), FIFO cost layers (receipt-date rate), AVCO inventory (rolling weighted-average historical rate reconstructed from dated movements), and PPE (historical acquisition or latest fair-value measurement date, plus dated depreciation). Translated note amounts carry selected-rate provenance. AVCO is accepted only when complete movement history reconciles to both the inventory register quantity and value; PPE is accepted only when the derived functional carrying amount reconciles to the fixed-asset register. Missing rates, unsupported inventory valuation bases, incomplete movements and register differences remain visible exceptions and keep the pack incomplete.

Dividend recipient classification is now persisted and editable through an authenticated endpoint. Parent-owner and NCI distributions are translated at declaration-date rates; NCI-only distributions adjust the owners/NCI attribution split by effective group ownership while preserving total equity. A declaration must have a matching posted journal on its declaration date. Intra-group dividends are not marked eliminated unless a matched, journal-linked intercompany record matches recipient, date, amount and currency. API tests include recipient validation across tenant boundaries and the unmatched-intragroup negative case.

**Acceptance state:** implementation and regression tests are committed on PR #141. Exact-head backend/PostgreSQL, migration and frontend/browser CI is pending; no test is recorded as passing until the latest run completes. Framework-specific note completeness, qualitative disclosures, independent accounting review and production release controls remain open.


## Reporting & BI and Group Statement Pack — exact-head correction status — 18 December 2026

PR #141 remains **draft, open and unmerged**. The prior exact-head workflow [#50247719054](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50247719054) completed with mixed results on `7cff5122fe322d284f926124b61ba7bb19c4c5ca`:

| Verification | Result |
|---|---|
| Backend build | Passed |
| Backend/PostgreSQL tests | **732 passed, 1 failed** |
| Migration drift, clean install, rollback/reapply, hardening and boot | Passed |
| Frontend typecheck, unit tests, build and dependency audits | Passed |
| Playwright browser acceptance | **21 passed, 1 failed** |

Two acceptance defects were isolated and corrected on the PR branch:
1. Group reporting API acceptance expected NCI share of 15. The API returned 12, consistent with 20% of subsidiary profit after translated depreciation (subsidiary profit 60); parent-owner share remains 68. The expected value is corrected to 12.
2. The group PDF/XLSX browser test used `toContain` against an array of export URLs. It now uses `toContainEqual` for both expected URL fragments. The observed PDF endpoint call was correct; the failure was in the assertion.

**No acceptance result is upgraded to passed by these code changes.** Await a new workflow on the corrected exact head and require every backend/PostgreSQL, migration/hardening/recovery, frontend, dependency-audit and browser job to pass.

The integrated branch contains the PR #140 Reporting reconciliation work as well as the group statement pack. PR #140 must not be merged separately. Once exact-head CI is green, reconcile the audit/readiness evidence, make PR #141 ready for review, and merge the integrated branch only after confirming no unresolved conflicts or required reviews.

Group-level implementation now includes the consolidated five-statement pack, cash-flow translation and settlement elimination, equity/CTA ownership attribution, translated group note schedules, dividend recipient classification, intercompany dividend matching, reconciliation exceptions, and PDF/XLSX exports. Remaining release and product gates include group snapshot sealing/list/reopen, full framework-specific presentation and disclosure coverage, qualitative statutory notes, independent accounting review, production Neon tenant/RLS/recovery verification and controlled deployment approval.

No production deployment, production financial-data mutation, statutory filing or framework compliance certification is claimed by this branch.


### Group statement snapshot lifecycle — 18 December 2026
- [x] Implement root-company-scoped immutable group snapshot storage with SHA-256 verification and frozen sorted member-company IDs.
- [x] Add API routes to seal, list, reopen, and export a saved group snapshot to PDF/XLSX without recalculating its source payload.
- [x] Add UI controls for sealing, listing, reopening and exporting saved snapshots.
- [x] Add PostgreSQL append-only, group-scope and authenticated API/export-permission acceptance tests.
- [ ] Pass backend/PostgreSQL, migration/hardening/recovery, frontend and browser checks on the exact final PR head; update this tracker with actual results.
- [ ] Complete prepared/reviewed/approved/published issuance workflow and independent reviewer controls before treating a snapshot as an approved report.

- [x] Serialize snapshot creation with group-tree mutations using the existing tenant-scoped advisory transaction lock; require `reports.export` in addition to group-read for sealing and exports; hide those UI actions without export permission.

- [x] Verify a later subsidiary re-parenting does not alter the frozen member list or payload of an earlier group snapshot.


### Group and Reporting & BI follow-up hardening — 18 December 2026
- [x] Extend group snapshot isolation acceptance to a separate tenant as well as a different group within the same tenant.
- [x] Extend the immutable-snapshot migration rollback guard to all `reporting.%snapshot.v1.%` keys, including group snapshots.
- [x] Surface reconciliation-derived DRAFT versus RECONCILED-subject-to-approval status on company statement snapshots and PDF/XLSX exports.
- [x] Correct the Playwright strict-locator ambiguity for the repeated group snapshot hash.
- [ ] Pass all backend/PostgreSQL, migration/hardening/recovery, frontend/dependency and browser checks on the exact final head.

The report status is not an approval/publication workflow. Preparer/reviewer separation, approval evidence, framework-specific accounting/disclosure engines, qualitative statutory notes, complete subledger bridges and independent accounting review remain outstanding. No certification or production release is implied.


### Reporting & framework continuation — 18 December 2026

- [x] Add a controlled 24-topic accounting/disclosure reference matrix for IFRS, IFRS for SMEs, US GAAP and accrual IPSAS, including edition/effective-date and non-equivalence controls. See [Framework Accounting & Disclosure Matrix](FRAMEWORK_ACCOUNTING_DISCLOSURE_MATRIX.md).
- [x] Implement prepared/reviewed/approved/published issuance for immutable group statement snapshots using append-only hash-chained events, authenticated actors, separate review/approval/publication permissions and maker-checker separation.
- [x] Add a PostgreSQL positive-path group issuance test with four distinct actors, self-review/reviewer-approval/approver-publication rejection and event-chain reload.
- [ ] Pass exact-head backend/PostgreSQL, migration/hardening/recovery, frontend and Playwright CI on the final documentation-inclusive PR head. The newly added group lifecycle test is not yet verified.
- [ ] Complete the detailed framework accounting and disclosure engines, transition logic, local adoption and independent accounting validation. The reference matrix is not compliance evidence.
- [ ] Implement generic versioned actual-versus-budget/forecast, scenario analysis, dimension-aware drill-through and quantified variance explanations. Existing operational summary, cash forecast and IPSAS 24 comparison do not close this scope.
- [ ] Implement period-aware subledger schedules and quantified AR/AP/procurement/cash/inventory/manufacturing/fixed-assets/payroll/tax/projects-grants/public-sector-to-GL reconciliation bridges.
- [ ] Complete authenticated API and browser positive/negative acceptance for group/report scope, cross-company and cross-tenant denial, report filters, drill-through, issuance roles and exports.
- [ ] Close independent accounting review and production recovery/security/release gates.

**Fresh production Neon inspection (read-only, 18 December 2026):** PostgreSQL 18; RLS enabled/forced on 163/164 public base tables (only public.spatial_ref_sys excluded); 161 policies across 161 tables; apex_app has no superuser or BYPASSRLS; Neon Auth and Data API disabled. Production branch protection is off, project IP allowlist is empty and block_public_connections is false. One manual snapshot dated 9 December was returned; six-hour history retention remains. Owner-approved RPO/RTO, fresh production PITR/time-travel recovery, off-platform backup retention, monitoring/alert evidence and independent recovery sign-off remain open. No production setting or data was changed.

No merge, production deployment, framework compliance certification or statutory filing is claimed by this update.

## 18 December 2026 — Group and Reporting & BI engineering cycle

- [x] Company and group snapshot issuance API/UI: Prepared, Reviewed, Approved, Published.
- [x] Maker-checker separation and append-only hash-chained issuance evidence; migration rollback protection for issuance events.
- [x] Effective-dated framework accounting-policy configuration and separate PAAB adoption/local-pronouncement register.
- [x] Group qualitative disclosure template catalogue and per-entity completion checklist.
- [x] Cost-centre, segment, fund-centre and grant GL dimension drill-down.
- [x] AR/AP period-end and posted-source reconciliation corrections.
- [ ] Implement and test executable topic-level recognition/measurement engines, framework presentation mappings and disclosure validators across IFRS, IFRS for SMEs, US GAAP and IPSAS.
- [ ] Complete historical as-of bridges for inventory, fixed assets, payroll, tax, projects, grants and public-sector commitments; complete dimension-level subledger-to-GL reconciliation and budget/forecast/scenario integration.
- [ ] Pass exact-head CI for the latest branch head, including new policy, issuance, group disclosure and dimension-drilldown PostgreSQL tests.
- [ ] Obtain signed independent accounting review and PAAB/local adoption confirmation; do not self-certify.
- [ ] Complete current-production backup/restore drill, off-provider encrypted backup, RPO/RTO, app TLS, IP/MFA controls and production migration parity.

### Production Neon evidence
Production uses PostgreSQL 18.7 and has 66 migrations through 20261213110000_VersionDeploymentProfileApplications. RLS is enabled and forced on 163/164 public tables; spatial_ref_sys is the sole non-RLS table. Runtime apex_app has no superuser or BYPASSRLS capability. However, production branch protection is unavailable on the current Free plan; IP allow-list is empty; public connections remain allowed; organisation MFA enforcement is off; PITR history is six hours; only one manual snapshot is available (9 Dec); and the only restore rehearsal branch is stale, with five migrations and no RLS. A current recovery drill is therefore not proven. No production changes were made.


### Budget performance and scenario analysis — 18 December 2026
- Added a Reporting & BI budget-performance facade over the existing approved Public Sector Budget Allocation, Grant Budget and Project budget services. The API preserves the basis of each source: public-sector fiscal-year approved allocation vs posted GL actual; grant-to-date budget vs grant-tagged posted GL actual; project-to-date budget vs approved timesheet billable value (not ledger cost).
- Added an assumption-driven management scenario API and Reporting & BI screen. It uses the trailing three calendar months of posted GL income/expense as a baseline and compounds user-supplied monthly growth assumptions for up to 24 months. It is explicitly not an approved budget, statistical forecast, full cash forecast or accounting measurement.
- Reconciliation now blocks historical inventory, fixed-asset and bank reconciliations when only current-position registers are available. Payroll reconciliation is restricted to same-company posted payroll journals and periods on or before the as-of month.
- Still required: periodised commercial/NGO budgets, approved forecast versions, dimension-level budget/actual comparisons, quantified variance explanations, seasonal/backlog/capacity/working-capital/FX assumptions and complete historical inventory/fixed-asset/bank source snapshots. Historical payroll liabilities, PAYE/NSSA, tax, projects, grants and public-sector commitment bridges need dedicated control-account acceptance.

## Reporting & BI / Group release gate refresh — 18 December 2026

- [x] Group snapshot issuance workflow implemented: Prepared → Reviewed → Approved → Published, distinct authenticated actors, separate permissions, append-only hash-chained evidence, saved snapshot reopen and PDF/XLSX export.
- [x] Added a group independent accounting review checklist for a qualified human reviewer.
- [x] Added four-framework topic reference matrix and effective-dated policy configuration. The framework engine completeness flags remain false; no framework compliance claim is permitted.
- [x] Added budget-performance facade, management scenario analysis and posted-GL dimension drill-down for branch, cost centre, segment, fund centre and grant with source-basis limitations.
- [ ] Complete periodised commercial/NGO budgets, approved forecast versions, dimension-level budget/actual and quantified variance explanations.
- [ ] Complete subledger bridges beyond the current AP, AR, Inventory, FixedAssets, Payroll, Bank and invoice VAT/WHT tax control-account reconciliation areas, including PAYE/NSSA, withholding filing liabilities, grants, projects, procurement/manufacturing and public-sector commitments.
- [ ] Obtain signed independent accounting review; the checklist is preparation only.

### Current production Neon evidence (read-only)
Production branch production is on PostgreSQL 18 with 66 applied migrations through 20261213110000_VersionDeploymentProfileApplications; the active branch has 69 migration IDs. 163/164 public tables have RLS enabled and forced. spatial_ref_sys is the sole non-RLS table. The apex_app runtime role has no superuser/BYPASSRLS/role/database/replication privileges and no role memberships. ApexRlsContextSigningKeys and __EFMigrationsHistory have forced RLS with no policies and no runtime-role table privileges. 161 public tables have explicit policies.

Production has no automatic snapshot schedule, one manual snapshot dated 9 December 2026 and six-hour PITR history. The production branch is unprotected; IP allowlist is empty and public connections are enabled. pg_stat_ssl on the Neon management session reported ssl=false, which does not establish application-connection TLS. No production changes were made.

Release blockers: current exact-head CI; controlled application of three pending migrations; affordable current backup/off-platform retention; witnessed recovery from current schema with approved RPO/RTO; application TLS proof; owner-approved IP/public-access restrictions and MFA/access plan; independent accounting review; framework engine and subledger bridge completion. Do not deploy or certify until these gates are evidenced.

### Periodised grant budget reporting — 18 December 2026
- [x] Add a selected-period grant budget reporting API using month-specific budget lines and grant-tagged posted/reversed GL actuals from the same company and date range.
- [x] Prevent annual grant budget rows from being prorated into partial calendar years; retain excluded annual-budget accounts in the report and mark the comparison non-comparable.
- [x] Add PostgreSQL acceptance coverage for month cut-off, posted actuals and annual-budget non-proration.
- [ ] Confirm the new tests and endpoint on exact-head CI; add authenticated API permission and cross-tenant negative coverage.
- [ ] Extend periodised budgets to commercial departments and project cost budgets; add approved forecast versions and period-aligned dimension-level budget/actual comparisons.

### Additional payroll statutory bridge — 18 December 2026
- [x] Add PAYE, combined employee/employer NSSA and AIDS Levy source-to-GL reconciliation against exact posted Payroll journal liability legs.
- [x] Validate same-company active Liability accounts, currency/FX/base amount, missing/duplicate legs and draft/unposted payroll runs.
- [x] Add PostgreSQL positive and mismatch acceptance coverage.
- [ ] Confirm the new bridge tests on exact-head CI and add authenticated API/browser permission and negative-case coverage.
- [ ] Extend tax reconciliation to PAYE/NSSA filing return and payment evidence, and complete withholding filing liabilities and other specialist bridges.


### Reporting & BI follow-up — periodised grant isolation acceptance — 18 December 2026
The periodised grant budget PostgreSQL suite now includes a negative-case fixture for actual-only account visibility and exclusion of draft, out-of-period and other-grant journal activity. The report must remain non-comparable when an actual-only account has no matching period budget. This test is committed on the active PR #141 branch; no passing status is claimed until CI completes on the exact commit. Commercial budgets, approved forecast versions and dimension-level budget/actual variances remain open.

### Production Neon recovery evidence — 18 December 2026
- [x] Daily encrypted direct-Neon logical backup completed; SHA-256 and keyed HMAC checks passed.
- [x] Production-derived backup restored into isolated PostgreSQL 18.7/PostGIS 3.6.4; schema object counts and extensions matched.
- [x] Isolated copy advanced from the valid 66-of-69 migration prefix to all 69 reviewed migrations.
- [x] RLS hardening, least-privilege runtime role, signed RLS context, forged-bypass rejection and API readiness passed; API returned HTTP 200.
- [x] Measured RPO sample 59 seconds; end-to-end restore-to-API-ready RTO sample 79 seconds. Production database remained unchanged.
- [ ] PITR restore remains untested; six-hour history window and 1 GiB change-history limit remain constraints.
- [ ] Protect production branch, configure a safe IP allowlist, prove active application-session TLS, review two forced-RLS tables without policies, and obtain independent signed security/recovery approval.
- Evidence: `docs/release-evidence/production-neon-security-recovery-assessment-2026-12-18.md`; workflow [#50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455).

### Production-derived recovery rehearsal — 18 December 2026
- [x] Run 50306301455 completed: encrypted production-derived logical backup restored to isolated PostgreSQL 18.7.
- [x] Active branch migrations rehearsed through 69 migrations; RLS hardening, restricted runtime role, signed context, forged-bypass denial, tenant assignment checks and API health HTTP 200 passed.
- [x] Measured backup-age RPO 59 seconds and restore-to-API-readiness RTO 79 seconds in this controlled run.
- [ ] PITR was not used or verified; run a selected-point restore rehearsal.
- [ ] Approve the maximum RPO under daily backup cadence and off-platform retention; the 59-second sample is not the schedule's maximum loss window.
- [ ] Restrict public connections and configure IP allowlist only after approved application/admin egress addresses are known; verify application-side TLS and branch protection.
- [ ] Exact-head PR CI and independent accounting review remain merge/release gates.

Evidence: docs/release-evidence/neon-production-recovery-2026-12-18.md, docs/release-evidence/neon-production-recovery-evidence-2026-12-18.json and docs/release-evidence/neon-production-migration-rehearsal-2026-12-18.json.


### Tax reporting source-posting eligibility — 18 December 2026
VAT output/input and WHT reports now exclude non-draft invoice rows unless they reference a journal in the same company with Posted status. PostgreSQL acceptance includes missing journal, draft-linked journal and cross-tenant exclusions. The tax-control-account bridge remains the separate exact GL reconciliation; filing/payment evidence and complete reversal/credit-note handling remain open. Exact-head CI is required before this change is accepted.


### Grant cost-centre budget variance — 18 December 2026
Implemented optional company-owned cost-centre allocation on grant budget lines, API validation, cost-centre-aware period budget/actual grouping, unique dimension-period database enforcement and PostgreSQL acceptance for separate cost-centre variances. Migration `20261218150000_AddGrantBudgetCostCentreDimension` is committed. Mark pending until exact-head backend/PostgreSQL CI and migration execution pass. This does not close approved NGO forecast versioning or commercial budgets and scenarios.


### Grant budget cost-centre dimension — implementation; verification pending — 18 December 2026
The grant budget write API and reporting service now support optional cost-centre dimensions. Database constraints enforce same-company cost-centre references and unique period keys, including null/unallocated dimensions. The report calculates cost-centre/account variances and explicitly blocks comparison for partial-year annual budgets, incomplete monthly schedules, actual-only combinations or unresolved dimensions. Added PostgreSQL dimensional variance coverage. CI previously identified compile errors in the hand-authored migration/snapshot and a Playwright selector ambiguity; fixes are committed. Do not mark this gate passed until migration drift/clean install, backend PostgreSQL suite and authenticated browser suite all pass on the same exact head.


### Grant budget dimensional migration/browser follow-up — verification pending — 18 December 2026
Follow-up CI compiled the backend, then identified one remaining model/migration drift: the legacy GrantId-only index is redundant because the new composite index begins with GrantId. Migration Up/Down and the EF snapshot have been corrected to remove/reinstate that index consistently. The reporting browser test now uses an exact Dimension label selector and checks the account name as a substring of the combined code/name table cell. A new exact-head workflow must still verify migration drift, clean database migration, PostgreSQL tests and the complete browser suite.


### Project GL bridge and planning gaps — implementation in progress — 18 December 2026
Added a project budget-to-posted-expense bridge using exclusive project cost-centre attribution. Shared or absent cost centres deliberately produce a non-comparable result and no fabricated GL allocation; approved timesheet billable value is reported separately. The API and service are committed, but exact-head CI and authenticated PostgreSQL acceptance are pending. Commercial budget versioning, approved forecast lifecycle/scenario governance, common commercial/NGO dimension reporting, procurement/manufacturing/public-sector subledger bridges and executable four-framework accounting engines remain open. The current management scenario endpoint is a posted-GL what-if, not an approved forecast.

### Migration inventory correction — 18 December 2026
Exact-head migration verification found 70 EF migration IDs while the release inventory recorded 69. Added 20261218150000_AddGrantBudgetCostCentreDimension to the inventory and corrected counts to 70 migration IDs / 69 migration source files. This corrects the inventory mismatch only; rollback/reapply and all remaining exact-head gates must pass on the new head.


### Exact-head follow-up — grant budget and payroll fixture corrections — 18 December 2026
The previous backend run exposed a partial-year grant test that expected an annual budget account row to remain visible even though its amount is excluded from the selected partial period. The reporting service now retains that account/dimension row with zero included budget and keeps the report non-comparable; it does not prorate the annual amount. A payroll statutory mismatch test also edited a posted journal line, contrary to the ledger immutability invariant. The fixture now creates a separate balanced posted adjustment journal to produce the deliberate PAYE mismatch. These corrections, the project GL bridge and its shared/unassigned-cost-centre negative test, and the 70-ID migration inventory correction all require a fresh exact-head CI run. No pass is claimed.


### Project dimension propagation — 18 December 2026
Added direct ProjectId attribution to posted journal lines and propagated it through project-linked work-order production issues/receipts, purchase-order goods receipts and PO-linked AP invoices. Directly tagged GL expense lines now drive project budget reconciliation; exclusive cost-centre fallback is retained only for legacy untagged journals. New PostgreSQL tests cover direct project GL actuals, procurement GRN tagging and AP invoice expense tagging. New migrations: 20261218170000_AddProjectJournalAttribution, 20261218180000_AddWorkOrderProjectAttribution and 20261218190000_AddProcurementProjectAttribution. Migration inventory now records 73 IDs / 72 source files. Exact-head CI is pending.

### Remaining project and production acceptance
Project payroll cost allocation from approved timesheets and payroll lines, labour/overhead absorption evidence, duplicate-cost prevention, project commitment/AP payment/reversal reporting, WIP roll-forward and full project cost closeout remain open. Manufacturing already posts component issues to WIP and finished-goods receipts at material + entered labour + entered overhead cost; source reconciliation for labour and overhead is not complete. Existing procurement PO commitments and AP invoice realisation/release are implemented for public-sector commitments; project-level reporting and negative acceptance remain open.


### First executable framework treatment engine slice — 18 December 2026
The framework policy workflow now supports explicit executable treatment codes and validated parameter JSON, rather than relying only on narrative policy text. A published, effective, company-scoped policy can be executed through POST /api/v1/reports/framework-accounting-policies/execute. The deterministic engine currently supports: (1) inventory recognition and lower-of-cost-and-NRV for IFRS, IFRS for SMEs and non-LIFO/non-retail US GAAP; (2) IPSAS exchange inventory at lower of cost and NRV; (3) IPSAS non-exchange inventory at lower of cost and current replacement cost; and (4) PPE recognition plus cost-model straight-line depreciation for each of the four frameworks. Outputs include recognition conclusion, measurement/write-down or depreciation, carrying amount, presentation classification and a generated disclosure schedule. Unsupported topics, unapproved/unpublished/ineffective policies, missing NRV/replacement-cost evidence, and unsupported inventory cost formulas fail closed. Added deterministic tests for all four frameworks' inventory/PPE slices, US GAAP LIFO rejection and IPSAS non-exchange replacement cost.

This is an executable, tested first slice—not a complete accounting engine or compliance certification. Revenue recognition, financial instruments/ECL, leases, provisions, impairment, tax, grants/transfers, business combinations, foreign currency, segment reporting, subsequent events, accounting estimates/errors and the remaining required topics still need separate executable treatments, journal integration, presentation schedules, disclosures, effective-standard edition mapping and independent accounting review. Engine completeness flags remain false and the coverage response explicitly keeps certification blocked.


### Payroll-to-public-sector and NGO dimension bridge — 18 December 2026
Payroll calculation now snapshots each employee's active department cost centre, fund centre and grant onto the payroll line. Public-sector payroll calculation fails closed if any employee lacks an active department with a fund centre, or if department dimensions reference inactive/foreign cost centres, closed/foreign fund centres or foreign grants. Payroll posting groups salaries, employer NSSA, PAYE, NSSA, AIDS Levy and net-pay journal lines by the exact cost-centre/fund-centre/grant combination, so posted payroll expense is visible to the public-sector budget-versus-actual and NGO grant reporting dimensions. Added PostgreSQL integration coverage for multiple fund/cost-centre payroll groups. Migration `20261218200000_AddPayrollLineAccountingDimensions` brings the inventory to 74 migration IDs / 73 source files. Exact-head CI remains pending.

This does not yet allocate payroll cost across multiple projects from approved timesheet hours. Project payroll allocation still needs a controlled allocation/evidence model, source-journal reconciliation and duplicate-allocation prevention; project WIP labour/overhead absorption therefore remains open.


### Payroll and manufacturing GL bridge increment — 18 December 2026
Payroll calculation now carries department/project, cost-centre, fund-centre and grant dimensions onto each payroll line; public-sector payroll rejects missing fund-centre assignments. Payroll expense and statutory/net-pay postings are grouped by those dimensions and retain project attribution on salary and employer-NSSA expense lines. Added payroll dimension columns, foreign keys, indexes and migration-inventory evidence.

Manufacturing completion now explicitly posts direct labour and absorbed overhead into WIP before the finished-goods receipt clears WIP. Both absorption accounts and the WIP control must be configured as active, postable company accounts of the expected types; the workflow fails closed when they are absent or invalid. Added PostgreSQL acceptance assertions for the absorption journal and the finished-goods valuation. This closes a real accounting gap: recording labour/overhead only in work-order costing and including them in finished-goods unit cost did not previously create the corresponding WIP ledger movements.


### Framework engine expansion: provisions — 18 December 2026
Added executable provisions recognition and measurement treatments for IFRS, IFRS for SMEs, US GAAP and accrual IPSAS. The IFRS-family/IPSAS treatment requires a documented present obligation, probable outflow, reliable measurement and positive best estimate; it discounts the best estimate only when the entity evidences material time value and supplies a settlement horizon and discount rate. The US GAAP treatment separately applies the probable-and-reasonably-estimable loss-contingency threshold and remains undiscounted; discounting requests fail closed rather than reusing an IFRS/IPSAS formula. Outputs include current/non-current liability presentation and a structured recognition/measurement disclosure schedule. Added cross-framework PostgreSQL-independent deterministic tests, including recognition rejection and the US GAAP discounting boundary.


### Procurement and public-sector receipt GL dimensions — 18 December 2026
Inventory movement posting now accepts and validates company-scoped fund-centre and grant dimensions alongside cost-centre and project attribution. The procurement goods-receipt workflow passes the originating PO's fund centre and grant through the inventory movement into both sides of the GRNI/inventory journal. Added PostgreSQL acceptance proving that a GRN journal is balanced and both lines retain the originating fund-centre dimension. Commitment creation, partial realisation, release, AP invoice linkage and immutable commitment-event sequencing were already implemented in the public-sector procurement lifecycle; this increment strengthens the receipt-to-GL dimensional bridge. The wider procurement reconciliation still requires exact-head acceptance across AP posting, settlement, reversal, FX and PO-change cases.


Manufacturing WIP attribution is also carried through a linked project's active grant: component issue, labour/overhead absorption and finished-goods receipt journals retain the project and grant dimensions. Project dates, cost-centre consistency and active grant ownership are revalidated at release/completion; invalid or inactive project-grant references block posting.


### Executable lease accounting treatment — 18 December 2026
Added a deterministic fixed-payment lessee lease treatment for IFRS, IFRS for SMEs, US GAAP and accrual IPSAS. It calculates commencement present value, initial right-of-use asset adjustments for direct costs, incentives and restoration obligations, subsequent monthly effective-interest liability roll-forward, straight-line ROU depreciation, and current/non-current lease-liability presentation. The SME and US GAAP treatment is limited to finance leases; short-term/low-value exemptions, operating leases under those frameworks, purchase-option exercise, and variable/index-linked payments fail closed. Cross-framework deterministic tests cover measurement, liability roll-forward, presentation splits and unsupported cases. This is a bounded executable treatment, not complete lease standard coverage or independent accounting validation; exact-head CI is required before acceptance.


### Payroll/project model-migration drift correction — 18 December 2026
Exact-head migration verification identified a stale EF Core snapshot: Departments.ProjectId and PayrollLines.ProjectId were present in the live model but absent from the snapshot, while AccrualSchedules.ProjectId remained in the snapshot after removal from the model. The snapshot no longer maps that legacy field, but its nullable database column is intentionally retained by the migration to preserve any historical values until a separate data audit authorises archival or removal. The existing unrecorded payroll-dimensions migration adds both project-attribution columns, indexes and restrictive project foreign keys. The EF model snapshot and migration-operation inventory are updated together. Clean-install, drift, rollback/reapply and full migration-history checks must pass on the new exact head before this correction is accepted.

### Public-sector appropriation, commitment, AP and GL reconciliation — 18 December 2026
Added a fund-centre reconciliation query and authenticated read endpoint. It independently checks commitment amount/realisation/outstanding balances against the append-only event ledger, matches each AP invoice realisation to its exact posted AP journal and source reference, verifies purchase-order/fund-centre dimensions, and reports posted GL expense actuals and available appropriation separately. PO-linked inventory/GRNI invoice value is deliberately not misreported as expense. PostgreSQL integration coverage exercises the complete PO → goods receipt → two AP invoices → commitment realisation/release → fund-centre reconciliation path. Exact-head backend and migration verification remains required before acceptance.

### Framework impairment measurement — 18 December 2026
Added explicit impairment measurement slices for IAS 36, IFRS for SMEs Section 27, US GAAP ASC 360 held-and-used assets, and IPSAS 21/26. IFRS/SME/IPSAS compare carrying amount with the higher of fair value less costs of disposal and value in use/service potential. US GAAP uses the undiscounted-cash-flow recoverability screen before measuring a failed test at fair value. Missing and negative valuation evidence fails closed. Reversals, CGU allocation, goodwill, revalued-asset OCI presentation and full impairment disclosure remain outside this slice; independent accounting review and exact-head CI are still required.


### Procurement commitment lifecycle reconciliation — 18 December 2026
Added an authenticated purchase-order lifecycle reconciliation endpoint. It ties PO header/line value to GRNs and inventory receipt journals; posted and reversed AP invoice journals to inventory invoice value; payment allocations to invoice outstanding balances; matched accrual schedules to their posted/reversal journals; and public-sector commitment records to append-only amount, realisation, release and outstanding-balance events. It fails closed on missing/reversed source journals without compensating movements, invoice/receipt overbilling, unreversed matched accruals, payment allocation differences, commitment ledger gaps, unreconciled releases and cross-dimension inconsistencies. PostgreSQL acceptance now exercises the complete PO → GRN → AP invoice → commitment realisation/release path and asserts the lifecycle reconciliation totals. Payment and accrual reversal scenarios remain separate acceptance extensions; the endpoint is an exception-reporting control and does not itself post reversals or alter source documents.


### Exact-head accounting bridge regression corrections — 18 December 2026
The failed backend run on head 6510e7a identified 11 failures. Corrective changes now include: payroll statutory reconciliation compares reconstructed payroll liabilities with full closing GL control-account balances so manual adjustments/reversals remain visible; impairment results return the asset's pre-test carrying amount as gross cost; the payroll dimensional test now uses an explicit tenant-owned active company; PO-linked inventory invoices are tested against their GRNI clearing line (rather than an expense line); project reversal acceptance verifies each reversed line preserves its own original dimensions; the historical tax migration fixture accounts for the later ProjectId schema addition; and framework coverage assertions match the service's explicit non-certification status. These corrections are committed on the PR branch. They are not accepted until a clean workflow completes on the exact final head. The prior 784/795 result remains failed and is not superseded by a pass.


### Exact-head follow-up — group note scope and procurement fixture — 18 December 2026
A subsequent backend run on `6fcec346` reduced the observed failures to two (793/795 passed): a procurement acceptance fixture supplied a random tenant id for a legacy company with no tenant assignment, and the group note test did not receive subsidiary share-capital translation rows. The procurement fixture now uses the same unscoped company context as its seed. The share-capital note query now bypasses the ambient tenant filter only within the controlled group cross-tenant disclosure path and retains explicit company-id, equity-account and posted-journal predicates. This preserves subsidiary historical-rate share-capital evidence without broadening the query to other entities. Both corrections are committed on PR #141; the workflow on exact head `825c6bf7d5b10a8ca20ee29d71a3c28996eadffc` is queued/pending, so neither correction is yet accepted. The previous 793/795 run is not a pass.

### Still-open implementation and acceptance scope
The branch does not yet close project payroll allocation from approved timesheets, project WIP source-to-finished-goods roll-forward and settlement, full PO/AP/accrual/payment reversal acceptance, complete public-sector appropriation-to-GL classification schedules, financial-instrument/ECL and tax/grant treatments, full framework presentation/disclosure matrices, or independent accounting validation. Existing revenue, lease, impairment, provision, inventory and PPE code is bounded executable treatment coverage, not a complete framework engine; it still requires topic-specific journal integration, negative-case acceptance and independent accounting review. No compliance certification or production release is claimed.


### Exact-head follow-up — controlled note scope and payroll allocation concurrency — 18 December 2026
Group note inventory reads now use an explicit company predicate inside a controlled cross-tenant disclosure scope, so subsidiary inventory/movement evidence is available to the group translation engine without removing legal-entity scoping. AP commitment realisation test setup now carries an authenticated actor. Project labour allocations from independently approved timesheets now take an employee/payroll-period transaction lock before calculating remaining allocable payroll cost; a concurrent PostgreSQL regression checks the over-allocation race and duplicate retry boundary. Exact-head workflow #50337928627 is pending on `8a8e0be69daabe95a1cbfa94f5bc7f6d932df799`; acceptance remains open until the workflow passes.


### 18 December 2026 — verification defect corrections (pending exact-head CI)
- Corrected group PPE note retrieval: the Notes-to-Financial-Statements PPE builder now reads categories, assets, revaluations and depreciation with explicit CompanyId predicates inside the already controlled group-note scope. This aligns the source PPE schedule with the source records used by the FX translation calculation. Authenticated API acceptance now requires the PPE carrying-value reconciliation exception to be absent and retains the expected EUR 110 functional / USD 165 presentation amount.
- Corrected AP commitment compensation ordering: ReverseCommitmentRealisationAsync now saves the reduced realised amount and reactivated status before inserting the append-only RealisationReversed event. Both operations remain in the same transaction; the database trigger can therefore validate the event against the persisted aggregate without weakening the trigger or ledger constraints.
- Previous exact-head run 50346151366 had 793/795 backend tests pass; the two failures were the PPE subsidiary-query-filter discrepancy and the commitment-trigger ordering defect. A new full run is required on the final documentation-inclusive commit. Do not merge until every required job passes on that exact SHA.


### 18 December 2026 — final acceptance assertion corrections
The first complete workflow after the group PPE and commitment-trigger ordering fixes passed frontend and migration/recovery jobs. Backend acceptance identified two stale test assumptions, not new production defects: initial group notes are now correctly fully translated once subsidiary PPE is included, and a long-lived EF test context retained pre-reversal tracked entities after the reversal committed in independent contexts. The API test now expects initial translation success while retaining the later negative missing-rate/unposted-source cases; the AP integration test clears the tracker before checking persisted invoice, journal and commitment state. Awaiting exact-head full CI.


### 18 December 2026 — authenticated maker-checker fixture correction (pending exact-head CI)
The preceding exact-head run passed frontend/browser and all migration/RLS/recovery checks; backend passed 794/795 tests. The sole remaining failure was an invalid authenticated API test fixture, not an issuance-service failure: its signed role name/permission subset did not match the stored role, and independent actor IDs had no active tenant-user records. The test now seeds each preparer, reviewer, approver and publisher as an active user, uses the exact persisted role name and role permission set for those identities, and gives read-only financial and group-reader checks dedicated role/user pairs. TenantMembershipValidator remains unchanged and fully enforced. Re-run the complete pipeline on the new exact head before merging.


### 18 December 2026 — final framework coverage assertion correction (pending exact-head CI)
The previous full run passed frontend/browser and all 36 migration/RLS/recovery checks, with 794/795 backend tests passing. The remaining failure was an outdated assertion string for the framework policy coverage response. The executable coverage service returns “Policy configured — executable accounting treatment not yet linked”; the test expected an older status label. The test now matches the service's current status while retaining assertions that framework coverage, policy configuration completeness, recognition/measurement, presentation and disclosure engines remain incomplete. This is a test expectation correction only; no engine-completeness flag was changed. Re-run all jobs on the final SHA before merge.


### 19 December 2026 — AP reversal procurement evidence gate (pending exact-head verification)
- [x] Add a pre-reversal check for certified procurement payment milestones linked to the AP invoice and purchase order.
- [x] Fail closed while append-only certification evidence remains in force; do not silently mutate or delete procurement events.
- [x] Add executable PostgreSQL regression coverage proving an uncertified invoice passes the reversal-certification guard and a certified invoice is rejected.
- [ ] Pass backend/PostgreSQL, migration, frontend and browser verification on the exact final PR #142 head.
- [ ] Independently assess whether a separate authorised certification-withdrawal workflow is required for the full procurement lifecycle; this PR does not implement that workflow.
Do not merge PR #142 until the executable regression and exact-head verification gates are satisfied.


### 19 December 2026 — exact-head reporting FX acceptance correction
The full #142 pipeline reached 794/795 backend tests; frontend/browser and migration/security/recovery jobs passed. The sole failure was an obsolete assertion in the inherited Reporting & BI authenticated API test: the group-note translator identifies an intra-group disclosure by its stable schedule, source currency and effective date, while the test expected the human-readable transaction description (the service intentionally uses the transaction ID as the translated record description). The assertion now selects the CHF intra-group transaction disclosure by schedule, CHF currency and 10 January 2026 effective date, while retaining the expected translated amount and CHF rate-source evidence checks. This changes the test selector only, not accounting calculations or tenant controls. Correction commit: 6ddc69709bb772e363a1dbf04fd83730ae5d2526. A new exact-head full pipeline is required; PR #142 remains unmerged until it passes.


### 19 December 2026 — full statement snapshot retrieval parity
- [x] Correct the retrieval endpoint to expose the persisted `issueStatus` alongside snapshot metadata, matching the create response contract without modifying sealed report content.
- [ ] Re-run backend/PostgreSQL, migration, frontend and browser workflows on the exact resulting PR #142 head.
- [ ] Merge PR #142 only after all exact-head acceptance checks pass.


### Framework accounting implementation increment — 19 December 2026

PR #141 now contains an advanced execution service for grant recognition/transfer expense, foreign-currency measurement and translation, hyperinflation, policy transitions, IFRS 18 comparative transition, framework statement-pack checks and IPSAS public-sector budget/disclosure controls. Employee-benefit treatments now cover defined contribution, short-term, defined benefit, other long-term and termination categories with actuarial evidence, current/non-current split, asset ceiling and OCI policy classification.

Grant execution is routed through the grant service, which resolves the award from the grant master, requires approved period budget account coverage, derives eligible posted grant expense activity, rejects actual-only expense accounts and requires a posted grant-tagged journal reference for cash movements. IAS 20, IFRS for SMEs Section 24 and US GAAP ASC 958-605 NFP recipient scope are separated; IPSAS 47 recipient and IPSAS 48 provider treatment codes cannot be interchanged.

Foreign-currency execution now covers monetary, non-monetary historical-cost, fair-value-date and foreign-operation cases, including CTA and qualifying net-investment OCI classification. Hyperinflation separates IAS 29/SME/IPSAS 10 general-price-index restatement from US GAAP ASC 830 reporting-currency remeasurement. IFRS 18 transition now validates comparative period sequence, approved categories, three distinct transition actors, total profit-or-loss preservation, MPM and required disclosure gates. Statement-pack completeness is driven by the approved policy's required statement/disclosure codes; IPSAS 24 budget schedules and public-sector service-performance evidence are explicitly checked.

**Acceptance boundary:** these are new deterministic engine/API slices and grant-source controls, not yet complete standard-by-standard engines or statutory compliance. Direct ledger generation of every framework statement and note, full actuarial valuation and settlement/curtailment handling, grant cash amount/repayment/reversal reconciliation, complete rate/index source governance, comparative hyperinflation restatement, full IFRS 18 transition notes, IPSAS handbook disclosure coverage, independent accounting review and exact-head CI remain release gates. Do not mark the framework workstream complete or merge PR #141 on the basis of these additions alone.


### 19 December 2026 — framework comparative and transfer controls

- [x] Require actual comparative statement-line schedules, period dates, source fingerprint, mapping approval, source reconciliation and matching current/comparative line coverage in framework statement packs.
- [x] Require dated comparative restatement items for IAS 29 / IPSAS 10; preserve monetary and current-cost items and index the applicable non-monetary, equity and income/expense items.
- [x] Add IPSAS 47 recipient present-obligation evidence and IPSAS 48 provider performance/present-obligation evidence, with opening balance, prior expense, current disbursement and closing prepayment/payable reconciliation.
- [x] Require evidenced discounting for termination benefits settled beyond 12 months and recognise multi-employer contractual deficit-funding obligations.
- [x] Support documented earliest-practicable-date application where retrospective accounting-policy/error correction is impracticable.
- [ ] Complete grant repayment/reversal journals and direct award/condition/cash/receivable-to-GL source reconciliation.
- [ ] Complete source-ledger comparative statement generation, full IFRS 18 transition note set, IPSAS handbook disclosure coverage, full actuarial source/valuation integration and independent accounting review.
- [ ] Pass all backend/PostgreSQL, migration/security/recovery, frontend and browser checks on the exact final PR #141 head.

These items are implementation increments. PR #141 remains open/unmerged until the remaining accounting and verification gates are satisfied.


### 19 December 2026 — actuarial and cash-basis acceptance

- [x] Calculate defined-benefit and other-long-term obligation present value from dated projected benefit cash flows and evidenced discount rates; reconcile the result to the actuarial obligation.
- [x] Require IFRS 18 main-business-activity judgements for investing/financing amounts reclassified to operating, with effective dates and independent approval.
- [x] Add a separate Cash Basis IPSAS statement-pack engine with current/comparative cash statement reconciliations, budget comparison, third-party payments, external assistance, controlled-entity inclusion/exclusion and restrictions/commitments disclosures.
- [x] Keep IPSAS cash-basis disclosure and presentation topics separate from accrual IPSAS coverage while retaining independent validation as a release gate.
- [ ] Complete direct actuarial data and assumption generation, benefit settlement/curtailment accounting, grant repayment and reversal journal posting, full ledger-derived comparative statements, all IFRS 18/IPSAS note requirements and independent accounting review.
- [ ] Pass exact-head backend/PostgreSQL, migration/security/recovery, frontend and browser verification before PR #141 can be considered for merge.


### 19 December 2026 — further framework calculation controls

- [x] Recalculate defined-benefit interest cost and plan-asset interest/expected return from opening balances and approved rates; reconcile projected benefit cash-flow present value to the actuarial obligation.
- [x] Add evidenced plan amendment, past-service cost, settlement and curtailment treatment to employee-benefit roll-forwards and period expense.
- [x] Implement framework-specific grant repayment treatment for IAS 20, ASC 958, IPSAS 47 and IPSAS 48; verify posted repayment bank journal and grant-tagged non-bank offset.
- [x] Add foreign-operation CTA owner/NCI allocation, partial-disposal reattribution and loss-of-control recycling, plus net-investment OCI evidence.
- [x] Separate IAS 29 opening net monetary position from dated period movements and reconcile historical-cost control amounts to restatement schedules.
- [x] Require independently approved IFRS 1 comparative adjustment lines and evidenced IFRS 18 transition disclosure schedules.
- [ ] Complete full source-ledger extraction and journal generation for all framework treatments, all standard-specific disclosure paragraphs, actuarial data production, statutory/local adoption validation and independent accounting review.
- [ ] Pass the exact final PR #141 backend/PostgreSQL, migration/security/recovery, frontend and browser verification pipeline.


### 19 December 2026 — US GAAP business-entity government grants
- [x] Register a separate ASC 832 business-entity treatment; retain ASC 958-605 for not-for-profit contributions.
- [x] Enforce ASC 832 effective date/early-adoption and transition-method evidence.
- [x] Implement asset/income grant recognition, asset deferred-income/cost-accumulation options, nonmonetary fair-value disclosure and repayment catch-up.
- [ ] Complete ASC 832 source-ledger posting, full annual disclosure reconciliation and independent technical review.
- [ ] Pass exact-head backend/PostgreSQL, migration/security/recovery, frontend and browser verification.


### 19 December 2026 — IFRS for SMEs third-edition transition
- [x] Separate the 2015-to-2025 edition transition from Section 35 first-time adoption.
- [x] Implement retrospective/prospective Section 23 transition election and in-progress contract disclosure controls.
- [x] Implement the November 2026 investment-entity-parent consolidation exception assessment and disclosures.
- [ ] Complete Appendix A relief coverage for every amended section and reconcile the full entity-specific transition matrix to posted opening and comparative balances.
- [ ] Complete statutory/local adoption applicability review and independent technical review.
- [ ] Pass exact-head backend/PostgreSQL, frontend and browser acceptance.


## Framework accounting engines and statutory/project/grant/public-sector reconciliation — 19 December 2026

**Scope requested for PR #141:** executable framework-specific recognition, measurement, presentation and disclosure; PAYE/NSSA, project, grant and public-sector subledger-to-GL reconciliation; readiness status backed by actual test evidence.

### Evidence from the observed exact workflow
- GitHub Actions workflow run [#50447633250](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50447633250) ran against PR merge commit `53610b9332d0cefa020e581ae93e6ac1d78eca6b` (source commit `5310a18fd937cdf175e4c7d066c5d5d2fde088aa` merged with base `48a4a4c2a64b93ce9ddd9a52e2015114a2c30f46`).
- Frontend job passed: typecheck, unit tests, production build, dependency audits and Playwright browser workflow.
- Backend build failed before tests ran. Compiler diagnostics:
  - `FrameworkAccountingAdvancedEngine.cs(1270,16)`: `AccountingPolicyTransitionInput.AccountingPoliciesDisclosureComplete` missing from the input contract at the tested merge commit.
  - `FrameworkAccountingTreatmentEngine.cs` lines 917, 919, 923 and 945: undefined `date` identifier in the defined-benefit calculation scope.
- Migration job failed at model/migration drift check; clean install, migration SQL, rollback/reapply and subsequent hardening checks were skipped because the backend build prerequisite failed.
- **Result: backend/PostgreSQL acceptance not run; migration lifecycle not verified. No green exact-head claim.** The workflow is evidence of failures, not a pass.

### Existing executable coverage observed in source
- PAYE, combined employee/employer NSSA and AIDS Levy bridge exists in `ReconciliationService` under `PayrollStatutory`. It reconstructs statutory amounts from posted payroll lines, requires same-company posted Payroll journals, checks one-to-one narrative matches, liability-account classification, currency/rate/base amount consistency, and compares against full closing GL control-account balances. Draft/unposted runs block reconciliation.
- VAT/WHT tax component-to-GL bridge exists and deliberately leaves unlinked/manual control-account movements visible as differences.
- Project, grant and public-sector areas are **not** present in the reconciliation service's supported area list/switch at this checkpoint. Their implementation must not be inferred from project/grant/public-sector entities, reports or posting services.
- The employee-benefit treatment includes actuarial obligation and plan-asset roll-forwards, dated movement weighting, current/non-current split, asset-ceiling evidence, and framework-specific cost/remeasurement branches. This source inspection is not test evidence and does not establish complete IAS 19 / ASC 715 / IPSAS 39 coverage.
- The framework policy catalogue and advanced treatment engine contain selected topic implementations. Policy publication/configuration is not equivalent to complete executable framework recognition, measurement, presentation and disclosure.

### Completion status — do not mark complete
| Workstream | Current evidence status | Remaining acceptance required |
|---|---|---|
| Framework recognition/measurement | Partial executable topics; current observed backend build failed | Compile and run framework-specific positive/negative PostgreSQL tests; validate topic-by-topic against approved policies |
| Framework presentation/disclosure | Partial schedules and matrices; no independent validation | Required disclosures, classifications, comparative treatment, policy elections and omissions/exception reporting per framework |
| PAYE/NSSA | Implementation present; latest observed backend tests skipped | Exact-head PostgreSQL tie-out, multiple liability accounts, reversals, manual adjustments, period boundaries, missing/duplicate journal lines, tenant and permission negatives |
| Projects | No dedicated project-to-GL area in reconciliation service | Project cost/revenue/WIP source totals, payroll timesheet allocations, procurement attribution, settlement/reversal and GL tie-out |
| Grants | Grant budget reporting exists; no complete grant subledger-to-GL area | Grant receipts/deferred income/conditions/releases, eligible expenditure, indirect costs, restrictions, FX, cost-centre and fund balances tied to GL |
| Public sector | Public-sector accounting services exist; no complete public-sector bridge area | Appropriation, allotment, commitments, receipts, expenditure, accruals, reversals, releases and GL control totals |
| Readiness tracker | This entry records observed run evidence and source boundaries | Replace pending/failed status only with a passing workflow on the final PR head and retain the run URL/commit SHA |

**Next engineering gate:** reconcile the current PR head with the observed merge-build defects, run a clean backend build, then implement the missing project/grant/public-sector reconciliation bridges with company/tenant-scoped posted-source eligibility and blocking exceptions. Add authenticated PostgreSQL positive and negative tests for each bridge and PAYE/NSSA. Re-run the full migration drift/clean install/rollback, backend, frontend and Playwright pipeline on the final exact head. No framework compliance certification, statutory filing certification, merge or production release is claimed by this entry.


## Executable framework treatments and operational subledger bridges — 19 December 2026

**Implementation added to PR #141 (not yet acceptance-verified):**

### Framework recognition, measurement, presentation and disclosure
- Added executable intangible-asset treatment codes for IFRS / IAS 38, IFRS for SMEs 2025 / Section 18, US GAAP / ASC 350 and IPSAS 31.
- Intangible recognition now distinguishes acquired assets, internally generated research, development, internal-use software and software-to-be-sold. Research is expensed; IFRS and IPSAS development capitalization requires the evidenced development criteria; IFRS for SMEs Section 18 does not capitalize internally generated development; US GAAP software capitalization is gated by technological feasibility or the application-development stage.
- Intangible measurement supports finite-life straight-line amortisation, impairment, residual-value evidence, and indefinite-life assets only with an evidenced annual impairment assessment. Presentation and a source-linked disclosure schedule are returned with policy edition/version references.
- Added investment-property treatment codes for IAS 40, IFRS for SMEs Section 16, ASC 970 and IPSAS 16. IFRS / SME / IPSAS support evidenced fair-value or cost-model measurement; US GAAP is deliberately restricted to qualifying real-estate entities using the cost/depreciation model and rejects an IFRS-style fair-value election.
- Added borrowing-cost treatment codes for IAS 23, IFRS for SMEs Section 25, ASC 835-20 and IPSAS 5. Qualifying-asset capitalisation is limited to directly attributable borrowing costs during active preparation, nets evidenced temporary investment income from specific borrowing costs, computes general borrowing costs using weighted-average accumulated expenditures and a validated rate, and suspends/ceases capitalisation when required. IFRS for SMEs expenses borrowing costs as incurred.
- The executable engines fail closed on cross-framework treatment-code mismatches, absent source evidence, invalid useful lives, unsupported amortisation methods, missing fair-value support, ineligible US GAAP investment-property classification and invalid borrowing-cost rates/offsets.
- Existing engine tests already covered inventory, revenue, leases, impairment, provisions, employee benefits, PPE, grants/transfers, FX/hyperinflation, policy transition and framework-specific statement-pack disclosures. New theory coverage adds four-framework positive/negative tests for acquired intangibles, research expensing, development gates, investment-property measurement and borrowing-cost treatment. These are test additions, not passing test results.

### Project, grant and public-sector subledger-to-GL bridges
- Added `Project`, `Grant` and `PublicSector` to the reconciliation service's supported areas and the reconciliation workspace.
- Project reconciliation compares project-dimension-tagged posted/reversed journal movements with complete same-company GL balances on affected accounts, so untagged/manual movements remain visible as differences. Draft project activity, invalid project references and approved timesheets without exactly one posted labour-allocation journal carrying the matching project dimension block sign-off. Work orders are passed through the existing manufacturing WIP roll-forward service; missing/unreconciled material, labour, overhead and finished-goods WIP blocks project reconciliation.
- Grant reconciliation compares grant-tagged posted/reversed receipt, receivable, expenditure, recovery and reversal movements against full GL balances for grant-budget and tagged accounts. Unposted grant activity, foreign/missing grant dimensions, and configured grant-budget accounts with no posted source activity block sign-off. The bridge retains grant restrictions and recognition controls in the existing GrantService rather than treating budget configuration as accounting recognition.
- Public-sector reconciliation compares fund-centre-tagged posted/reversed actuals against full GL balances on approved budget accounts. Procurement commitments are checked against the append-only commitment ledger, current outstanding and realised balances, company-owned PO/fund-centre links, and AP invoices linked to exact posted AP journals. Each AP realisation requires one matching ledger event; reversed invoices require the original Reversed journal, posted compensating journal with preserved fund-centre dimensions, and one equal-and-opposite `RealisationReversed` event. Encumbrances remain separate from GAAP GL liabilities.
- Existing PAYE/NSSA/AIDS Levy reconciliation remains in place, with one-to-one posted Payroll journal matching, liability-account classification, currency/FX/base-value checks, and full closing control-account balances. VAT/WHT retains exact invoice-component-to-posted-journal matching.
- Added PostgreSQL integration acceptance for Project/Grant/PublicSector: a tagged 100 debit and tagged 20 reversal reconcile to 80 source movement; a 10 untagged manual GL adjustment remains visible, producing 90 GL balance and a 10 difference; draft dimension-tagged entries block sign-off; a separate tenant/company's tagged 900 transaction is excluded. Added browser assertions that all three new areas are visible.
- The new tests have been committed, but no PostgreSQL, backend, browser or migration pass is claimed until the final exact-head workflow completes.

### Exact-head verification status
- Source/test/documentation head for this batch: `b545d2e5abad2650dd7e961013379839938aceec` (the tracker update itself will advance the head).
- Earlier workflow runs were cancelled when newer commits superseded them. Cancellation is not a test pass. The final exact-head workflow must complete backend build + unit/PostgreSQL integration, frontend typecheck/unit/build/browser acceptance, migration drift/clean install/rollback/hardening and recovery jobs before any status can be upgraded.
- No schema migration was introduced by these engine and reconciliation additions.
- Remaining beyond this batch: complete executable framework coverage for financial instruments/expected credit losses, business combinations, associates/joint ventures, agriculture/biological assets, insurance and other specialised topics; complete framework-specific note disclosure checklists against current authoritative editions; deeper project/procurement/payroll/WIP source-to-ledger acceptance across partial receipts, accruals, settlement and reversals; public-sector appropriation/commitment/release/actual lifecycle scenarios; and independent accounting validation. Engine/catalogue additions do not establish framework compliance certification or statutory sign-off.


## Reporting & BI continuation — 19 December 2026

- Project reconciliation now preserves missing/invalid WIP configuration and per-work-order validation failures as explicit blocking exceptions rather than losing the reconciliation result to a validation exception. Cancellation is not swallowed.
- Added PostgreSQL negative acceptance for missing company WIP configuration in the project labour bridge.
- Exact-head CI is running for the latest commit. Backend/PostgreSQL, migration lifecycle/hardening and frontend/browser results must all complete successfully before this increment is accepted.


## Reporting and BI verification — 19 December 2026

Exact source head `210894d41e9fcc0a56e120b123643b53a230a243` passed [workflow 50464336417](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50464336417): backend build and all 948 unit/PostgreSQL integration tests passed (0 failed, 0 skipped); frontend typecheck, tests, build and browser acceptance passed; migration drift, clean install, production SQL, rollback/reapply, runtime-role/RLS and recovery verification passed. This documentation commit advances the branch and requires its own exact-head verification before merge.

- Project labour reconciliation requires the exact original posted payroll-allocation journal, immutable allocation audit evidence, matching payroll period, employee, currency and balanced payroll source. Missing WIP configuration and work-order validation failures are recorded as blocking reconciliation exceptions.
- Grant recovery reversals are validated against the exact original journal rather than the original posting direction. PostgreSQL acceptance covers the exact recovery reversal and missing reversal evidence.
- Commitment-ledger sequence gaps and orphan AP realisation evidence are rejected. Framework acceptance covers statement control totals, comparative mapping, IFRS 18 expense analysis, IPSAS external assistance and SME transition elections.
- Passing automated acceptance does not constitute independent accounting certification. Remaining specialised framework coverage, authoritative disclosure review and source-to-ledger lifecycle scenarios remain tracked separately. No merge or production deployment is implied.


## Reporting & BI continuation — management analytics controls (19 December 2026)

Management performance reporting now preserves every calendar month in the selected period, including zero-activity months; reports net margin and comparative percentage movement; and excludes year-end transfers. Journal and GL-account company scope is enforced in performance and dimension drill-down queries. Dimension analytics also rejects authenticated-company mismatches. PostgreSQL tests cover the new positive and negative cases, and the reporting UI surfaces the new KPIs. Exact-head CI remains the acceptance gate. The wider Reporting & BI workstream remains partial: framework disclosure completeness, full source-to-ledger lifecycle reconciliation, consolidated-note/presentation coverage, broader budget/forecast integration, and independent accounting and release evidence remain outstanding.


## Reporting & BI management scenario isolation — 19 December 2026

- Enforced authenticated legal-company scope inside `ManagementScenarioAnalysisService`, rather than relying only on controller-supplied company context.
- Added PostgreSQL negative acceptance for requesting a different legal company in the same tenant.
- Verification remains pending on the exact current PR #141 head. Do not mark this increment accepted until backend/PostgreSQL and the complete applicable pipeline pass.


## Grant periodised budget/actual reconciliation — 19 December 2026

- Excluded year-end transfer journals from the selected-period grant actual calculation.
- Added a PostgreSQL regression with an in-period, grant-tagged year-end transfer to prove it does not inflate grant programme expenditure.
- Awaiting exact-head backend/PostgreSQL and full applicable pipeline verification.


## Tax subledger reversal as-of treatment — 19 December 2026

- Corrected tax bridge component eligibility to apply posted invoice reversals by their effective journal date, not merely by the source journal's current `Reversed` status.
- Added PostgreSQL acceptance for a VAT-bearing AR invoice reversal, zero net tax subledger/GL balance at the reversal date, and preservation of the pre-reversal as-of balance.
- Pending exact-head CI verification.


## Reporting & BI multi-workstream increment — 19 December 2026

- Framework disclosures: explicit framework-specific group checklist schedules added for IFRS, IFRS for SMEs, US GAAP and accrual IPSAS; cross-framework treatment-code and not-yet-effective policy negative tests added. Applicability still requires the legal entity's approved framework profile and materiality assessment.
- Payroll bridge: exact original/reversal journal matching added, with reversal-date-aware as-of statutory liability reconstruction and PostgreSQL acceptance for pre/post reversal periods.
- Management analytics: integrated dashboard API added for comparative ledger performance, operational KPIs, data coverage, scenario analysis, optional approved public-sector budget and dimension drill-through.
- Project/WIP, grant and public-sector bridges already contain source-link, exact payroll allocation, WIP exception, grant reversal and commitment-ledger sequence controls; these remain subject to exact-head regression verification.
- Consolidation retains translation and intercompany elimination exception controls; group qualitative disclosure completeness now surfaces framework-specific applicability rather than hiding it under generic notes.
- Final acceptance remains pending: exact-head CI, migration drift/clean install/hardening, browser acceptance, tenant/permission isolation, recovery evidence and independent accounting review.
## Reporting & BI cross-workstream remediation — 19 December 2026

PR #141 received a combined source-evidence and acceptance remediation batch:

- AP VAT/WHT period fixture now carries the exact posted AP journal reference and balanced journal lines.
- Tax orphan-component acceptance now verifies the database rejects a source component that does not reference a same-company posted invoice journal.
- Payroll statutory tests now seed and validate the frozen payroll-run population, period/currency, statutory totals, YTD totals and separate ZIMRA/NSSA submission/acknowledgement evidence; zero-liability filing is included.
- Project GL comparison fixture now represents a completed project with a defined end date.
- Public-sector dimensional actuals validate company-owned dimensions, exclude incomplete cost-centre allocation from comparable lines and resolve fiscal-year settings explicitly. IPSAS 24 missing-dimension messages are explicit.

Historical workflow #50479984443 on head 7ef81befa61eccaa6848375d524552b811def8c2 passed frontend and migration jobs but failed backend with 956/963 tests. All seven reported failure areas have been addressed in later branch commits; that historical run does not verify those corrections. The Reporting & BI branch has been added to the workflow push trigger. Exact-head workflow verification is still pending; no release status is upgraded by these code changes alone.


## Reporting & BI continuation — 19 December 2026

- Group consolidation: posted revenue/expense journal lines mapped to cost centres without a valid same-company operating segment now create an explicit note-translation exception rather than being omitted. A balanced-journal PostgreSQL regression was added.
- Management analytics: the three-month monthly-actuals series now includes zero-activity months, preserving continuity for trend analysis. PostgreSQL acceptance checks the zero month and scenario outputs.
- The final current-head workflow is queued. These changes remain pending exact-head backend/PostgreSQL, migration/hardening and frontend/browser verification; no readiness status is upgraded until all jobs pass.


### Reporting & BI — group note aggregation (19 December 2026)
- Implemented a presentation-level aggregation of translated group note amounts by schedule and disclosure caption, retaining company-level translated evidence and exposing contributing-entity count.
- Added PostgreSQL assertions for group PPE movement totals and retained source detail.
- Pending exact-head CI; not accepted until backend/PostgreSQL, migrations/hardening, frontend and browser checks pass on the final PR #141 head.


### Reporting & BI engineering continuation — 19 December 2026
- Source-to-ledger: added exact original project labour allocation reversal lifecycle validation and PostgreSQL acceptance. Exact reversals are accepted only when the complete journal is reversed line-for-line; partial, duplicate or mismatched reversals remain blocking.
- Consolidation: added group presentation totals for translated note schedules/captions without discarding entity-level source/rate evidence; added PPE note assertions.
- Management analytics: added posted-GL actual account breakdown with journal/line counts and assertions that the breakdown ties to scenario baseline totals and excludes balance-sheet accounts.
- All new tests await a fresh exact-head PR #141 workflow. Do not mark these increments complete or mergeable until backend/PostgreSQL, migrations/hardening, frontend and browser jobs pass.


### Reporting & BI — additional source and analytics controls (19 December 2026)
- Payroll statutory source reversals now require exact line-by-line reversal matching; a balanced but currency-mismatched reversal is a negative PostgreSQL acceptance case.
- Project labour source reversals now have a negative PostgreSQL acceptance case for changed source currency.
- Management analytics now exposes monthly account-level actuals and acceptance ties each month to the monthly revenue/expense series while excluding non-P&L accounts.
- Exact-head verification for these new changes is pending. Source bridges, consolidation, analytics and final release evidence remain active.


### Reporting & BI cross-entity acceptance — 19 December 2026
- Consolidated PPE additions now test cross-entity aggregation by disclosure caption, including total and contributing entity count while retaining source-level translated movements.
- Added negative exact-reversal acceptance for project labour and payroll statutory bridges; added monthly account drilldown reconciliation in management analytics.
- Exact-head CI is pending. Do not close the workstream or merge until all backend/PostgreSQL, migration/hardening, frontend and browser checks pass.


### Management analytics source traceability — 19 December 2026
- Added distinct source journal IDs to aggregate and monthly account actuals, preserving drill-through provenance alongside amount, journal count and line count.
- Acceptance asserts source IDs are non-empty, distinct and consistent with journal counts.
- Await exact-head backend/PostgreSQL, migration/hardening, frontend and browser verification. This does not close approved-budget/forecast integration or the remaining subledger bridges.


### AP/AR effective reversal-date bridge — implementation; exact-head verification pending — 19 December 2026
- Reconciliation now evaluates invoice and settlement reversal eligibility using the compensating journal's effective date, preserving pre-reversal historical balances and restoring outstanding balances after reversal.
- Added PostgreSQL acceptance for AP payments and AR receipts with reversals after the earlier as-of date, asserting both periods tie to GL.
- Keep AP/AR bridge partial until exact-head tests pass and remaining credit-note, FX and allocation-evidence scenarios are accepted.


### AP/AR lifecycle timing and management drill-through provenance — implementation; verification pending — 19 December 2026
- Added AP/AR as-of acceptance for both source-invoice reversals and settlement reversals, validating pre- and post-effective-date subledger-to-GL balances.
- Added exact source journal IDs to each monthly dimensional drill-down aggregate and assertions for segment/project drill-through.
- Management account actuals also carry source journal IDs at aggregate and monthly levels. All of these additions remain unaccepted until exact-head backend/PostgreSQL, migration/hardening, frontend and browser jobs complete successfully.


### Consolidated intercompany note provenance — implementation; verification pending — 19 December 2026
- Group note disclosures now include source/mirror journal IDs and expected-company evidence statuses. Invalid or missing journal links become blocking note exceptions.
- Added PostgreSQL acceptance for a matched source/mirror transaction. Await exact-head backend/PostgreSQL, migration/hardening and frontend/browser verification.


### Unified management dashboard budget scopes — implementation; positive data acceptance pending — 19 December 2026
- Removed the artificial one-scope-only restriction. Public-sector, grant and project approved budgets can be requested together but remain independent report objects and are never summed across unlike scopes.
- Added authenticated API validation coverage proving multiple selectors are accepted; the current fixture deliberately exercises invalid IDs and confirms service-level conflict rather than request rejection. Add a positive multi-scope fixture with valid approved budgets before marking this complete.

### Reporting engineering continuation — 19 December 2026
- AP/AR reconciliation now applies effective reversal dates to invoice, settlement and AR credit-note populations; added PostgreSQL before/after settlement reversal acceptance. The fixture was corrected after a test failure caused by querying unsaved seed entities.
- Group segment note extraction now surfaces unassigned and cross-company cost-centre lines as exceptions instead of silently dropping them.
- Management actuals now expose journal-source amounts and counts at account and monthly levels, with reconciliation assertions against the account totals.
- Exact-head verification remains required. Previous backend run failed one new fixture test (986 passed); frontend and migration jobs passed on that earlier head. No merge or deployment authorized by this evidence. Framework disclosure completeness, remaining bridge evidence, consolidated policy and approved-budget integration remain open.


### Exact-head verification — 19 December 2026
- Head `5625bafeb84ccc16aa797d034c5d6466c7cbd9c5`: push run [#50529893611](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50529893611) completed successfully for backend/PostgreSQL, frontend and migrations/hardening. Backend: 989 passed, 0 failed, 0 skipped.
- PR run [#50529897461](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50529897461): frontend and migrations passed; backend was still running at the time of this observation.
- This verifies the specified commit only. This documentation update creates a new head requiring fresh exact-head verification. Remaining framework-specific accounting acceptance, source-to-ledger exceptions, budget/scenario dimensional integration and production gates remain open. No merge or deployment claimed.

### Group accounting-policy consistency and disclosure evidence — implementation added; exact-head verification pending — 19 December 2026
- Added group-level effective-policy comparison across a root company and its active subsidiaries for a selected framework, jurisdiction and reporting date.
- Missing policies and semantic differences across recognition, measurement, presentation, disclosure templates, standard editions, local overrides and executable treatment parameters are surfaced per topic.
- Added authenticated group reporting endpoint requiring `group.consolidation.read`; PostgreSQL service and API tests cover divergent and missing subsidiary policies plus denial without group permission.
- Disclosure evidence now rejects empty, null and blank schedules rather than accepting any non-empty JSON object.
- Still open: cross-jurisdiction group policy evaluation, explicit approval and rationale workflow for accepted policy differences, complete framework disclosure treatment, independent accounting validation, and exact-head CI.

### Framework disclosure field contracts and group policy workspace — implementation added; exact-head verification pending — 19 December 2026
- Statement-pack policy templates can declare required schedule fields by disclosure code. The engine validates the field map and rejects missing, blank, null or empty required schedule values; positive and negative acceptance was added.
- Group policy consistency is exposed in the Group workspace, using the authenticated API to compare parent/subsidiary effective policies. Missing policies and semantic divergence remain explicit.
- Browser acceptance covers the policy workspace; API acceptance covers group permission denial and missing subsidiary policy configuration.
- Still open: cross-jurisdiction group policy comparison, governed approval of accepted group policy differences, complete topic-specific disclosure derivation from source systems, all framework-specific schedules, independent accounting review and exact-head CI.


### Group statement-pack framework-policy integration and broader acceptance — implementation added; exact-head CI pending — 20 December 2026
- Group statement-pack GET, seal, PDF and XLSX paths now accept framework/jurisdiction context and embed the effective policy-consistency report across the root and subsidiaries. Missing/divergent policy configuration remains a pack completion limitation. The Group workspace passes available context and displays topic-level attention status.
- Framework statement/disclosure template code arrays now fail closed for empty, blank or non-string entries. Added positive/negative unit acceptance.
- Corrected the consolidated comparative net-profit movement fixture to use signed current-minus-comparative movement. Expanded management scenario PostgreSQL fixture to verify draft, year-end, out-of-period and cross-company journals are excluded.
- Tax reconciliation credit-note VAT lifecycle acceptance covers exact source journals, manual-offset exceptions, exact reversal evidence and historical as-of behavior.
- Exact-head backend/PostgreSQL, frontend/browser and migration/hardening CI is pending. Remaining: cross-jurisdiction policy harmonisation and exception approval, source-derived framework disclosure schedules, approved-budget-integrated dimensional scenario projections, and independent accounting review.


### Reporting & BI follow-on engineering — 20 December 2026
- Framework disclosure template validation now rejects non-string field definitions and duplicate required statement/disclosure codes as explicit acceptance exceptions; malformed JSON structures no longer escape as runtime parsing errors.
- Group disclosure applicability is filtered by the selected framework (IFRS, IFRS for SMEs, US GAAP, IPSAS accrual or IPSAS cash basis), while generic entity/group disclosures remain. PostgreSQL API acceptance now exercises the framework-specific sets across all four framework families and both IPSAS bases.
- Verification remains pending for the latest branch head. These additions do not close framework source-derived disclosure schedules, cross-jurisdiction accounting-policy governance, source-to-ledger lifecycle acceptance, or approved-budget-constrained scenario planning.

### Cross-jurisdiction group policy governance and source-derived framework disclosure — implementation added; exact-head CI pending — 20 December 2026
- Group policy comparison now reads each legal entity's verified jurisdiction/framework profile. Non-applicable framework topics no longer appear as missing policies, but they are not counted as cross-framework alignment. Shared topics across frameworks are marked non-equivalent pending group-accountant assessment; framework-exclusive topics are separately identified.
- PostgreSQL acceptance covers a Zimbabwe IFRS parent and US GAAP subsidiary, with both a shared revenue policy and an IFRS-only transition requirement. Authenticated group-pack acceptance checks the framework-specific entity disclosure set and explicit policy comparison boundary.
- Financial-instrument risk disclosure evidence now reports the actual number of AR/AP ageing rows while explicitly refusing to treat ageing as ECL, classification, maturity or market-risk completeness. Lease, income-tax and actuarial benefit disclosures identify their missing source schedules; focused regression tests were added.
- Existing consolidation acceptance covers FX translation, reciprocal eliminations, duplicate journal ownership, unmatched/unlinked/orphan activity, cross-currency differences, reporting-window validation, NCI, CTA, equity and authenticated group statement-pack controls. Exceptions remain visible and block completion.
- Exact-head run `50554006989` is pending on `23ede17380905a25158913c8de89f41c432d8f83`. Backend/PostgreSQL, migrations/hardening, frontend and browser results must all pass before these additions are marked verified.
- Still open: maker-checker approval of accepted policy differences and remediation evidence; full source schedules and executable recognition/measurement/disclosure for leases, tax, actuarial benefits, ECL, fair value and other applicable topics; consolidated-note translation/aggregation and independent review; external statutory framework validation. No compliance certification or release claim is made.

### Final review corrections before exact-head acceptance — 20 December 2026
- Removed a duplicate US GAAP revenue/lease disclosure switch label found during source review; ASC 606/842 now uses its own explicit evidence status.
- Added authenticated API assertions that cross-framework shared topics remain incomplete when entity policies are missing, cannot be reported consistent, and expose the non-equivalence comparison basis.
- Added focused tests for actual AR/AP ageing row counts and explicit absence of linked lease, tax and actuarial schedules. These tests verify evidence boundaries, not statutory completeness.
- The previous exact-head run references were superseded by subsequent test and source corrections. Final backend/PostgreSQL, migration/hardening, frontend and browser verification must run against the documentation-inclusive PR head; no pass is claimed before completion.

### Verified jurisdiction-profile enforcement — implementation added; exact-head CI pending — 20 December 2026
- Group policy governance and entity disclosure applicability now use only verified tenant-jurisdiction profiles. An unverified profile or conflicting multiple-primary profiles no longer selects an arbitrary country/framework or silently inherits the parent's context.
- Legacy parent-context fallback is retained only for groups with no jurisdiction-profile rows at all. Once profiles exist, any unverified, ambiguous or missing company profile is a blocking configuration gap in both policy comparison and framework-specific disclosure applicability.
- PostgreSQL acceptance now covers an unverified subsidiary profile and a second subsidiary with conflicting verified primary profiles; both must remain unresolved and block group policy configuration completeness.
- The latest code/test additions supersede earlier pending-run references. Exact-head backend/PostgreSQL, migration/hardening, frontend and browser CI remains required before these controls are marked verified.

## Group policy approval, source schedules and consolidation review — 20 December 2026

- Added persisted group policy-difference cases with a maker-checker/remediation lifecycle: Draft, Reviewed, RemediationRequired, resubmission by the assigned remediation owner, independent re-review and approval. Resolution is blocked until the underlying effective entity policies are genuinely consistent; an approved difference remains visible and is never relabelled as equivalent.
- Difference cases can only be opened for complete, comparable policy topics. Missing entity profiles and missing policies must be corrected first. Framework-exclusive topics remain explicitly not applicable to other frameworks and do not create artificial difference cases.
- Group policy reports now include approved difference cases and ungoverned comparable topics. Technical group-pack readiness can proceed where every comparable difference has an approved assessment; policy configuration gaps and ungoverned differences still block the pack. The hash-chained Prepared/Reviewed/Approved/Published issuance lifecycle remains a separate independent review and approval gate.
- Added executable source schedule calculations for probability-weighted IFRS 9 ECL provision matrices, lease-liability and right-of-use roll-forwards/maturity buckets, current/deferred tax and payable reconciliation by tax jurisdiction, defined-benefit obligation/plan-asset roll-forwards with actuary-certified sensitivities, and fair-value hierarchy/Level 3 roll-forwards.
- IFRS 9 ECL is now linked to actual posted AR subledger ageing and an effective published IFRS policy with approved scenario parameters. Draft/cancelled invoices are excluded from both AR and AP ageing. Group notes translate the ECL allowance at the reporting-date closing rate, retain the entity calculation and rate evidence, and aggregate it separately in presentation currency.
- Source register boundary remains explicit: no controlled lease-contract/payment register, current/deferred tax-return and temporary-difference register, certified actuarial valuation/plan-asset register, or instrument-level fair-value valuation register is currently linked to the notes source model. The calculation engines do not invent source evidence and these framework disclosures remain incomplete until the registers and reconciliations are connected.
- IFRS 9 ECL is not reused for IFRS for SMEs, US GAAP or IPSAS. Each entity must use its own approved credit-loss model. Framework policy coverage still reports independent accounting validation as incomplete until a separate qualified review is evidenced.

**Verification:** code/test head `fb79b943c556e6f70d91f3c0cc61ed28d6e33218`; push run `50555639955` is queued. Exact documentation-inclusive PR head and all backend/PostgreSQL, migration/hardening, frontend and browser results must be checked before acceptance. No framework compliance certification, merge or deployment is claimed.

## Controlled schedule ledger reconciliation — 20 December 2026

- Controlled source registers now carry explicit closing-balance account mappings. Group-note execution checks same-company account ownership and reconciles each schedule caption against posted GL balances through the reporting date before accepting evidence. Missing, overlapping, unmatched or mismatched mappings block acceptance.
- Added unit coverage for debit/credit balances, mismatches, missing and overlapping mappings. These changes require exact-head CI and PostgreSQL integration acceptance; no successful run is claimed.
- Remaining: prove ledger mappings against live PostgreSQL and tenant isolation, validate movement and elimination treatment, complete framework-specific disclosure acceptance and independent accounting review. Existing registers without mappings require reapproval before group acceptance.

- Follow-up hardening: register creation now rejects a controlled schedule unless every computed closing caption has an explicit, non-overlapping ledger-account mapping. Current-tax payable closing is exposed by the tax engine and included in the group disclosure/ledger reconciliation; deferred-tax asset/liability captions remain separately mapped by jurisdiction and authority.
- Acceptance fixtures for lease and credit-loss registers now provide explicit mappings. Exact-head CI and PostgreSQL verification remain outstanding; previously stored registers without mappings must be amended and independently reapproved.

### Group controlled-source schedule dispatch correction — 20 December 2026
- Corrected group-note execution to resolve the schedule basis by the persisted register kind (ECL, lease, income tax, employee benefits or fair value). Previously the group executor attempted to deserialize every register as ECL, which caused non-ECL registers to fail before ledger reconciliation and translation.
- Extracted a single typed resolver and added regression coverage for all five register kinds plus rejection of unsupported kinds.
- This closes the dispatch defect only. Exact-head backend/PostgreSQL, migration/hardening, frontend and browser verification remains required; source-register evidence, ledger mappings, FX and accounting validation are still separate acceptance gates.

### Fair-value hierarchy asset/liability ledger separation — 20 December 2026
- Fair-value measurements now classify liability positions separately from assets while preserving total Level 1/2/3 disclosure amounts.
- Controlled-register creation and group-note reconciliation now require six explicit closing mappings (assets and liabilities at each hierarchy level), with asset debit-normal and liability credit-normal reconciliation handled independently.
- Added schedule-engine and ledger-reconciliation regression cases containing both an asset and a liability in the same hierarchy level. Exact-head CI and PostgreSQL acceptance remain pending; the source valuation register, independent valuation review and framework-specific note approval remain release gates.

### Group schedule movement-to-ledger and dated FX controls — 20 December 2026
- Controlled lease, tax, actuarial-benefit and fair-value payloads now expose their non-zero opening balances and period movements as explicit schedule lines.
- Register creation requires a one-to-one movement evidence record (amount, source reference and effective date) and a one-to-one GL mapping (company account IDs, normal balance and sign), with exact journal-line IDs for period movements and cumulative company-account balances for opening positions for every non-zero movement.
- Group-note execution checks that movement mappings reference accounts owned by the same legal company, then reconciles opening balances to the pre-period posted/reversed ledger and movements to posted/reversed ledger activity within the reporting period.
- Group translation applies an evidenced opening rate to opening balances and an evidenced transaction-date rate to each period movement. Missing rates, source references, mappings or GL matches block group-note completeness.
- Added regression coverage for schedule movement extraction, FX evidence completeness, ledger mapping completeness, framework disclosure evidence and budget/forecast dimensional coverage. These tests have not yet been run on the exact PR head; PostgreSQL/browser execution and consolidation-level schedule elimination remain separate acceptance gates.
### Cross-workstream accounting and consolidation hardening — 20 December 2026
- Lease schedule mechanics now include the right-of-use asset foreign-currency movement, with a separately dated source-evidence item and exact posted journal-line mapping in group translation/reconciliation. This complements the existing liability FX movement; neither side is inferred from the other.
- Fair-value Level 3 assets and liabilities now require separate roll-forwards when both populations exist. The engine blocks hierarchy completeness where Level 3 liabilities lack their own movement schedule, and group movement extraction preserves distinct liability movement captions.
- Group IAS 7 cash elimination now verifies that the linked source and mirror journals belong to the intercompany transaction's declared FromCompanyId and ToCompanyId before eliminating either cash movement.
- Actuarial sensitivity schedules reject duplicate assumption labels, preventing duplicate scenario rows from being accepted as distinct sensitivity evidence.
- Regression coverage was added for each of these behaviours. These are code and test additions, not verified test outcomes; exact-head backend/PostgreSQL, browser, and independent accounting acceptance remain open.
- Framework credit-loss treatment discovery now exposes the existing executable ECL/CECL/SME/IPSAS methods through the source-schedule engine's supported-treatment selector, rather than advertising only IFRS 9. The supported set remains explicit; IPSAS cash and unrelated topics are rejected.
- Tax schedules now require source-linked deferred-tax temporary differences and jurisdiction/tax-authority/currency-specific roll-forwards for deferred tax assets and liabilities. Originations, reversals and FX movements are separately exposed to group movement FX evidence and exact GL-line mapping; closing DTA/DTL must reconcile to the measured temporary-difference population.
- Additional fail-closed validation now rejects null lease, tax, actuarial and fair-value schedule sections as controlled validation errors. Framework credit-loss discovery also retains the existing IFRS provision-matrix treatment code while exposing the additional framework-specific methods.
- IAS 7 cash elimination now applies counterparty ownership checks to both matched intercompany transactions and netting batches (payer/payee direction), and rejects same-company pseudo-intercompany pairs.

### IFRS 9 provision-matrix isolation and policy-method matching — 20 December 2026
- Group receivables ECL execution now selects only the explicit IFRS 9 provision-matrix policy treatment. General IFRS 9, CECL, IFRS for SMEs and IPSAS policies are not passed through the ageing-band matrix.
- Policy scenario parameters are validated only for the provision-matrix treatment; generic framework credit-loss methods retain their own approved method parameter checks.
- The generic controlled credit-loss register rejects provision-matrix policy codes and requires an exact policy-treatment-to-register-method match. This avoids representing precomputed lifetime-loss inputs as an executed provision matrix.
- Focused tests were added for supported treatment separation and mismatched method rejection. The latest code head still requires a fresh exact-head CI run; no test-pass claim is made.

### Controlled schedule evidence linkage — 20 December 2026
- ECL, actuarial and fair-value schedule evidence references are now checked against the controlled source register's evidence allow-list, rather than accepting any non-empty reference string.
- Added negative acceptance cases for unlinked evidence references. The new code is committed but still requires exact-head backend, PostgreSQL, migration and browser verification.

### Group policy-difference closure concurrency — 20 December 2026
- Case resolution now rechecks the underlying group policy-consistency report after acquiring the case transaction lock and immediately before persisting closure. This closes the prior time-of-check/time-of-use window where entity policies could change after the preflight check but before the case was marked Resolved.
- Exact-head backend/PostgreSQL and policy-governance acceptance remain pending.

- Policy-difference closure now acquires the same per-company advisory locks used by policy transitions, in deterministic company order, before re-reading group consistency. It rejects closure if the compared entity population changed while the case was being resolved.


### Integrated operations module hardening — 21 December 2026
- Project creation validates same-company cost-centre attribution and active grant linkage. Project task mutations are blocked after close/cancellation, and goods receipt revalidates the linked project's state and grant attribution.
- Manufacturing planning validates linked project state, project schedule boundaries, active grant status and BOM effective date. Work-order release independently enforces the BOM effective date within its transaction.
- Fixed-asset registration validates active, postable, correctly typed category ledger accounts. Disposal validates the proceeds and gain/loss accounts. Depreciation rejects unsupported methods and invalid carrying-value inputs, and excludes assets not yet acquired at the run date.
- PostgreSQL regression coverage was added for closed-project task mutation, disposal account rejection, future-dated asset exclusion and BOM effective-date release rejection.
- **Verification status: pending.** The prior workflow run was cancelled when later commits superseded its head. GitHub returned no workflow runs for the latest commit at the time of this update. No backend, PostgreSQL, frontend, migration, browser or production pass is claimed. Run the full required suite on the exact final commit before merge.

- Project task dates are constrained to the approved project schedule; PO approval rechecks project and grant eligibility after order creation. PostgreSQL regression coverage has been added; outcomes remain unverified pending exact-head CI.

- Goods receipt now revalidates exact project/PO grant identity and active grant status, including removal/change cases.

- Project task timesheets now reserve budgeted hours and revalidate them at approval; fixed-asset event chronology and cost-centre posting, inventory movement chronology, and manufacturing schedule enforcement have been hardened. New PostgreSQL acceptance tests are pending exact-head CI.

- Fixed-asset components are now registerable through the API/workspace, and parent disposal is blocked while active components remain. IAS 36 impairment posting now revalidates carrying amount and chronology, uses functional currency, reverses revaluation surplus through OCI first, and enforces independent preparation/approval/posting. PostgreSQL acceptance is pending exact-head CI.

- Inventory reservations now take effect atomically at sales-order confirmation; confirmed/invoiced order quantities are deducted from available stock, with item-level transaction locks and PostgreSQL overcommitment acceptance.

- Goods receipt revalidates current supplier approval/blacklist state and statutory evidence validity on the receipt date; PostgreSQL rollback acceptance added.

- Depreciation journals now retain each asset's cost-centre attribution and revalidate cost-centre ownership before posting; PostgreSQL coverage added.

- Posted impairment is included in fixed-asset event chronology; depreciation, revaluation and disposal reject backdating before impairment. PostgreSQL acceptance added.

- Confirmed sales stock is protected from unrelated adjustment/production issues. Sales-order fulfilment now posts controlled item issues atomically, releases reservations and remains compatible with subsequent AR invoicing; CRM workspace exposes the fulfilment action and warehouse selection. PostgreSQL acceptance added.

- Sales fulfilment now atomically issues reserved quantities, posts COGS, decrements inventory and releases reservations; fulfilled orders remain eligible for AR invoicing. CRM workspace includes warehouse selection and fulfilment action.

### Manufacturing schedule and output closeout hardening — 21 December 2026
- Work-order release and completion are now constrained to the approved schedule window. Schedule overruns require an explicit schedule revision before production can proceed.
- Work-order completion now requires produced quantity to equal released quantity. Partial closeout is blocked because scrap, rework, rejected output and residual WIP are not yet represented as independently controlled production records; silently transferring all WIP to a smaller finished quantity would misstate the production cost roll-forward.
- PostgreSQL acceptance was added for partial-output rollback and schedule-overrun rejection. Exact-head CI is pending; this is a control boundary, not completion of routing, finite capacity, inspection, scrap/rework or production variance functionality.

### Inventory and project closeout control additions — 21 December 2026
- Warehouse-balance diagnostics now report movement-ledger versus item-master quantities, per-location negative balances, FIFO layer quantities by location and in total, and sales reservation coverage. This improves exception discovery but does not represent a completed physical count, lot/serial register or expiry workflow.
- Project task completion now fails closed while submitted timesheets remain unapproved. The PostgreSQL task dependency acceptance test exercises the pending-timesheet block and independent approval before closeout.
- Manufacturing overhead WIP and absorption journal lines both carry the project grant dimension; exact-head acceptance remains pending.


### Inventory, procurement, manufacturing, fixed assets and project delivery — 21 December 2026

- **Inventory counts and traceability:** controlled warehouse count headers/lines, independent physical-count capture, atomic variance posting, lot/serial receipt identity, source-movement linkage, expiry alerts, quarantine/release history, FEFO selection and company-wide movement/traceability/FIFO/reservation reconciliation are implemented. Expired or quarantined stock is blocked from normal issues; controlled supplier returns and adjustments remain separate dispositions. Exact-head PostgreSQL/browser verification and additional positive-count-variance cases remain acceptance gates.
- **Supplier returns and GRN reversals:** return headers/lines, exact source-GRN movement references, unreturned/unbilled quantity guards, AP invoice conflict checks, FIFO source-layer reversal, AVCO variance fail-closed behaviour, full-GRN reversal and PO net-receipt updates are implemented. The AP bridge now creates source-invoice/source-line-linked supplier credit notes, reverses VAT input and WHT, reconciles GRNI and purchase-price variance, posts the AP control journal, supports credit application to another same-supplier/currency invoice, and supports application and note reversal. PostgreSQL acceptance covers VAT/WHT, a paid source invoice, target-invoice application, historical ageing, reversal and concurrent application/reversal. Remaining acceptance includes same-item multi-line PO cases, concurrent supplier-return posting and explicit tenant/permission denial.
- **Manufacturing:** persisted work centres and routing operations, sequence-controlled execution, serialized finite-capacity reservation by centre/day, controlled rescheduling, operation-level labour/overhead capture, independent in-process/final inspection, controlled scrap and rework, standard-cost calculation and standard-versus-actual variance posting are implemented. PostgreSQL acceptance covers concurrent and multi-day capacity, routed production, inspection, scrap/rework, variance and schedule changes. Final-inspection controls now prevent unresolved in-process rework or previously rejected output from being silently accepted. Remaining gates are exact-head CI, broader cross-tenant/permission-negative coverage, and independent manufacturing/accounting validation; this workstream is not release-certified.
- **Fixed assets:** parent/component registration, protected disposal, component cost allocation and source-linked lifecycle reconciliation are implemented in increments. Component allocation transfers gross acquisition cost, accumulated depreciation and asset-specific cumulative revaluation surplus with separate equity-account validation and GL posting. Remaining acceptance includes full acquisition-to-disposal source evidence, impairment allocation/reconciliation across components, depreciation schedule continuity after transfer, disposal/revaluation history reconciliation, and cross-company negative paths.
- **Project delivery:** project resource plans, approval/completion, milestone billing through AR with project-tagged revenue, source-linked cost journals and segregated closeout are implemented. Closeout evidence now also blocks approved timesheets, project inventory movements and project-linked AP invoices that have not reached a corresponding posted project-cost journal. Resource-plan actuals now reconcile employee hours/cost to approved timesheets, inventory consumption to project-tagged stock issues, and vendor actuals to project-linked GRNs net of posted supplier returns. The added inventory/vendor source-evidence PostgreSQL regressions remain pending exact-head CI. Remaining acceptance includes partial milestone billing/credit notes, cost-journal reversal linkage and concurrency/tenant/permission coverage.
- **Verification:** the current branch has been updated repeatedly and previous workflow runs were cancelled when superseded. The latest commit after the component-surplus migration/snapshot update requires a fresh exact-head backend/PostgreSQL, frontend/browser, migration drift/clean-install/rollback and RLS/hardening run. No merge or production deployment is claimed.


### Follow-up acceptance additions — 23 December 2026

- Added positive physical-count variance coverage for an already-existing tracked lot, including lot-level quantity and inventory-ledger/journal reconciliation.
- Employee resource-plan actual hours and cost now reconcile to approved project timesheet evidence and the approved plan rate; unsupported actuals fail closed.
- Fixed-asset component allocation acceptance now continues through the following monthly depreciation run for the parent and all allocated components.
- These additions are pending exact-head backend/PostgreSQL and migration workflow results. They are not yet recorded as passed; merge remains blocked until all required checks complete successfully.

- Project closeout actual-cost totals now sum only source records backed by a verified posted, unreversed GL journal. Orphaned or otherwise unreconciled `ProjectCostJournal` rows remain blockers but no longer inflate reported actual cost. Added a PostgreSQL regression asserting the blocked closeout excludes an orphaned journal amount. Exact-head CI is still required.


Additional acceptance hardening (23 Dec 2026): project closeout excludes a cost journal when a posted GL reversal references it, including legacy rows whose original status remains `Posted`; a PostgreSQL regression verifies exclusion from actual cost and a reconciliation blocker. Fixed-asset component allocation posting now refreshes every allocation row after acquiring the parent-asset transaction lock. Its PostgreSQL acceptance test races eight independent posting contexts and requires exactly one successful batch post, protecting asset balances and GL from duplicate concurrent posting.


Inventory traceability acceptance (23 Dec 2026): warehouse transfers now reconcile tracked source balances to the source movement ledger, move lot quantities deterministically while preserving expiry and lot identity, and relocate unique serial records rather than duplicating serials. A PostgreSQL regression verifies partial lot transfers across expiry dates and a serial transfer; mismatched or incomplete source traceability fails closed.

Inventory FEFO gap closure (23 Dec 2026): expiry-tracked, non-serial issues can omit a lot identifier and consume unexpired trace balances in earliest-expiry order. Serial issues, supplier returns, explicit expiry write-offs and non-expiry lot-controlled issues retain exact-identity requirements. Added PostgreSQL acceptance to prove expired stock is not selected and physical FEFO selection does not replace FIFO cost-layer ordering. Pending exact-head CI; not yet marked passed.

## AP three-way-match hardening — 2026-12-23

Implementation added to PR #144; verification pending exact-head CI:
- Persist matching discrepancies as Draft invoice review state; posting returns HTTP 409 and creates no journal.
- Add nullable ApInvoiceLine.PurchaseOrderLineId, FK/index and migration; explicit PO-line attribution for duplicate-item PO lines, with safe legacy fallback only when unambiguous.
- Compare invoice prices per PO line/per invoice line; quantities aggregate only within the same PO line.
- Serialize matching, posting and override using transaction-scoped invoice/PO locks; reload state after lock acquisition and reject competing/stale approvals.
- Re-evaluate the discrepancy at posting; invalidate overrides when the reviewed evidence changes.
- Added PostgreSQL tests for averaging concealment, discrepancy persistence/no journal, competing reviewers and stale override invalidation. This is not closed until exact-head backend/PostgreSQL, migration and frontend CI pass.


## Customer returns and source-linked AR credit lifecycle — 2026-12-24

Implementation added to PR #146; **not release-accepted and not yet verified on the exact current head**.

- Customer returns are created only from posted delivery notes and link each return line to the exact original sales-order line, delivery-note line and inventory sale-issue movement.
- Partial-return quantities are serialized and guarded at source-movement, delivery-line and sales-order-line levels. Cancelled draft returns release the reserved return quantity; received or inspected returns cannot be cancelled.
- Receipt and inspection are separate states. Source, quantity and valuation evidence becomes immutable after physical receipt; inspection decisions must reconcile accepted plus rejected quantity to the quantity received.
- Accepted stock can be restocked, quarantined or routed to rework only with required lot/serial evidence. Scrap and return-to-customer dispositions do not create available inventory.
- Customer-return inventory movements require a posted GL journal and preserve the original sale's COGS and inventory-asset accounts. Posting is checked against accepted quantities, source movement, valuation and return-line references.
- AR credit notes are source-linked to accepted return quantities and exact original invoice lines. Net and VAT are calculated from invoice-line amounts; cumulative credit quantities cannot exceed accepted return quantities or original invoice-line quantities. Aggregate invoice-level credits without line evidence block return-linked credit creation/approval/posting until reconciled.
- CRM now exposes return candidate selection, intake, inspection, inventory posting and credit preparation. AR exposes the credit-note register, source-line evidence, approval and posting workflow.
- Existing Automation, Reconciliation, Payables Controls and Receivables Controls pages are now reachable from navigation under their owning module permissions. Platform administration routes are gated by admin permissions.

Acceptance tests added for wrong delivery-issue linkage, cumulative return quantity, invalid lifecycle transition, wrong invoice-line linkage and excess credit quantity. The migration operation inventory now matches the current migration assembly.

**Outstanding release evidence and limitations:** exact-head backend build and PostgreSQL tests; EF model-drift check; clean migration install and rollback/reapply; frontend build and browser/tenant/permission acceptance; verification of the inventory and AR journal postings on a clean database. A fresh CI run for the current PR head has not been observed. Settled invoices with no receivable balance still require a customer-refund/credit-balance workflow, which is not implemented here. Legacy invoice lines without exact sales-order-line attribution and original issue movements without valid posted journals fail closed and require reconciliation.


## Dashboard legal-entity isolation — 2026-12-25

- Dashboard data panels now remount on active company or user change, including the financial trend panel. In-flight responses from the previous company are ignored after unmount.
- Added browser regression for switching between two legal entities and replacing financial and inventory values.
- Exact-head browser/CI verification remains pending; this is not a release acceptance claim.


## Cross-company workspace isolation and AR return-credit balance guards — 2026-12-25

- Company switching now remounts every authorised module workspace using the active company and user identity as the React key. This prevents mounted AR, inventory, manufacturing and other module screens from retaining prior-company component state after a successful switch. Dashboard data effects also ignore responses after unmount.
- Session refresh after a company switch now fails visibly instead of silently retaining a stale cached profile. A rejected refresh clears the local session and redirects to sign-in; an unreachable refresh reports that reload is required.
- Return-linked AR credit creation now reserves the invoice's remaining receivable across all draft and approved credit notes. Approval rechecks the aggregate draft/approved exposure against the current outstanding balance. Posting rechecks the aggregate approved exposure under the shared invoice settlement lock, protecting against intervening receipts and other settlement changes.
- Added PostgreSQL integration coverage for multiple return-linked credit notes, creation-time overcommit prevention, approval after the invoice balance changes, and posting-time aggregate exposure validation.
- Verification remains pending on the exact latest PR head. No successful CI or deployment is claimed. PR #146 remains a draft and is not merge-ready; branch comparison currently reports one commit behind `main` and a divergent history.

- Added a second Playwright regression proving a mounted Inventory workspace replaces its item register after a legal-entity switch; this checks that the fix is shared by module screens rather than dashboard-only.

- AP supplier credit creation and posting now independently revalidate the exact SupplierReturnLine → GoodsReceiptLine → PurchaseOrderLine → AP invoice line chain, including item identity, original receipt unit cost, purchase-order identity and supplier identity. Added PostgreSQL tampering regressions at both draft creation and journal posting boundaries; exact-head execution remains pending.

### Shared workspace navigation permission correction — 25 December 2026

- Corrected frontend route visibility for the shared Period Close workspace: it is visible to users with either GL read access (period list) or Controls read access (checklist), rather than requiring only a generic `controls.*` grant.
- Corrected Audit workspace visibility to follow its Controls read endpoints. Corrected Exceptions workspace visibility to accept either its own Exceptions permissions or Controls permissions used by the shared control-exception workflow.
- Added unit regressions for GL-only Period Close access, Controls-backed Audit access, and both Exceptions permission paths, including negative cases.
- These changes address a concrete UI-side cause of modules disappearing from navigation despite a user having the permissions needed by the underlying API. They do not broaden API authorization. Frontend unit/build/browser execution remains pending exact-head CI.

### Dashboard role-scoped control-health fallback — 25 December 2026

- The combined executive dashboard remains protected by `reports.financial.read`; it includes cash, receivables, payables, tax amounts and ageing and must not be exposed to Controls-only roles.
- Added a separate `/controls/dashboard` read endpoint protected by the API's `controls.read` module permission. It returns only non-financial control indicators and period-close progress; it does not return financial balances, ageing or tax amounts.
- The dashboard now falls back to this control-only view when the financial dashboard is forbidden but Controls access is granted. Financial summary cards remain unavailable rather than being inferred or exposed.
- Added a browser regression for a Controls-only role and kept company-switch fixtures explicitly denied on both dashboard endpoints.
- Exact-head .NET build, frontend unit/typecheck/build, PostgreSQL and browser execution remain pending. No pass is claimed until CI reports against the final head.

### Fixed-asset acquisition-source reconciliation hardening — 25 December 2026

- Lifecycle reconciliation now fails closed when a top-level asset has no linked acquisition journal line. A component without a direct acquisition line must instead have a posted parent-to-component allocation journal as its source.
- Exact linked opening-balance journals are supported using the asset-number `-OPENING` reference convention, so migrated opening balances remain auditable without pretending their conversion date was the original acquisition date.
- Added PostgreSQL regression coverage for a missing top-level acquisition-line link and updated component/opening-balance fixtures to retain exact source-line IDs.
- The reconciliation still requires exact-head PostgreSQL CI. Disposal journal amount-to-account reconstruction and impairment allocation continuity remain open lifecycle acceptance areas.

### Follow-on engineering verification — 25 December 2026

- Fixed the supplier-credit build failure found by workflow #7300: `PurchaseOrder` identifies its procurement counterparty through `VendorId`, not `SupplierId`. Credit creation/posting now validate the exact PO link and verify both the AP supplier and PO vendor are company-scoped records. **The domain currently has separate Vendor and Supplier masters with no explicit crosswalk; therefore this validation does not prove that both records represent the same legal counterparty.** An explicit, governed Vendor-to-Supplier mapping remains a required master-data control before claiming same-counterparty assurance.
- Fixed-asset disposal reconciliation now loads the posted journal lines and checks the asset-cost credit, accumulated-depreciation debit, proceeds debit, gain/loss account type and amount, allowed account set, journal balance, exact source reference and posted/unreversed status. A regression mutates recorded disposal proceeds and requires reconciliation to fail.
- Manufacturing WIP reconciliation now checks scrap and rework journals against their exact record references, WIP debit/credit, expense counterpart, amount, two-line structure and journal balance. Nullable journal narratives are handled safely.
- Workflow #7300 failed because the earlier supplier-credit source check referenced a non-existent `PurchaseOrder.SupplierId`; migration drift did not establish a separate model drift because its preliminary build failed first. The invalid property references have been corrected. Workflow #7305 is running against the subsequent head; its final build, PostgreSQL tests, migration drift, browser suite and boot checks remain unverified.

### Fixed-asset impairment reconciliation — 25 December 2026

- Lifecycle reconciliation now checks posted impairment source journals by exact assessment reference and journal source, the accumulated-impairment credit, the optional OCI revaluation-surplus reversal debit, the optional P&L impairment expense debit, account roles, amount allocation and journal balance.
- A posted zero-loss assessment is correctly treated as a valid no-journal outcome; a zero-loss assessment with an unexpected journal is flagged.
- Added PostgreSQL regression coverage for a tampered impairment amount and a valid zero-loss assessment.
- These controls complement acquisition-source and disposal-journal reconciliation. Exact-head PostgreSQL acceptance is still pending.

## 25 December 2026 — supplier-credit posting race and customer-return fixture correction

- Closed a stale-state window in `PostSupplierCreditNoteAsync`: the supplier return is initially read before the purchase-order transaction lock; after the lock is acquired, the service now reloads the persisted return header before accepting its status as authority for AP journal posting. This prevents a return cancelled while the credit-posting request waited for the PO lock from being treated as still Posted by a stale EF-tracked entity.
- Added a PostgreSQL integration regression to the supplier-return/AP credit-note lifecycle test. A second DbContext changes the persisted return to Cancelled after the original context has tracked it as Posted; credit-note posting must reject it, after which the fixture restores the return and continues the positive posting/application/reversal path.
- Exact-head backend run `51707033840` completed with 1,123 passed and 7 failed. All 7 failures had the same fixture cause: `CustomerReturnSourceIntegrityIntegrationTests.SeedAsync` inserted a `DeliveryNote` already marked Posted without the signed-recipient and proof-of-delivery fields required by database constraint `CK_DeliveryNotes_PostedEvidence`. The failures occurred during seed at line 114, before the return assertions ran; they are not evidence that the seven return controls themselves failed.
- Corrected the fixture as a three-stage lifecycle: persist the delivery header as Draft; insert its source lines together with exact inventory issue movements and each line's `InventoryMovementId`; then transition it to Posted with `SignedBy`, `SignedAt`, `EvidenceReference`, `PostedBy`, and `PostedAt`. The posting trigger requires the exact issue movement to exist before the transition, while a separate trigger prevents line inserts/updates after posting. The evidence-only first correction and the second lines-before-posting correction were both insufficient; CI identified the additional issue-link requirement. This is the current fixture correction, pending another exact-head backend run.
- Verification of these two latest changes is pending exact-head CI run `51708430390`. The prior attempt was cancelled when the corrected commit was pushed. No merge or release is claimed.


### AP supplier bank-coordinate response minimisation — 25 December 2026

- The general AP supplier register endpoint previously serialized raw supplier bank name, account number and branch for every caller who could read the supplier list. The AP frontend does not consume those values.
- The supplier-list response now omits all three bank-coordinate fields. Supplier creation now returns an explicit safe projection rather than serializing the persisted Supplier entity.
- Bank coordinates remain persisted for payment execution and controlled bank-change workflows; this change limits read exposure and does not discard the captured data.
- Added PostgreSQL-backed controller acceptance coverage proving both list and create responses omit bank names, account numbers and branches while the submitted values remain persisted server-side.
- Exact-head CI, PostgreSQL execution, frontend build and browser acceptance remain pending. This is an implementation correction, not a verified release claim.
