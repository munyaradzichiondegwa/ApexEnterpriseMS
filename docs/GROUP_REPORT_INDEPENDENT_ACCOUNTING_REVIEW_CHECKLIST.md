# Group financial report — independent accounting review checklist

**Status:** Review preparation document. No independent accounting opinion, statutory approval or framework certification has been issued by this document.

**Purpose:** provide a reproducible evidence pack for a suitably qualified reviewer who is independent of the preparer, reviewer, approver and publisher recorded in ApexERP's report-issuance trail.

## 1. Reviewer independence and competence

Before substantive review, record:
- Reviewer name, professional designation, membership/registration number and current good standing.
- Firm/employer and engagement reference.
- Relevant experience with group consolidations, foreign-currency translation, the selected accounting framework and the reporting jurisdiction.
- Independence declaration, conflicts identified and safeguards applied.
- Confirmation that the reviewer did not prepare the snapshot, perform the first-line review, approve it or publish it.
- Scope, materiality, reporting period, entities in the consolidation perimeter and any agreed exclusions.

Do not proceed where independence, competence, access to evidence or scope is unresolved.

## 2. Immutable report and issuance evidence

- [ ] Open the saved group snapshot by its SHA-256 hash and confirm its period, presentation currency and frozen entity list.
- [ ] Recompute/verify the snapshot hash and verify every issuance-event hash and previous-event link.
- [ ] Confirm the sequence is Prepared → Reviewed → Approved → Published with four distinct authenticated actor IDs.
- [ ] Confirm the review note, approval rationale and publication authority reference are present and adequate.
- [ ] Confirm no event, source statement, note schedule or exported PDF/XLSX has changed after sealing.
- [ ] Reopen the snapshot and independently reproduce the PDF and XLSX outputs.
- [ ] Confirm access is restricted to the authorised tenant, group and permissions; test cross-company and cross-tenant denials.

## 3. Consolidation perimeter and reporting basis

- [ ] Verify the parent and subsidiary list against legal ownership/control evidence and the approved group structure.
- [ ] Assess control, joint control, significant influence, non-controlling interests and any exclusions.
- [ ] Confirm reporting dates and period alignment for every entity; investigate every exception.
- [ ] Confirm functional currency, presentation currency, accounting framework, jurisdiction and effective standard edition per entity and period.
- [ ] Confirm consistent accounting policies or approved adjustments for differences.
- [ ] Review acquisitions, disposals, changes in ownership and any change in control during the period.

## 4. Foreign currency translation

- [ ] Inspect the approved exchange-rate source, direction, effective date, quote and source reference for each rate.
- [ ] Confirm transaction-date rates for income/expense and transaction-specific movements where required.
- [ ] Confirm closing rates for assets and liabilities and historical rates for equity components where required by the selected framework.
- [ ] Reperform the translation of material entity balances and note schedules, including opening balances at opening rates and each controlled schedule movement at its evidenced transaction-date rate.
- [ ] Verify foreign-currency translation reserve movements and attribution between parent owners and NCI.
- [ ] Confirm missing, future-dated, stale, inverse-only or otherwise unsupported rates remain exceptions and are not silently substituted.

## 5. Intercompany balances and transactions

- [ ] Obtain reciprocal counterparty confirmations or equivalent independently verifiable evidence.
- [ ] Match intercompany receivables/payables by entity, counterparty, currency, period and source document.
- [ ] Match income/expense and cash-flow transactions using linked source and mirror journal evidence.
- [ ] Reperform elimination amounts at the appropriate rate and verify no duplicate elimination.
- [ ] Investigate orphaned, unmatched, disputed, timing-difference and cross-currency balances.
- [ ] Confirm unrealised profit, inventory and fixed-asset transactions are identified and treated under the selected framework.

## 6. Group statements and reconciliations

- [ ] Reconcile consolidated financial position to entity trial balances and consolidation adjustments.
- [ ] Reperform consolidated profit or loss and attribution to parent owners and NCI.
- [ ] Reperform consolidated cash flows, including cash-equivalent definition, intercompany cash elimination and FX effect.
- [ ] Reperform changes in equity, dividends and NCI movements from journal-linked evidence.
- [ ] Confirm all cross-statement reconciliations and arithmetic; investigate every numerical and qualitative exception.
- [ ] Confirm no unsupported equity movement, dividend classification or source schedule is treated as reconciled.

## 7. Notes and framework-specific disclosures

- [ ] Review each required note for the selected framework, edition, jurisdiction and reporting period.
- [ ] Verify note schedules agree to the underlying ledger, subledger and source evidence, including explicit account mappings and movement-level reconciliations for controlled lease, tax, actuarial-benefit and fair-value schedules.
- [ ] Assess related parties, segments, commitments, contingencies, subsequent events, financial instruments, tax, leases, employee benefits, impairment and other material disclosures as applicable.
- [ ] Confirm applicability decisions are documented for conditional disclosures.
- [ ] Confirm any missing note, unvalidated disclosure template or unsupported translation blocks approval/publication.
- [ ] Verify that no framework is represented as compliant merely because a profile or policy rule is published.

## 8. Subledger-to-GL and management-reporting evidence

- [ ] Review AP, AR, cash/bank, inventory, fixed assets and payroll bridges for the selected period and configured control accounts.
- [ ] Review tax, grants, projects and public-sector schedules separately where material; do not treat operational budget figures as GL actuals.
- [ ] Verify source populations are period-aligned, company-scoped, posted and traceable to journal lines.
- [ ] Inspect budget/actual and forecast bases, approved versions, assumptions, dimensions and variance explanations.
- [ ] Confirm unsupported historical source reconstruction is reported as a limitation rather than presented as a reconciled balance.

## 9. Findings and conclusion

Record each finding with:
- Finding ID, severity, affected entity/account/note, framework reference and reporting period.
- Evidence reviewed, amount or qualitative impact, root cause and proposed correction.
- Responsible owner, due date, remediation evidence and independent retest outcome.
- Whether the finding blocks approval or publication.

Reviewer conclusion (select and document one):
- [ ] No material exceptions identified within the agreed scope.
- [ ] Exceptions identified; report may proceed only after specified corrections and independent retest.
- [ ] Material unresolved exceptions; approval/publication must remain blocked.
- [ ] Unable to conclude because evidence, scope, independence or competence is insufficient.

## 10. Sign-off record

| Field | Reviewer completion |
|---|---|
| Reviewer / professional designation | |
| Firm / engagement reference | |
| Independence declaration and date | |
| Framework / edition / jurisdiction | |
| Group / entities / period | |
| Snapshot SHA-256 | |
| Issuance event-chain verification | |
| Findings register reference | |
| Conclusion and limitations | |
| Signature / date | |

**Release boundary:** ApexERP's automated maker-checker workflow proves system-enforced actor separation and immutable event history. It does not establish reviewer qualification, independence, audit evidence sufficiency, accounting judgement or a statutory audit opinion. A human reviewer must complete and sign this checklist before the report can be described as independently reviewed.
