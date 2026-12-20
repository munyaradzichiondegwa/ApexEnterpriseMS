## AP invoice reversal engineering increment — 18 December 2026

- Implemented a permission-protected reversal command for unpaid posted AP invoices. It serializes requests by company/invoice, also takes the AP settlement lock, and uses the existing atomic GL journal reversal. The original invoice and original journal reference are retained; separate compensating-journal, actor, timestamp and reason fields are persisted, and the source invoice is marked Cancelled.
- Supplier payment allocations and AP settlement-component allocations block reversal. The command also checks the expected unpaid balance before posting the compensating journal. VAT/WHT invoice tax-component source records are not deleted or rewritten.
- For PO-linked public-sector invoices, the same database transaction appends a RealisationReversed commitment-ledger event against the exact AP source reference and restores the commitment aggregate. The signed negative RealisedAmountDelta is permitted by the revised database check constraint; original events remain immutable. A fully realised commitment is reopened when a source invoice is reversed.
- Added PostgreSQL race/duplicate and payment-allocation guard assertions, authenticated API endpoint acceptance, and Playwright AP-register interaction coverage. These are implementation tests only until exact-head CI passes.
- Added migration 20261218210000_AddApInvoiceReversalEvidence; migration inventory records 75 IDs / 74 source files. Production migration history and production data have not been changed.
- **Verification status: pending.** Exact-head backend/PostgreSQL, migration clean-install/rollback/reapply, frontend typecheck/build, authenticated API and Playwright runs must pass before this work is accepted. No merge or production release is claimed.

# Enterprise module engineering — active branch

