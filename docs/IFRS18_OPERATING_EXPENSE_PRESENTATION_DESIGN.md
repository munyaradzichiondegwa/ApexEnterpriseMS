# IFRS 18 operating-expense presentation and disclosure design

**Status: technical implementation and independent in-principle design review recorded on PR #61; target-entity configuration and evidence-based acceptance remain outstanding.**

## Implementation status on PR #61 — 10 December 2026

The implementation now includes a governed company-level policy register and UI, effective-dated account allocations, and a comparative reclassification bridge:

- Company-scoped, effective-dated company policies and expense-account allocation records with Nature, Function or Mixed basis, documented rationale, mandatory nature category, optional function line (required for Function basis), and independent approval.
- Draft creation is restricted to company expense accounts whose primary five-category IFRS 18 mapping is approved as Operating and covers the entire proposed period.
- A reporting endpoint derives expense totals from posted/reversed GL lines for the selected company and period.
- The response includes presentation lines, the nature-disclosure schedule, nature-to-presentation-line reconciliation rows, missing classifications and reconciliation differences. An explicitly selected comparative bridge retains the originally reported comparative and recalculates the same posted comparative GL population under the independently approved policy and account allocations effective in the current period, with line movements and a SHA-256 source fingerprint.

The result is included in full/comparative statement-pack responses and PDF/XLSX exports, with each selected period evaluated against its effective-dated account allocations. The comparative pack now includes both original and restated expense presentations and the per-line reclassification movement, with comparative PDF/XLSX exports carrying both periods and the bridge. Source fingerprints now include the exact posted/reversed expense journal-line population and the governing primary classifications, policy and allocations. Complete, reconciled comparative disclosures can be sealed as company-scoped snapshots. A single snapshot preserves both the IFRS 18 profit-or-loss category/account-line comparative bridge and the operating-expense nature/function bridge under one SHA-256 integrity hash; sealing requires both to be complete and reconciled, including arithmetic agreement between profit-or-loss subtotals, category totals and account-line totals. Comparative PDF/XLSX exports consume both bridges from that same verified snapshot. A PostgreSQL trigger blocks update/delete and retrieval verifies the SHA-256 payload. A company-scoped register lists the latest sealed snapshots, verifies each payload, and the Reporting & BI screen can reopen a saved snapshot with its original periods. A PostgreSQL regression also posts a capitalisation journal (asset debit, operating-expense credit) and verifies that the expense total falls by the capitalised amount and the source fingerprint changes. The technical regression now exercises every `JournalSource` enum value, including Manual, AR, AP, Payroll, Inventory, Assets, Bank, Procurement, Manufacturing, Accrual, Prepayment, Revenue, Impairment, Provision and FX revaluation; the capitalisation/reversal scenario verifies the Assets source. Same-tenant cross-company and cross-tenant snapshot isolation, browser workflow/role acceptance, negative snapshot-seal and export-control permissions, backend read/export authorization, and comparative PDF/XLSX parity are covered. The remaining release gate is independent accounting review and confirmation that the reporting entity's approved policy and effective-dated allocations are configured for its reporting period. The endpoint is not a certified statement or note. The full release gate below remains in force.

## Zimbabwean published-policy benchmark

The worked public-report reference case is **Delta Corporation Limited — Annual Report 2025**. The detailed evidence profile is maintained at [docs/reference/DELTA_CORPORATION_2025_ACCOUNTING_POLICY_BENCHMARK.md](reference/DELTA_CORPORATION_2025_ACCOUNTING_POLICY_BENCHMARK.md).

This benchmark is deliberately evidence-only. Delta's FY2025 annual report states that IFRS 18 was not yet effective and that the Group would adopt it when effective. Its FY2025 “Operating Costs” presentation is therefore not a Nature/Function/Mixed IFRS 18 election. The report does not disclose the detailed expense nature/function account allocations required to configure the IFRS 18 operating-expense feature. ApexERP must not create those allocations, a Delta customer tenant, or an approved Delta IFRS 18 policy from inference. The public policies may be used to exercise policy-note evidence, reporting-currency and measurement-basis metadata, consolidation, PPE, inventory, financial-instrument, revenue and provision documentation, while the actual IFRS 18 expense policy remains explicitly unconfigured.

The 2025 auditor's report expressed a qualified opinion (IAS 21 exchange-rate and IAS 8 prior-period correction matters, with IAS 29 consequences). The benchmark is a source of disclosed policy and governance evidence, not an unqualified compliance exemplar.

