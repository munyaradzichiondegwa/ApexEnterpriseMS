# IFRS 18 Independent Accounting Review Checklist

**Purpose:** Record an independent accounting review of ApexERP's IFRS 18 operating-expense presentation and comparative reclassification implementation before the IFRS 18 workstream is accepted as complete.

This checklist is an acceptance record, not an accounting opinion, audit report or assertion of IFRS 18 compliance. The reviewer must be independent of the configuration/preparation and software implementation work and suitably qualified to assess the entity's financial reporting under IFRS Accounting Standards.

## 1. Review scope and evidence

The reviewer should inspect, at minimum:

- The entity's approved accounting policy decision for operating-expense presentation by nature, by function, or a justified mixed basis.
- The effective-dated policy approval record, preparer/approver separation, rationale and audit trail.
- The entity's primary financial statement category classifications, including Operating, Investing, Financing, Income Taxes and Discontinued Operations where applicable.
- The account-level expense nature and function allocations, their effective dates, completeness and independent approvals.
- The posted general-ledger population, including source journal, account, period, currency, debit/credit and reversal lineage.
- The nature disclosure schedule, function presentation lines, nature-to-function reconciliation and all completeness/reconciliation exceptions.
- Both comparative reclassification bridges: the IFRS 18 profit-or-loss category/account-line bridge and the operating-expense nature/function bridge, including original/restated amounts, per-line movements, source fingerprints, subtotal arithmetic and the same sealed disclosure snapshot.
- The comparative statement pack and PDF/XLSX outputs, including whether they faithfully reproduce the approved presentation and comparative disclosures.
- The entity's transition and comparative presentation requirements for its first IFRS 18 reporting period, including any relevant elections, practical expedients or disclosures.

## 2. Accounting judgement checklist

For each item, record **Pass**, **Fail**, **Not applicable** or **Further evidence required**, with an explanation and evidence reference.

| Review area | Reviewer consideration |
|---|---|
| Entity applicability | Confirm IFRS 18 applicability, reporting period, reporting framework and entity-specific scope. |
| Main business activities | Assess whether the entity invests in assets or provides financing to customers as a main business activity and whether the required income/expense classification consequences have been appropriately considered. |
| Operating category | Confirm items are classified in the appropriate category and that the Operating category is not used as an unsupported residual. |
| Nature/function policy | Assess whether the selected presentation basis faithfully provides the most useful structured summary and is consistently applied. |
| Nature disaggregation | Confirm expense nature categories are sufficiently informative and material classes are not inappropriately aggregated. |
| Function presentation | Confirm function lines are meaningful, consistently defined and supported by documented allocation methods. |
| Mixed presentation | Where used, assess whether the combination is justified and whether nature information is provided for relevant function-presented expenses. |
| Capitalised expenditure | Verify costs capitalised under applicable standards are not presented as current-period operating expenses merely because they originated in an expense account; inspect the actual posting and supporting evidence. |
| Depreciation, amortisation and impairment | Assess classification and nature/function disclosure for these expenses, including assets and cash-generating units where relevant. |
| Reversals and corrections | Verify original and reversal entries are included once in the source population and net presentation is correct. |
| Financing and income taxes | Confirm financing and income-tax category items are excluded from operating-expense lines unless the applicable IFRS 18 requirements require otherwise. |
| Comparative information | Confirm reclassifications are based on the current-period presentation policy where required, are transparent, and reconcile to originally reported comparatives. |
| Related disclosures | Assess consistency with the complete financial statements and other applicable IFRS Accounting Standards, including relevant note disclosures. |
| Presentation integrity | Reconcile subtotals and totals to the general ledger and primary statements; inspect material differences and unclassified accounts. |
| Governance and auditability | Confirm the approved policy, mapping changes, snapshot provenance and output evidence are sufficiently controlled and traceable. |

## 3. Technical evidence reviewed

Record the exact commit, release candidate, test run and snapshot/report identifiers reviewed.

- Repository / PR: `munyaradzichiondegwa/ApexEnterpriseMS`, [PR #61](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/61)
- Application code commit tested: `98e124c53cc2ecca668fa0da558b5263d6cf0642`
- Reporting entity / company: **Reviewer to identify and confirm**
- Reporting period: **Reviewer to identify and confirm**
- Comparative period: **Reviewer to identify and confirm**
- Policy version / approval reference: **Reviewer to inspect the entity's approved policy register**
- Allocation version / approval reference: **Reviewer to inspect the entity's approved account allocations**
- Disclosure snapshot hash: **Generate from the selected company and periods after configuration**
- Comparative source fingerprints (profit-or-loss and operating-expense bridges): **Generate from the selected company and periods after configuration**
- CI run: [#48581194033 — 565 backend tests, frontend checks/build, both Playwright scenarios, migration/RLS/backup/PITR checks passed](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48581194033)
- PDF/XLSX report references: **Generate from the same selected company, periods and sealed snapshot**

## 4. Findings and required adjustments

| Ref | Finding / judgement | Severity | Required adjustment or rationale | Owner | Status |
|---|---|---|---|---|---|
| 1 | | | | | |
| 2 | | | | | |
| 3 | | | | | |

All material findings must be resolved or explicitly accepted by the reviewer before sign-off. A software test passing is not a substitute for accounting judgement.

## 5. Independent reviewer conclusion

Select one:

- [ ] Accept — no unresolved material accounting or presentation issues identified within the stated scope.
- [ ] Accept subject to listed non-material actions — actions, owners and due dates recorded above.
- [ ] Do not accept — material issues remain; IFRS 18 workstream must remain open.

**Reviewer name:**

**Professional qualification / membership:**

**Organisation / firm:**

**Independence declaration:**

**Scope limitations:**

**Conclusion and rationale:**

**Signature / approval reference:**

**Date:**

## 6. Release acceptance rule

The IFRS 18 workstream must not be marked complete or merged as an accepted IFRS 18 implementation until:

1. The current-head software verification is green.
2. Material technical findings are resolved.
3. The independent reviewer records an affirmative conclusion above, with evidence and no unresolved material issues.
4. The final approved policy and account allocations are configured for the reporting entity and effective reporting period.

This review does not provide external assurance and does not certify the entity's full financial statements.
