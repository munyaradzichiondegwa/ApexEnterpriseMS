# IFRS 18 operating-expense presentation and disclosure design

**Status: implementation in progress on PR #61; release acceptance and independent accounting validation remain outstanding.**

## Implementation status on PR #61 — 10 December 2026

The implementation now includes a governed company-level policy register and UI, effective-dated account allocations, and a comparative reclassification bridge:

- Company-scoped, effective-dated company policies and expense-account allocation records with Nature, Function or Mixed basis, documented rationale, mandatory nature category, optional function line (required for Function basis), and independent approval.
- Draft creation is restricted to company expense accounts whose primary five-category IFRS 18 mapping is approved as Operating and covers the entire proposed period.
- A reporting endpoint derives expense totals from posted/reversed GL lines for the selected company and period.
- The response includes presentation lines, the nature-disclosure schedule, nature-to-presentation-line reconciliation rows, missing classifications and reconciliation differences. An explicitly selected comparative bridge retains the originally reported comparative and recalculates the same posted comparative GL population under the independently approved policy and account allocations effective in the current period, with line movements and a SHA-256 source fingerprint.

The result is included in full/comparative statement-pack responses and PDF/XLSX exports, with each selected period evaluated against its effective-dated account allocations. The comparative pack now includes both original and restated expense presentations and the per-line reclassification movement, with comparative PDF/XLSX exports carrying both periods and the bridge. Source fingerprints now include the exact posted/reversed expense journal-line population and the governing primary classifications, policy and allocations. Complete, reconciled comparative disclosures can be sealed as company-scoped snapshots; a PostgreSQL trigger blocks update/delete and retrieval verifies the SHA-256 payload. A company-scoped register lists the latest sealed snapshots, verifies each payload, and the Reporting & BI screen can reopen a saved snapshot with its original periods. A PostgreSQL regression also posts a capitalisation journal (asset debit, operating-expense credit) and verifies that the expense total falls by the capitalised amount and the source fingerprint changes. Remaining acceptance items are broader capitalisation provenance/source-type cases, browser-level workflow/role acceptance tests, broader negative/tenant/permission/export regression coverage and independent accounting review. The endpoint is not a certified statement or note. The full release gate below remains in force.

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