## Purpose

Complete the operating-expense presentation layer without confusing IFRS 18 profit-or-loss categories with the separate presentation of operating expenses by nature or by function. This design is an implementation contract, not a claim of IFRS compliance or an accounting policy decision for any customer.

## Accounting requirements to encode

1. Operating expenses are classified and presented by nature, by function, or using a justified mixed presentation where that provides the most useful structured summary consistent with the applicable requirements.
2. The entity's selected presentation method must be supported by an approved, documented accounting-policy judgement. The software must not infer a method from account codes, account names, industry, or a default setting.
3. Where operating expenses are presented by function, the notes must provide the required information about specified expense-by-nature amounts included in functional line items. The implementation must separately identify depreciation and amortisation, employee benefits, impairment losses and reversals, and inventory write-downs and reversals. Additional nature categories may be configured where needed.
4. The note must reconcile each required nature amount to the functional line item(s) in which it is included. The same underlying posted expense must not be counted twice in the primary statement or in note totals.
5. Expense amounts must be sourced from posted general-ledger activity for the selected legal entity and reporting period. Draft journals are excluded. Reversed entries must be treated consistently with the ledger's reversal model and the net result must reconcile to the trial balance.
6. Capitalised expenditure, discontinued operations, income tax, investing-category expenses and financing-category expenses must not be silently included in operating expenses. Their treatment must follow approved IFRS 18 presentation mappings and relevant ledger provenance.
7. Comparative information must use the comparative period's own effective policy and mappings. A change in presentation or classification must be disclosed and comparative information re-presented where required and practicable; the system must retain the original and revised presentation provenance.
8. All policies, account classifications, nature/function allocations, manual adjustments and approvals must be effective-dated, company-scoped, auditable and subject to segregation of duties. A preparer cannot approve their own work.

## Required data model

- **Presentation policy:** company, method (Nature, Function, or Mixed), effective-from/to, rationale, status, preparer, approver and approval timestamp.
- **Expense account classification:** GL account, IFRS 18 primary category, nature category, functional line, effective-from/to, rationale and approval provenance.
- **Nature disaggregation:** source account/journal-line population, required nature category, amount, functional line allocation and reconciliation status.
- **Comparative mapping:** comparative-period policy/version and any approved reclassification bridge; never overwrite the prior approved mapping.
- **Disclosure snapshot:** reporting period, source-population hash, policy/mapping versions, totals, reconciliation results and generated-at timestamp.

The existing account-to-IFRS-18-category register remains authoritative for operating/investing/financing/income-tax/discontinued-operations classification. The expense disclosure layer must consume that approved register rather than create a second independent primary-category classification.

## Validation and blocking rules

- Reject overlapping effective policies or account mappings.
- Reject unknown, inactive, non-expense, or cross-company GL accounts.
- Reject missing mappings for any in-scope operating expense account unless a separately approved and disclosed exclusion applies.
- Reject a Function policy if any required nature disaggregation is missing or cannot be reconciled.
- Reject double allocation, duplicate journal-line inclusion, unexplained differences, and totals that do not tie to the posted GL population.
- Do not silently allocate shared or mixed-purpose expenses. Require explicit approved allocation evidence and preserve the allocation basis.
- Keep source totals and adjustments separate; manual adjustments require evidence, rationale, and independent approval.
- Return an explicit incomplete/not-ready status when source coverage or reconciliation is insufficient. Never present a partial note as complete.

## API and user-interface acceptance

Provide read, draft, approve, and report endpoints under `/api/v1/reports/ifrs18`. Read access uses `reports.financial.read`; policy preparation and approval use the dedicated disclosure-management permission. Approval must be performed by a different user. The UI must show policy status, effective dates, unmapped accounts, source coverage, required nature categories, functional allocations, reconciliation differences and comparative-period changes.

The statement pack must include the primary expense presentation and the supporting note in PDF and XLSX outputs. Exports must use the same immutable reporting snapshot as the API response.

## Required automated tests

1. Nature presentation totals and sign conventions reconcile to posted GL.
2. Function presentation totals reconcile to the same GL population.
3. Each required nature disclosure reconciles to the functional lines containing it.
4. Mixed presentation does not double count expenses.
5. Draft journals are excluded; reversals net correctly; late postings invalidate or regenerate the snapshot.
6. Capitalised amounts and non-operating expense categories are excluded from operating-expense totals.
7. Missing nature classifications block a Function disclosure.
8. Effective-date boundaries and comparative periods use the correct approved versions.
9. Preparer self-approval, overlapping policies, duplicate allocations and cross-company account IDs are rejected.
10. Tenant/company isolation, permission separation and audit provenance are verified in PostgreSQL integration tests.
11. PDF/XLSX statement-pack exports contain the same reconciled values as the API snapshot.