**Branch:** `feature/enterprise-module-final-verified-fix-20261218`  
**Pull request:** [#139 — Enterprise module engineering final verification](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/139)  
**Base:** `main` at `48a4a4c2a64b93ce9ddd9a52e2015114a2c30f46`

This branch is intentionally based on current main. It does not import the divergent Inventory/Manufacturing candidate or rewrite accepted Payroll, AP/AR, or GL work.

## Engineering implemented in this branch (latest exact-head CI passed)

### CRM & Sales
- Sales-order conversion uses the order's date as the AR invoice date.
- Historical FX selection is capped at the sales-order date; a later exchange-rate quote is not applied to an earlier-dated transaction.
- Lead creation now accepts a narrow request DTO. The API assigns company scope and initial status itself; callers cannot mass-assign the lead ID, pipeline status, or assignee.
- Added a PostgreSQL integration regression test for historical FX selection, invoice date and sales-order conversion state.
- Lead creation now validates the required name and non-negative estimate, trims optional contact data, and starts every new lead in the server-defined `New` state.
- Sales-order-to-invoice conversion now runs in one transaction under an order-scoped advisory lock. A retry returns the linked invoice rather than creating a duplicate. CRM lead and sales-order lifecycle actions write audit events; idempotent invoice retries do not write duplicate conversion events.
- PostgreSQL acceptance exercises two independent API contexts racing to convert one order, confirms one invoice and one conversion audit event, and verifies lead scoping, validation and audit evidence.

### Grants
- Indirect-cost recovery now derives direct costs from grant-tagged expense-account ledger lines. It no longer nets expense debits against the cash/payable/income counterpart lines of balanced journals.
- Recovery journals use the company's configured functional currency because the source cost calculation is based on functional-currency ledger amounts. USD is no longer hard-coded.
- Added a PostgreSQL integration regression test using a non-USD functional currency and a balanced grant cost journal.
- Added a cross-tenant negative test proving that indirect-cost recovery and sub-award operations reject a grant owned by another tenant.

### Group
- Group-structure updates now acquire a tenant-wide transaction advisory lock before loading and validating the hierarchy. The validation and write occur in the same transaction, preventing concurrent individually-valid moves from combining into a cycle.
- PostgreSQL acceptance races opposing, individually consented hierarchy moves and verifies that only one move commits, no cycle is stored, and exactly one structure-change audit event is written.

### Exceptions
- Assignment and closure transitions now serialize on the exception record inside a transaction, re-read state after acquiring the lock, and reject a second transition once the item is closed.
- Raising or refreshing an exception now takes a source-scoped transaction lock before the open-item lookup, preventing concurrent failures for the same source from creating duplicate open items.
- PostgreSQL acceptance verifies concurrent same-source failures refresh one open item, and competing closures produce one terminal transition and one closure audit event.

## Verification state
- Exact-head GitHub Actions run [#50191875144](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50191875144) passed all three jobs: backend build and PostgreSQL integration, frontend typecheck/tests/production build/Playwright browser acceptance, and migration drift/clean-install/hardening/RLS/runtime-role/backup-recovery checks.
- Backend result: **721 passed, 0 failed, 0 skipped**. This includes the new PostgreSQL concurrency, audit, tenant-isolation and authenticated HTTP API tests.
- Playwright passed the new Organisation branch-management and Platform Administration dedicated-token/plan/tenant-provisioning scenarios.
- Added `EnterpriseConcurrencyIntegrationTests.cs` covering opposing group re-parenting, competing exception closure with one audit event, duplicate same-source exception refresh, and concurrent original-budget creation with one audit event.
- Added `PlatformAdministrationIntegrationTests.cs` covering platform-only bearer identity, rejection of tenant `SUPER_ADMIN` credentials, plan validation/duplicate rejection and audit, tenant provisioning records and tenant-boundary isolation, and invalid-provisioning fail-closed behaviour.
- Added `OrganisationAuthenticatedApiIntegrationTests.cs` proving authenticated company listings remain within the claimed tenant and a signed cross-tenant company switch is rejected.
- Added CRM concurrent conversion/idempotency and lead-audit acceptance, Grants cross-tenant negative acceptance, Tax cross-tenant reporting acceptance, and Governance concurrent SoD duplicate/audit acceptance.
- The Vercel deployment check remains blocked by the account's Free-plan build-rate limit; this is a hosting quota failure, not an application test failure. No production records or settings were changed. PR #139 remains open as a draft, not approved or merged.

### Organisation
- Legal-company creation validates and normalises company name, base/functional currency format, time-zone identifier, fiscal-year month, registration/sector lengths and ownership-parent consistency before creating the entity.
- Existing tenant/company limit checks and tenant-scoped parent validation remain in place.

### Platform Administration
- Tenant provisioning validates organisation/company name lengths, administrator email syntax, three-letter currency format, time-zone identifier and safe trial duration before creating the tenant, subscription and invitation.
- Subscription-plan create/update validates code/name lengths, positive seat/company limits, non-negative price, currency format and a bounded, non-duplicated module catalogue.

### Tax
- VAT and withholding-tax reports now treat the selected end date as a full calendar day using a half-open date range, and reject reversed reporting periods.
- WHT reports derive the effective rate from the invoice's stored withholding amount and VAT-exclusive base, rather than the supplier's current master-data rate, which may have changed since invoice capture.
- Tax-code creation uses a narrow request DTO; company scope, identity and active state are server-controlled, with code/name/rate/type/effective-date validation and duplicate-code rejection under a transaction lock.
- Invalid reporting periods are returned as client validation errors rather than unhandled server errors.
- Added PostgreSQL regression tests covering end-of-day invoices, next-day exclusion, draft/cancelled invoice exclusion, and exclusion of another tenant's invoices.

### Public Sector
- Original/revised budget-version creation now executes inside a database transaction and acquires a company/year/version-kind advisory lock before checking the original budget and allocating the next version number. Concurrent submissions therefore cannot pass the same existence check or allocate the same version number.
- PostgreSQL acceptance submits two original budgets concurrently and verifies exactly one original version, its line and one audit event.

### Reporting
- Income-statement, financial-trend and statement-of-changes-in-equity services now reject missing or reversed date ranges before querying the ledger. Controller-level ten-year range checks remain in place.

### Governance
- Segregation-of-duties rules now canonicalise permission keys, require a reason, and serialise duplicate-pair checks and inserts inside a transaction. Reversed or differently cased submissions cannot create a second copy.
- Added PostgreSQL regression tests for reversed/case-variant duplicate SoD rules and concurrent submissions; the competing requests leave one canonical rule and one audit event.


## Remaining module families

No family below is marked complete by this branch. Each needs an API/service/UI/permission/audit/tenant-scope/database/browser acceptance audit, including positive and negative cases.

| Module family | Acceptance focus |
|---|---|
| CRM & Sales | Lead ownership and lifecycle, customer/contact history, quote/order/fulfilment/invoice traceability, effective-dated pricing and FX, duplicate/concurrent conversion protection. |
| Grants | Award and donor controls, restriction enforcement, expense eligibility, budget/actual reconciliation, indirect-cost basis, sub-awards, beneficiary distributions, closeout evidence and independent approval. |
| Group | Tenant-bounded ownership graph, cycle prevention under concurrency, company-switch boundary, intercompany matching/netting, FX evidence, consolidation and NCI reconciliation. |
| Public Sector | Procurement authority, budget/commitment controls, tender/award/contract/PO/GRN lifecycle, immutable evidence, IPSAS 24 tax allocation, cash-basis controls and statutory reporting. |
| Tax | Effective-dated tax codes and mappings, AR/AP posting, DSWT/ECOT registers and returns, remittance/filing evidence, reconciliations, jurisdictional review and no fabricated statutory assumptions. |
| Reporting | Financial-statement tie-outs, framework-specific presentation, disclosures, report snapshots/hashes, exports, period/tenant filters and reproducibility. |
| Governance | SoD, delegation, approval matrix, recertification, immutable audit evidence, independent approvals and emergency-access expiry/revocation. |
| Exceptions | Correct source linkage, safe retries, idempotency, assignment, closure reason/evidence, concurrency and tenant isolation. |
| Organisation | Tenant/company boundary, membership and invitation lifecycle, capacity enforcement, company activation/deactivation, subscription and jurisdiction configuration. |
| Platform Administration | Separate control plane, platform audit, least-privilege support grants, tenant provisioning/lifecycle, plan enforcement, operational checks and safe recovery. |

## Engineering sequence
1. Completed: CRM conversion idempotency/audit and Grants cross-tenant negative acceptance on the verified exact head.
2. Completed: PostgreSQL concurrency and audit acceptance for Group, Exceptions, Public Sector and Governance.
3. Completed: authenticated HTTP API and Playwright acceptance for Organisation and Platform Administration, including platform-only identity claims and tenant-boundary denial cases.
4. Expanded and verified Tax and Reporting date-window and tenant-isolation acceptance.
5. Still open: complete remaining module UI/API workflows and browser acceptance for CRM, Grants, Group, Public Sector, Tax, Reporting, Governance and Exceptions; the current tests do not certify every workflow in those module families.
6. Update the main readiness tracker and README only with exact-head evidence. Keep provider-dependent integrations and live-production gates separate from application-code acceptance.

**Production rule:** Do not execute tenant-wide, financial-close, statutory-filing, payment, or irreversible production actions as part of these branch changes. Require explicit configuration and independent approval where the workflow demands it.

## Exact-head acceptance evidence — 18 December 2026

**Verified source commit:** `100548973eaadb1c3dc27e465351eb4b4dea17e5`  
**GitHub Actions:** [run #50191875144](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50191875144)  
**Result:** all three workflow jobs completed successfully on the same source commit.

- **Backend:** Release build succeeded; PostgreSQL-backed integration suite **721 passed, 0 failed, 0 skipped**. This includes authenticated Organisation and Platform Administration HTTP integration coverage, tenant/platform identity separation, tenant-boundary denial cases, and the new Group, Exceptions and Public Sector concurrency acceptance tests.
- **Frontend:** typecheck, Vitest, production build and production/full dependency audits passed.
- **Playwright:** **13 browser tests passed**. The run includes Organisation legal-company branch administration, Platform Administration dedicated-token/tenant provisioning and rejection of tenant-admin credentials, as well as existing GL close, period close, AP/AR settlement, IFRS 18 and Payroll & HR workflows.
- **Migration lifecycle:** model/migration drift check passed; clean database migration applied all **66** migrations; controlled rollback returned history to **63** and removed PostGIS; reapplication restored history to **66** and PostGIS.
- **Database hardening:** append-only guards were applied twice; PostgreSQL RLS prerequisite and policy scripts, managed-Neon migration-history reconciliation tests, runtime-role provisioning tests and API boot checks passed.
- **Recovery:** encrypted physical backup retrieval and isolated PITR restore passed. The rehearsal measured **4 seconds RPO / 3 seconds RTO**. Backup-loop, WAL archive health, restore and recovery-evidence validation tests passed.

The PostgreSQL log contains deliberate constraint-violation messages from negative security/integrity tests; the test suite and migration job both completed successfully. These are expected rejection cases, not CI failures.

**Release boundary:** PR #139 remains open and draft; no merge or production deployment was performed. The Vercel preview remains subject to the previously observed Free-plan build-rate quota. The CI recovery measurements are isolated rehearsal results, not a claim that the live Neon production environment has independently achieved those RPO/RTO figures. Live production RLS activation, production backup/restore evidence and operational approvals must still be verified against the actual production environment before release.

The module-family acceptance work is materially advanced but is not a blanket certification of every CRM, Grants, Group, Public Sector, Tax, Reporting, Governance, Exceptions or administration workflow. The remaining acceptance matrix above remains open where coverage is not yet exhaustive. The documentation commit itself must pass the same exact-head workflow before this record is considered final.


## Exact-head verification update — 18 December 2026

The current PR #139 head `18e5a3ff92664cbf6d4b5d1085567c7e79320c71` passed GitHub Actions [#50199615816](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50199615816): backend/PostgreSQL **722 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build and dependency audits passed; Playwright **13 passed**; migration drift, clean install, 66-migration lifecycle, rollback/reapply, hardening, runtime-role and isolated recovery checks passed.

The Playwright run includes Organisation branch administration and Platform Administration dedicated-token, plan/tenant provisioning and tenant-admin rejection. PostgreSQL coverage includes concurrent Group hierarchy changes, Exception source refresh/closure and Public Sector original-budget creation, plus authenticated Organisation/Platform API and tenant-boundary tests.

This is exact-head CI evidence for the commit above. PR #139 remains draft/unmerged; Vercel remains blocked by the Free-plan build-rate quota. The ten module families retain the capability-level gaps listed in the readiness tracker; no blanket module-completion or production-readiness claim is made. Live production tenant isolation, API/browser, RLS/runtime role, backup/PITR, deployment-gate and operational approval checks remain outstanding. This documentation update must itself receive a fresh exact-head CI run.


## Reporting & BI — consolidation and management reporting increment — 18 December 2026

The current PR #141 branch now adds a consolidated statement-of-financial-position presentation with an explicit accounting-equation reconciliation, parent functional-currency label, NCI and account-level comparative movement. It adds a period-specific consolidated profit-or-loss service that translates subsidiary income/expense at posting-date FX rates, retains source/rate evidence, eliminates only validated linked source/mirror journals, and surfaces unmatched, mismatched and orphaned intercompany P&L activity. NCI profit attribution uses compounded effective ownership.

A period-based management performance service and UI now compare GL revenue, expenses and operating result, show monthly/account detail, exclude year-end transfer journals, enforce company/tenant query scope and include management metrics in the CSV export. The comparative periods are explicitly selected and validated independently.

Export generation now fixes XLSX ZIP entry timestamps and uses the sealed snapshot's original timestamp in the PDF, with byte-for-byte deterministic export tests. New browser workflows exercise management reporting, comparative consolidated position and consolidated P&L. New permission assertions cover the management and group reporting routes.

**Current evidence status:** CI run [#50205284043](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50205284043) is pending for head 986a6a7acde89c1291072dac853cfc02b1e25c7b; these changes remain unverified until all jobs pass on the final documentation-inclusive head.

**Remaining acceptance:** consolidated cash flow, changes in equity, notes and framework-specific consolidated disclosures; comparative consolidated P&L; full authenticated HTTP and cross-tenant API acceptance for these new routes; sealed-snapshot controller export parity; and exact-head CI. The statement-position and P&L workbooks are not yet a complete consolidated statutory statement pack. No production data/settings or mainline deployment were changed.


### Authenticated Reporting & BI API integration coverage — 18 December 2026

Added a PostgreSQL-backed authenticated HTTP test that exercises consolidated position, comparative consolidated position, consolidated profit or loss and management performance using a parent company with a foreign-currency subsidiary. It checks translation evidence, balance-sheet reconciliation, NCI, current/comparative management KPIs, read-only role denial and cross-tenant token rejection. This supersedes the earlier note that no authenticated HTTP acceptance existed for the new routes, but does not certify every endpoint or negative case. The new test is awaiting exact-head CI execution.



### Reporting & BI — final consolidation, security and CI verification — 18 December 2026

The consolidation/FX increment now includes the consolidated statement of financial position with balance reconciliation and NCI, a comparative position report with account-level movements, and consolidated profit-or-loss translation using posting-date FX rates. Intercompany elimination requires linked source/mirror journals and matching GL-account ownership; unmatched, mismatched and orphaned activity remains visible as exceptions. FX rate date, quote, applied rate, source and reference are exposed in the Group UI. Management performance is sourced from posted GL activity, compares selected periods, shows monthly/account detail and excludes year-end transfer journals. Sealed-snapshot PDF and XLSX generation is deterministic for identical snapshot data.

Management reporting now explicitly rejects a requested company different from the authenticated company context. Authenticated API acceptance covers the consolidated position, comparative position, consolidated P&L and management performance, with negative cases for reversed periods, sibling-company claims, cross-tenant claims, group permission denial and export permission denial. The tenant test fixture includes an active plan/subscription so the HTTP assertions reach the intended authorisation layer.

**Exact-head verification:** code commit `1219bbf723355f512e5b26276c7ebadeb0b3f08b`, Actions [#50211913922](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50211913922): backend/PostgreSQL **733/733 passed**; frontend build/typecheck/unit tests and dependency audits passed; Playwright **19/19 passed**; migration drift, clean install, rollback/reapply, signed RLS runtime-role, backup/restore, PITR fixture and fail-closed deployment gate passed.

**Remaining:** full consolidated cash-flow, changes-in-equity and notes/disclosures; comparative consolidated P&L; framework-specific consolidated presentation; full statutory statement/disclosure acceptance for IFRS, IFRS for SMEs, US GAAP and IPSAS; and controller-level PDF/XLSX export-content parity tests from a sealed snapshot. Accordingly, this is a verified consolidation/FX increment, not a completed statutory Reporting & BI module. PR #141 remains draft and unmerged. The documentation commit itself still needs exact-head CI.



### Reporting & BI — exact-head verification update — 18 December 2026

The documentation-inclusive PR #141 head `8166f56987a2fb4b0d2dc6adcb1109290d5c3b97` passed GitHub Actions [#50220960281](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50220960281). All three workflow jobs completed successfully: backend build and PostgreSQL integration, migration/drift/hardening/recovery lifecycle, and frontend typecheck/tests/build/dependency audits/browser acceptance. The backend TRX artifact confirms **733 executed, 733 passed, 0 failed, 0 skipped**. The authenticated reporting API test in this head exercises consolidated position and P&L, comparative position, management performance, sealed snapshot retrieval, PDF/XLSX controller exports, immutable snapshot behavior after a subsequent journal posting, repeated-export byte equality, export content/hash parity, mismatched-period rejection, and company/tenant/permission denials.

This verifies the current PR code head and the current documentation state as of this commit. It does not close the remaining statutory Reporting & BI scope: consolidated cash-flow, consolidated changes in equity, consolidated notes/disclosures, comparative consolidated P&L acceptance, framework-specific presentation/disclosures, and independent accounting-policy review remain open. The standalone company statement pack must not be represented as a consolidated statutory pack. PR #141 remains open and unmerged; no production deployment or production-data change is claimed. Live Neon production RLS/runtime-role and recovery evidence, deployment approvals and operational release gates remain separate from CI fixture evidence.


### Reporting & BI — documentation-inclusive exact-head verification — 18 December 2026

PR #141 head `3ef1b20afe425139e5cc50790ec60155cb4634c7` passed exact-head GitHub Actions [#50223067671](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50223067671). Backend/PostgreSQL: **733/733 passed, 0 failed, 0 skipped**. Frontend typecheck, tests, production build, dependency audits and IFRS 18 browser acceptance passed; Playwright passed 19 tests. Migration drift, clean install, rollback/reapply, hardening, RLS guard, runtime-role, backup/restore and PITR CI fixture checks passed.

The authenticated reporting acceptance now includes comparative consolidated P&L and invalid period-order rejection. PDF/XLSX controller tests verify the same sealed snapshot payload, immutable retrieval after ledger changes, repeated byte equality and content/hash parity. These are no longer outstanding acceptance items.

**Remaining:** consolidated cash-flow, changes-in-equity and notes/disclosures integrated into a group statement pack; consolidated five-statement reconciliation; framework-specific consolidated presentation/disclosures and independent accounting review. Live production Neon controls, recovery, approvals and deployment remain separate. PR #141 remains draft/open/unmerged.


## Group financial statement pack implementation increment — 18 December 2026

PR #141 now contains the first integrated group-level statement-pack path: consolidated position and profit-or-loss, a direct-method group cash-flow schedule, changes in equity with ownership attribution, entity-scoped notes/disclosure schedules, cross-statement reconciliation, and group PDF/XLSX endpoints. Authenticated PostgreSQL HTTP coverage exercises the pack and both export formats.

The cash-flow schedule translates cash journals at their effective transaction-date rates, opening/closing cash at their respective balance-sheet dates, returns rate provenance, separates unclassified movements and non-cash investing/financing items, and eliminates matched internal cash settlements only when both linked journals exist and offset in presentation currency. Repeated references to the same journal pair through both an intercompany transaction and netting batch are treated as one settlement; partial overlap with a different pair remains an exception. Closing cash reconciliation now uses the translated account-identity population from consolidation rather than matching chart codes, avoiding collisions where different legal entities reuse a code for cash and non-cash accounts.

The consolidated equity schedule now exposes translation-reserve contributions by legal entity and allocates subsidiary CTA movement between parent owners and NCI using effective group ownership, including indirect ownership paths. Missing ownership and CTA reconciliation differences remain explicit review exceptions. The pack checks statement-of-financial-position balance, cash-flow arithmetic, cash-to-position tie, changes-in-equity arithmetic, equity-to-position tie and profit attribution.

**Important completion boundary:** group notes currently preserve entity-level schedules in each functional currency. PPE, inventory, AR/AP ageing, segment and other note schedules are not yet safely translated/aggregated into group presentation currency; the response explicitly reports this limitation and the pack's isComplete remains false while it applies. Dividend declarations also lack recipient classification and remain a review exception rather than being silently treated as external distributions. Framework-specific note matrices, statutory presentation, accounting-policy approval and independent accounting review remain outstanding. Group PDF/XLSX exports serialize the same group pack response; they do not certify that the notes or framework disclosures are complete.

**Verification:** the new integration coverage includes a matched USD/EUR cash settlement with a transaction-date FX rate, duplicate intercompany/netting references, NCI profit attribution, CTA owner/NCI allocation, note schedules in multiple functional currencies and group PDF/XLSX hash parity. A further regression reuses a cash-account chart code for a non-cash asset in the subsidiary to ensure the cash-to-position check uses account identity, not chart-code matching. These tests are committed but require the current exact-head CI run to complete successfully before being recorded as passed.

PR #141 remains draft, open and unmerged. Production Neon RLS/runtime-role, live recovery, approvals and deployment gates remain separate release blockers. No production deployment or statutory sign-off is implied.


### Group Reporting & BI — dated note translation and dividend recipient attribution — 18 December 2026

The group note schedule now emits translated amounts and rate evidence from source-level records. AR/AP open items are translated in their invoice currency at the reporting-date closing rate. Share capital, segment activity and intercompany transaction disclosures use dated transaction rates. FIFO inventory uses remaining cost-layer receipt dates; AVCO reconstructs a rolling weighted-average translated value from the complete dated receipt/issue history and is accepted only when quantity and value reconcile to the inventory register. PPE cost-model balances use acquisition-date rates; revalued balances use the latest fair-value measurement-date rate, with subsequent depreciation translated at its own posting dates. The translated PPE carrying amount is accepted only when the derived functional amount reconciles to the fixed-asset register. Rate evidence includes the selected effective date, quote, applied rate, inverse status, manual override and source reference. Missing FX, unsupported inventory methods, incomplete movement history and source-register differences remain explicit exceptions and prevent the notes pack from being marked translated/complete.

Dividend declarations now persist `RecipientClassification` (`Unclassified`, `ParentOwners`, `NonControllingInterests`, `IntraGroupCompany`) and optional recipient company identity, with a migration and authenticated classification endpoint. Parent-owner and NCI distributions are translated at declaration-date rates and separately presented. NCI-only distributions include an ownership-based reallocation between parent owners and NCI, preserving total group equity. Attribution requires a matching posted declaration journal on the declaration date. Intra-group distributions are eliminated only when a journal-linked matched intercompany transaction agrees on recipient, date, amount and currency; otherwise the group equity schedule reports an exception and does not silently eliminate it. The API regression now covers the parent-owner and NCI cases, missing journal evidence, unmatched intra-group distribution, cross-tenant recipient rejection and dated EUR share-capital note translation.

**Verification boundary:** the new tests are committed, but the current exact-head workflow must pass before they are recorded as accepted. This increment does not complete all framework-specific disclosures, qualitative note review, statutory presentation or independent accounting review. PR #141 remains draft/open/unmerged; live production RLS/recovery, approvals and deployment gates remain separate.


## Reporting & BI and Group module status — exact-head remediation — 18 December 2026

**Affected module/workspaces:** Reporting & BI, Group Consolidation, General Ledger reporting integration, and the reporting/export permission boundary. PR #141 combines the reporting reconciliation branch (PR #140) with the group statement-pack increment; do not merge the stacked PRs separately.

### Implemented in the current candidate
- Group-level consolidated position, profit-or-loss, direct-method cash flow, changes in equity and entity note schedules.
- Transaction-date FX for cash movements and dividends; measurement-date/transaction-date FX evidence for supported group note schedules.
- Intercompany cash-settlement elimination with duplicate-pair handling and fail-closed mismatches.
- Parent-owner/NCI profit and CTA attribution, dividend recipient classification, and matched intra-group dividend elimination.
- Five-statement reconciliation and PDF/XLSX export endpoints with report fingerprint and DRAFT status where exceptions remain.
- Authenticated API and Playwright acceptance for group reports and export permissions.

### Exact-head test correction
Workflow [#50247719054](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50247719054) ran on head `7cff5122fe322d284f926124b61ba7bb19c4c5ca`. Migration/hardening and frontend build/unit checks passed; backend had 732/733 tests pass and browser acceptance had 21/22 pass. The backend failure was an expected-value defect: NCI is 12 (20% of subsidiary post-depreciation profit of 60), not 15; parent-owner attribution remains 68. The browser failure was an array matcher defect in PDF/XLSX endpoint URL assertions; the endpoint was called and both assertions now use the correct array-element matcher. Both fixes are committed on the same feature branch. They remain unverified until the next exact-head workflow completes.

### Still open
- Exact-head rerun of all backend/PostgreSQL, migration, frontend, dependency and browser jobs.
- Durable group-pack snapshot sealing, listing and reopening (company snapshot infrastructure does not establish group snapshot persistence).
- Framework-specific group recognition/measurement, presentation and disclosure matrices, qualitative note completeness, statutory templates and independent accounting review.
- Broader actual-versus-budget/forecast, scenario and dimension drill-down, plus full subledger-to-GL source coverage.
- Live production tenant/RLS/runtime-role and recovery evidence, approvals and deployment gates.

This is an implementation candidate, not a completed statutory reporting module or framework certification. PR #141 remains draft/open/unmerged pending exact-head green CI.


### Group and Reporting & BI — immutable group snapshot increment (18 December 2026)
The Group workspace now includes root-scoped immutable five-statement snapshot issuance, frozen group membership, hash-verified listing/retrieval and snapshot-based PDF/XLSX exports. The frontend exposes the lifecycle controls. PostgreSQL tests cover append-only protection and group-root isolation; authenticated API tests cover snapshot lifecycle and independent export permission. These are newly added acceptance tests and remain pending the exact-head CI result. The module remains an implementation candidate, not a certified reporting product: prepared/reviewed/approved/published issuance states, independent framework-specific accounting and disclosure matrices, broader subledger bridges, complete production recovery/security evidence and independent accounting review remain open.

Control refinement: snapshot sealing and group hierarchy changes now share the tenant-scoped group-tree transaction lock; sealing captures the report and member-company list within that transaction. Both seal and saved-snapshot exports require `reports.export` plus group-read, and the UI hides those actions without export permission. Exact-head CI remains the verification gate.

The group snapshot PostgreSQL test now changes the subsidiary hierarchy after sealing and verifies the saved member-company list and report JSON remain unchanged. This verifies the frozen scope is historical evidence rather than a live reference to the current group tree.


### Group and Reporting & BI — follow-up controls (18 December 2026)
- Added cross-tenant group-snapshot retrieval/list isolation acceptance alongside same-tenant separate-group isolation.
- Corrected migration rollback protection so any existing reporting snapshot family, including group snapshots, blocks removal of the append-only trigger.
- Added reconciliation-derived issue status to company full-statement snapshots and PDF/XLSX metadata: DRAFT when reconciliation exceptions exist; RECONCILED — subject to approval when checks pass.
- Fixed the browser test's strict-locator ambiguity for a hash intentionally shown in both the saved list and reopened snapshot.

Exact-head verification is still required. The status label is not an approval or publication state. Remaining work includes controlled prepared/reviewed/approved/published issuance with maker-checker separation, framework-specific recognition/measurement and disclosure engines, qualitative statutory notes, source-subledger coverage and independent accounting review.

## Group and Reporting & BI engineering cycle — 18 December 2026

Added immutable report issuance events and maker-checker API/UI for both company and group snapshots, with distinct preparer/reviewer/approver/publisher identities, append-only database protection and hash chaining. Approval and publication are blocked until reconciliations, effective-dated policy coverage and disclosure requirements are satisfied.

Added framework accounting-policy configuration for IFRS, IFRS for SMEs, US GAAP and IPSAS, with effective dates, versions, source references, separate recognition/measurement/presentation/disclosure policy fields, and controlled PAAB local overrides. The separate Zimbabwe adoption register records S.I. 137 of 2026 and local-pronouncement precedence. The registry is not a complete accounting engine: all topic-level executable recognition/measurement, presentation and disclosure coverage remains incomplete and release-blocking.

Added group qualitative disclosure templates/checklist, posted-GL dimension drill-down for cost centre/segment/fund centre/grant, and AR/AP reconciliation cut-off/source-posting corrections. Other historical source bridges and management budget/forecast/scenario integration remain outstanding.

Production Neon read-only inspection: PostgreSQL 18.7; latest deployed migration 20261213110000_VersionDeploymentProfileApplications; 163/164 public tables have RLS enabled/forced (the only exception is PostGIS spatial_ref_sys); runtime apex_app is not privileged and has no BYPASSRLS. Production branch is unprotected (branch protection is not available on the current Free plan), IP allow-list is empty, public connections are allowed, organisation MFA enforcement is off, PITR history is six hours and only one manual snapshot from 9 Dec is listed. The existing restore branch is stale (five migrations, no RLS), so current recovery has not been proven. No production configuration, data or credentials were changed.

Exact-head CI, executable framework engines, all remaining subledger bridges, independent accounting review and current-production backup/restore and security sign-off remain release gates. No certification, merge or production deployment is claimed.


### Budget performance and scenario analysis — 18 December 2026
- Added a Reporting & BI budget-performance facade over the existing approved Public Sector Budget Allocation, Grant Budget and Project budget services. The API preserves the basis of each source: public-sector fiscal-year approved allocation vs posted GL actual; grant-to-date budget vs grant-tagged posted GL actual; project-to-date budget vs approved timesheet billable value (not ledger cost).
- Added an assumption-driven management scenario API and Reporting & BI screen. It uses the trailing three calendar months of posted GL income/expense as a baseline and compounds user-supplied monthly growth assumptions for up to 24 months. It is explicitly not an approved budget, statistical forecast, full cash forecast or accounting measurement.
- Reconciliation now blocks historical inventory, fixed-asset and bank reconciliations when only current-position registers are available. Payroll reconciliation is restricted to same-company posted payroll journals and periods on or before the as-of month.
- Still required: periodised commercial/NGO budgets, approved forecast versions, dimension-level budget/actual comparisons, quantified variance explanations, seasonal/backlog/capacity/working-capital/FX assumptions and complete historical inventory/fixed-asset/bank source snapshots. Historical payroll liabilities, PAYE/NSSA, tax, projects, grants and public-sector commitment bridges need dedicated control-account acceptance.

## Reporting & BI / Group status refresh — 18 December 2026

Implemented on the active branch:
- Group report issuance: immutable Prepared/Reviewed/Approved/Published lifecycle, hash-chain integrity, distinct actor IDs, separate permissions, API/browser controls, snapshot reopening and PDF/XLSX exports.
- Framework requirements: four-framework topic matrix, effective-dated policy register, recognition/measurement/presentation/disclosure policy fields and separate Zimbabwe PAAB override precedence.
- Management reporting: budget-performance facade, user-assumption GL scenario analysis and posted-GL dimension drill-down for branch, cost centre, segment, fund centre and grant.
- Review readiness: new group independent accounting review checklist.

Still not complete:
- Framework-specific executable recognition/measurement, presentation and disclosure engines; coverage flags remain false.
- Periodised commercial/NGO budgets, approved forecast baselines, richer scenario drivers and dimension-level budget/actual.
- Subledger-to-GL bridges beyond AP/AR/inventory/fixed assets/payroll/bank and invoice VAT/WHT tax control accounts; PAYE/NSSA/AIDS Levy payroll-to-GL reconciliation is now implemented; filing/payment evidence, withholding filing liabilities, procurement/manufacturing, grants, projects and public-sector commitments require complete source-to-control-account schedules.
- Independent accounting review by a qualified person; the checklist is not sign-off.

Production Neon evidence (read-only, 18 December 2026):
Production is on PostgreSQL 18 with 66 migrations through 20261213110000_VersionDeploymentProfileApplications; active branch inventory has 69 migration IDs. 163/164 public tables have RLS enabled and forced; spatial_ref_sys is the exception. apex_app is a non-owner, non-superuser login with no BYPASSRLS, CREATEROLE, CREATEDB, replication or role memberships. Two forced-RLS tables (ApexRlsContextSigningKeys, __EFMigrationsHistory) have no explicit policies and are not granted to the runtime role. Production branch is unprotected, IP allowlist is empty, public connections are enabled, automatic snapshot schedule is empty, only one manual snapshot is listed and PITR history is six hours. Management-session SSL inspection is not application TLS proof. No production settings or data were changed.

No merge, deployment, independent review or accounting-framework compliance certification is claimed by this update.

### Periodised grant budget reporting — 18 December 2026
Implemented a grant reporting operation for a caller-selected calendar period. It sums monthly grant budget rows for overlapping selected months and posted/reversed GL actuals tagged to that grant within the same company/date range. Annual budgets are included only for a full calendar-year request and are not prorated for partial-year reporting. Accounts with excluded annual budgets remain visible and the report explicitly marks non-comparable periods. Added PostgreSQL acceptance tests for monthly budget/actual matching and annual budget non-proration. Exact-head CI and authenticated API negative-case acceptance are still pending.

### Payroll statutory liability bridge — 18 December 2026
Added `PayrollStatutory` to the subledger reconciliation areas. The service rebuilds PAYE, combined employee/employer NSSA and AIDS Levy from posted payroll detail and matches each amount to its exact posted Payroll journal liability line, validating account ownership/type, source currency, FX and base amount. Draft/unposted payroll runs and missing/duplicate or invalid posted journal legs block reconciliation; no payroll activity is a valid zero-activity period. PostgreSQL acceptance tests cover matched balances and a deliberate PAYE discrepancy. Exact-head CI and authenticated HTTP/browser acceptance remain pending. Filing acknowledgements and payment evidence are not yet reconciled to these liabilities.

### Production Neon recovery evidence — 18 December 2026
The production-derived encrypted backup, isolated restore, full 69-migration rehearsal, RLS hardening, runtime-role verification, signed RLS context validation, forged-bypass rejection and post-rehearsal API health check all passed in workflow [#50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455). Measured RPO sample: 59 seconds; measured end-to-end restore-to-API-ready RTO sample: 79 seconds. The production database was not modified. PITR restore is still unverified; production branch protection, IP allowlisting, live application TLS evidence, review of forced-RLS tables without policies and independent signed approval remain release gates. See `docs/release-evidence/production-neon-security-recovery-assessment-2026-12-18.md`.

## Production recovery and matrix evidence — 18 December 2026

- Production-derived encrypted logical-backup restore and migration rehearsal run 50306301455 passed on the active branch: 69 migrations, 163 RLS-enabled/forced tables, 161 tenant policies, restricted runtime role, signed RLS context, forged-bypass denial and API health HTTP 200. Measured backup-age RPO 59 seconds; restore-to-API-readiness RTO 79 seconds. Production data/settings were not changed.
- PITR remains unverified; six-hour history is available but was not exercised. Production public connections remain enabled, IP allowlist empty, branch unprotected and application TLS unproven.
- Framework matrix expanded across IFRS, IFRS for SMEs, US GAAP and IPSAS to include specialist share-based payment, held-for-sale/discontinued operations, insurance, EPS, interim, hyperinflation, extractive and social-benefit topics. No-equivalent cases are explicit; executable engines and independent review remain open.
- Evidence: docs/release-evidence/neon-production-recovery-2026-12-18.md and the accompanying recovery/migration JSON records.


### Project GL bridge — 18 December 2026
Added GET /api/v1/reports/budget-performance/projects/{projectId}/gl-bridge. It compares project budget to posted/reversed expense GL activity only when the cost centre is exclusive to one project in the company. Shared/unassigned cost centres are explicitly non-comparable; timesheet billable value remains a separate operational amount. This avoids presenting shared cost-centre activity as project-specific cost without a journal-line ProjectId. Backend/PostgreSQL and authenticated API acceptance on the exact head remain pending.

### Commercial planning and subledger bridge gaps — 18 December 2026
Commercial periodised budget versioning and maker-checker approval, approved forecast versioning and scenario governance, common commercial/NGO dimension reporting, procurement PO/receipt/AP/commitment-to-GL reconciliation, manufacturing WIP/material/labour/overhead bridges, and full public-sector budget execution-to-GL reconciliation remain open. Existing IPSAS 24 budget versions are not a substitute for commercial budget versions. Existing posted-GL management scenarios are not approved forecasts. Framework policy registers and matrices are configuration/reference controls, not executable IFRS, IFRS for SMEs, US GAAP or IPSAS accounting engines.


### Exact-head follow-up — grant budget and payroll fixture corrections — 18 December 2026
The previous backend run exposed a partial-year grant test that expected an annual budget account row to remain visible even though its amount is excluded from the selected partial period. The reporting service now retains that account/dimension row with zero included budget and keeps the report non-comparable; it does not prorate the annual amount. A payroll statutory mismatch test also edited a posted journal line, contrary to the ledger immutability invariant. The fixture now creates a separate balanced posted adjustment journal to produce the deliberate PAYE mismatch. These corrections, the project GL bridge and its shared/unassigned-cost-centre negative test, and the 70-ID migration inventory correction all require a fresh exact-head CI run. No pass is claimed.


### Project attribution, procurement and manufacturing bridge — 18 December 2026
Direct ProjectId attribution now flows from project-linked journal lines and work orders through production inventory issues/receipts, purchase-order goods receipts and PO-linked AP invoices. The project GL bridge reads direct project expense lines, with exclusive-cost-centre fallback for legacy journals. Added PostgreSQL acceptance for direct GL project reporting, project-tagged GRN journals and AP invoice expense journals. Exact-head verification pending.

### Remaining acceptance boundaries
Payroll-to-project cost allocations, labour/overhead source-to-GL evidence, no-double-absorption, project commitment/payment/reversal ledger, WIP roll-forward and full project cost closeout remain open. Existing manufacturing WIP/finished-goods postings use material costs and entered labour/overhead, but those conversion-cost inputs are not yet independently sourced from payroll/overhead journals. Existing public-sector commitment and IPSAS 24 source reconciliation flows need broader statutory-classification and end-to-end acceptance. Four-framework executable accounting treatments and independent compliance review remain outstanding.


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


### 18 December 2026 — group PPE and AP reversal verification corrections
- Group reporting: corrected the PPE note builder's subsidiary data access so its category, asset, revaluation and depreciation schedules use the controlled group scope with explicit legal-entity predicates. The authenticated API regression now checks that the derived PPE closing carrying value reconciles to the source note schedule and translates to EUR 110 / USD 165 for the seeded revalued asset.
- Public-sector/AP reversal: corrected the database-trigger ordering by persisting the commitment aggregate compensation (including reopening a fully realised commitment) before appending the negative RealisationReversed ledger event, all within the same transaction. This preserves append-only evidence and lets the trigger compare the event to the persisted active commitment state.
- Both changes are awaiting the complete exact-head CI pipeline. The branch remains unmerged and production certification is not implied.
undefined

### 18 December 2026 — final authenticated reporting acceptance correction
The 794/795 backend run isolated one remaining issue to test identity fixtures for report issuance and accounting-policy maker-checker workflows. Signed tokens must match active database users, the exact persisted role name and the complete permission set; the fixture now seeds each independent actor and uses dedicated least-privilege group-reader and financial-reader roles for denial cases. The tenant membership validator and production authorization path are unchanged. A new full exact-head run is required.


### 18 December 2026 — framework coverage acceptance follow-up
The latest backend run passed 794/795 tests; the sole remaining failure was an obsolete expected label for a configured-but-not-linked revenue accounting treatment. The test now matches the service's current “Policy configured — executable accounting treatment not yet linked” status and continues to assert incomplete framework and engine coverage. Final exact-head CI is pending.


### 19 December 2026 — AP invoice reversal cross-module safeguard
PR #142 now prevents reversal of an unpaid posted AP invoice when its purchase order has an append-only certified procurement payment milestone for that invoice. The guard reads procurement lifecycle certification evidence and fails closed rather than leaving a valid certification attached to a reversed invoice. An independently authorised certification-withdrawal workflow is not implemented by this change and remains a separately tracked procurement capability. PostgreSQL integration regression coverage now verifies the pre-certification and certified rejection paths. Exact-head full CI is still pending; the PR is not merge-ready on this evidence alone.


### 19 December 2026 — exact-head reporting FX acceptance correction
The full #142 pipeline reached 794/795 backend tests; frontend/browser and migration/security/recovery jobs passed. The sole failure was an obsolete assertion in the inherited Reporting & BI authenticated API test: the group-note translator identifies an intra-group disclosure by its stable schedule, source currency and effective date, while the test expected the human-readable transaction description (the service intentionally uses the transaction ID as the translated record description). The assertion now selects the CHF intra-group transaction disclosure by schedule, CHF currency and 10 January 2026 effective date, while retaining the expected translated amount and CHF rate-source evidence checks. This changes the test selector only, not accounting calculations or tenant controls. Correction commit: 6ddc69709bb772e363a1dbf04fd83730ae5d2526. A new exact-head full pipeline is required; PR #142 remains unmerged until it passes.


### 19 December 2026 — Reporting & BI snapshot retrieval response correction
The full-statement snapshot GET endpoint now exposes the persisted issue status at the response root, matching the create endpoint and preserving the sealed report JSON/hash. This addresses the authenticated API regression found during PR #142 exact-head verification. Acceptance remains pending a complete green exact-head pipeline.


### Reporting & BI continuation — group note aggregation (19 December 2026)
- Added group presentation totals for translated note schedules, while retaining entity-level translated rows as the audit trail.
- Added PostgreSQL acceptance assertions for PPE movement aggregation and source detail.
- Exact-head CI is pending; do not treat this increment as complete or mergeable until all PR #141 checks pass.


### Reporting & BI continuation — 19 December 2026
- Project source-to-ledger now validates exact full-journal reversals of timesheet labour allocations; PostgreSQL positive acceptance added.
- Consolidated group note presentation now aggregates by schedule/caption while retaining entity-level translated evidence.
- Management scenario reporting now exposes same-company posted-GL account-level actuals and source journal/line counts, with reconciliation assertions.
- Exact-head verification is pending; no completion or mergeability claim until all PR #141 CI gates pass.


### Reporting & BI continuation — reversal and monthly drilldown (19 December 2026)
- Strengthened payroll statutory and project labour source reversal acceptance to reject amount-matching but currency-mismatched journals.
- Added monthly GL account breakdowns to management scenario actuals, with month-to-account reconciliation assertions.
- Exact-head CI remains required; these increments do not close the remaining Reporting & BI workstream.

### Reporting & BI continuation — group accounting-policy comparison and disclosure evidence (19 December 2026)
- Added effective-dated group policy comparison across the parent and active subsidiaries, with topic-level missing-policy and semantic-divergence reporting.
- Exposed the comparison through the authenticated reporting API with explicit group-consolidation read permission.
- Tightened framework disclosure evidence validation to reject empty/blank schedule payloads and added negative acceptance cases.
- Exact-head verification is pending. Cross-jurisdiction policy comparison, approved group-policy exception governance, full framework disclosure engines and independent accounting review remain outstanding.

### Reporting & BI continuation — executable disclosure schemas and group policy workspace (19 December 2026)
- Framework policy templates now support disclosure-code-specific required schedule fields; statement-pack execution validates those fields against the supplied evidence schedules and rejects empty/blank content.
- Added the group accounting-policy consistency API and Group workspace tab, including topic-level missing/divergent policy reporting.
- Added PostgreSQL, authenticated API and Playwright coverage for the new controls.
- Exact-head verification remains pending. Cross-jurisdiction group policy harmonisation, group exception approval, complete subledger-derived disclosure schedules and independent accounting validation remain outstanding.


### Reporting & BI — group framework policy carried into consolidated pack (20 December 2026)
- Integrated effective group accounting-policy consistency into group statement-pack retrieval, sealing and current exports when framework/jurisdiction context is supplied. The Group workspace now passes context and shows policy configuration/divergence status within the pack.
- Hardened framework disclosure template parsing to reject empty or malformed required statement/disclosure code lists rather than silently filtering invalid entries.
- Expanded management scenario negative acceptance for draft, year-end, out-of-period and other-company ledger activity; corrected signed consolidated comparative profit movement acceptance.
- Added tax credit-note VAT reconciliation lifecycle acceptance for manual offsets and effective-date-aware reversals.
- Exact-head CI remains pending. This does not close Reporting & BI: cross-jurisdiction policy exception governance, source-derived disclosure schedules, approved-budget-integrated scenarios, complete source-to-ledger lifecycle coverage and independent framework review remain open.