## Release gate

This workstream is complete only after the data model, services, API, UI, exports, PostgreSQL regression tests and current-head CI all pass. Independent accounting review must confirm the selected policy and applicable disclosure interpretation. A passing software test is not an audit opinion or certification.


## Implementation verification update — 10 December 2026

The current implementation now provides:
- Company-scoped, effective-dated Nature/Function/Mixed policy drafts and account allocations with independent approval, rationale, overlap checks and audit events.
- Posted/reversed GL-line derivation for eligible expense accounts classified as Operating by the existing approved IFRS 18 primary-category register. Unmapped accounts or missing policy/allocation coverage block complete status.
- Comparative reclassification under the current period's approved policy/allocation versions, retaining the originally reported and restated comparative presentations, line movements and a SHA-256 fingerprint of the selected posted/reversed GL population and governing mappings.
- Company-scoped comparative disclosure snapshots that can only be sealed when both presentations are complete and reconciled. PostgreSQL prevents updates/deletes of snapshot rows and reads verify the payload hash.
- Comparative PDF and XLSX statement-pack exports that include both periods, the original/restated expense presentations, reclassification movements and provenance metadata. Supplying a snapshot hash uses the sealed disclosure; a period mismatch is rejected.
- PostgreSQL tests for Function-to-Nature comparative reclassification, company-isolated snapshot retrieval, rejected incomplete snapshots, immutable snapshot mutation, capitalisation credits to expense, reversal netting, PDF/XLSX export data parity and comparative read/export permission separation.

Current-head CI run #48581194033 passed: 565 backend tests, frontend type-check/tests/build, both Playwright acceptance scenarios (including PDF and Excel exports using the same sealed hash), migration drift and clean-install checks, RLS/non-owner boot, backup/restore and PITR checks.

Playwright browser acceptance covers the comparative snapshot seal/list/reopen/export lifecycle and verifies that a read-only reporting user cannot seal snapshots; both scenarios passed in current-head CI run #48581194033; the read-only scenario also verifies that export controls are hidden without `reports.export`. The PostgreSQL source-population regression exercises every `JournalSource` enum value, financing-category exclusion, capitalisation and reversal netting. Snapshot UPDATE, DELETE and protected-key takeover are rejected by PostgreSQL, while ordinary company settings remain mutable. Snapshot retrieval/listing tests cover both same-tenant cross-company and cross-tenant isolation. CI run #48581194033 passed all 565 backend tests, frontend checks/build, Playwright acceptance and migration/backup/PITR checks. Still required: independent accounting review of the entity's selected policy and disclosure interpretation, and confirmation that the entity's approved policy and effective-dated allocations are configured for the reporting period. The required reviewer evidence and sign-off template is in `docs/IFRS18_INDEPENDENT_ACCOUNTING_REVIEW_CHECKLIST.md`. These are genuine acceptance gates, not software features that can be self-certified by the implementation team. A green CI run is not an independent accounting opinion and does not establish IFRS 18 compliance.


## Main-business-activity assessment changes — IFRS 18 B41

A change in the outcome of the assessment of whether the entity invests in assets or provides financing to customers as a main business activity is applied prospectively from its effective date. Prior-period amounts are not reclassified solely because the assessment outcome changes. The reporting engine therefore preserves the comparative P&L and operating-expense presentation as originally reported when the assessment changes.

The comparative disclosure analysis separately records the effective date, the previous and current approved assessments, affected prior-period accounts and their classifications, and current-period P&L amounts classified before and after the effective date. The current-period P&L engine aggregates each effective-dated segment using the approved mapping set for that segment. Snapshot sealing is blocked when any required segment or reconciliation is incomplete. This control does not infer account classifications from the activity profile; account mappings remain explicit and independently approved.


For B41 attribution, each changed account's previously approved mapping must reference the previous approved activity-profile ID and its new mapping must reference the current approved activity-profile ID. Mapping drafts cannot be linked to a draft, expired or non-covering profile. If changed classifications are not explicitly linked to the two approved profiles, the generated affected-item schedule remains incomplete and cannot be sealed.
