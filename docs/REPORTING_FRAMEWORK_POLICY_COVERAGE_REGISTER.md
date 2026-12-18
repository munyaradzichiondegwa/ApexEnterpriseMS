# Framework accounting policy and PAAB adoption register

**Engineering baseline:** Reporting & BI / Group branch, 18 December 2026.  
**Purpose:** Keep framework selection, entity accounting-policy configuration, local statutory adoption, executable accounting engines and disclosure evidence separate. This register is not a compliance certificate and does not reproduce proprietary standard text.

## Framework selection and effective editions

| Framework code | Authoritative source | Version/effective-date control | Current engineering boundary |
|---|---|---|---|
| IFRS | IFRS Foundation / IASB | Standards and amendments must be selected as at the reporting date. IFRS 18 applies for annual periods beginning on or after 1 January 2027; earlier application is permitted. | Existing statement, consolidation, IFRS 18 MPM, cash-flow, FX, ECL, PPE and inventory functionality is partial by topic. It is not a complete IFRS recognition/measurement/presentation/disclosure engine. |
| IFRS_FOR_SME | IFRS Foundation / IASB | Third edition issued February 2025; effective for periods beginning on or after 1 January 2027, with early application permitted. November 2026 amendments include the consolidation exception for eligible investment-entity-parent structures and are effective from 1 January 2027. | Separate policy versioning is required for the 2015 edition, 2025 third edition and November 2026 amendments. Do not infer public-accountability eligibility or local adoption from the framework selector. |
| US_GAAP | FASB Accounting Standards Codification (ASC) | Use effective ASC topics and applicable ASUs by reporting date; ASC is the authoritative source of US GAAP for nongovernmental entities, subject to SEC requirements where applicable. | The policy register can store ASC topic references and entity policy decisions. This is not a US GAAP accounting engine or SEC reporting solution. |
| IPSAS_ACCRUAL | IPSASB | Select the relevant IPSAS edition and effective pronouncements by reporting date. The 2026 Handbook contains the complete suite published as at 31 January 2026 and was published on 17 August 2026. | Existing IPSAS 24 budget comparison, public-sector cashbook and other public-sector capabilities are partial. IPSAS 45/46 and other new/updated pronouncements require topic-by-topic policy and engine verification. |
| IPSAS_CASH | IPSASB Cash Basis IPSAS | Record the effective Cash Basis IPSAS edition and any applicable transition/implementation basis separately from accrual IPSAS. | Existing modified-cash mappings and recognition ledger are not proof of full Cash Basis IPSAS compliance. |

### Official source references

- IFRS 18 — Presentation and Disclosure in Financial Statements: https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/
- IFRS for SMEs third edition and current edition status: https://www.ifrs.org/issued-standards/ifrs-for-smes/
- IFRS for SMEs December 2026 update, including the consolidation-exception amendment: https://www.ifrs.org/supporting-implementation/2015-ifrs-for-smes-supporting-materials/sme-updates/2026/december-2026-ifrs-for-smes-accounting-standard-update/
- IPSASB 2026 Handbook: https://www.ipsasb.org/publications/2026-handbook-international-public-sector-accounting-standards-board-pronouncements
- FASB standards and ASC authority: https://fasb.org/Page/PageContent?PageId=/staticpages/standards.html
- Zimbabwe S.I. 137 of 2026: https://paab.org.zw/wp-content/uploads/2026/09/SI-137-OF-2026.pdf

## Zimbabwe PAAB adoption boundary

The PAAB adoption register is deliberately separate from the entity's selected accounting framework.

S.I. 137 of 2026 prescribes standards issued by:
- IASB: IFRS Accounting Standards and IFRS for SMEs Accounting Standard.
- ISSB: IFRS Sustainability Disclosure Standards and other standards formally adopted by ISSB.
- IPSASB: International Public Sector Accounting Standards.
- IAESB: International Education Standards.
- IAASB: International Standards on Auditing and related assurance pronouncements.
- IESBA: International Code of Ethics and Independence Standards.

Section 4 permits PAAB to adopt, adapt or revise standards by Government Gazette notice. A local PAAB pronouncement issued through Gazette notice takes precedence over an inconsistent international standard to the extent of the inconsistency. The system must therefore:
1. Keep the selected accounting framework (IFRS, IFRS for SMEs, US GAAP, IPSAS accrual or IPSAS cash) separate from the PAAB adoption register.
2. Store the precise local Gazette instrument, PAAB pronouncement reference, affected standard/topic, effective dates and official source.
3. Apply a local override only where a published PAAB pronouncement is effective for the reporting date and only to the extent of the inconsistency.
4. Never infer a PAAB local override merely because the entity is in Zimbabwe.
5. Keep ISSB sustainability disclosure, IAASB audit, IESBA ethics and IAESB education requirements distinct from the accounting-framework selector and the financial-statement recognition engine.

The current implementation exposes the S.I. 137 adoption metadata and permits controlled PAAB local override policy records. Each override requires a PAAB source, the instrument reference, an exact local-pronouncement reference, independent review, approval and publication. The configured register still requires authoritative legal/accounting verification for each entity and reporting period.

## Implemented policy configuration

The FrameworkAccountingRuleService stores an effective-dated versioned policy document by company, jurisdiction, framework, topic and version. Each policy document has separate fields for:
- Recognition policy.
- Measurement policy.
- Presentation mapping/policy.
- Disclosure-template JSON.
- Standard edition, exact standard reference, effective dates, rationale and official HTTPS source.
- Local PAAB override authority/instrument/pronouncement fields where applicable.
- Draft, Reviewed, Approved and Published lifecycle with distinct preparer, reviewer, approver and publisher.

Published policy versions cannot overlap within the same framework/topic/precedence layer. Local PAAB overrides are resolved before the underlying international policy only when they are effective and published.

## Important limitation: policy configuration is not an executable accounting engine

A published narrative policy does not demonstrate that the product has implemented the corresponding recognition, measurement, presentation or disclosure algorithms. For this reason:
- PolicyConfigurationComplete means the entity has configured a published policy for each topic in the controlled catalogue.
- RecognitionMeasurementEngineComplete, PresentationEngineComplete and DisclosureTemplateEngineComplete remain false until executable topic behaviour is linked to exact acceptance tests and independently validated.
- CoverageComplete remains false and report approval/publication remains blocked.
- The product must not state “IFRS compliant”, “IFRS for SMEs compliant”, “US GAAP compliant”, “IPSAS compliant” or “PAAB certified” based only on profile metadata or policy text.

The current catalogue is a controlled starting scope, not a claim that it enumerates every disclosure or standard paragraph. Accounting specialists must validate applicability, materiality, transition, amendments, interpretations, local adoption and licensing before a topic can be marked implemented.

## Topic engine work still required

| Topic family | Required implementation evidence |
|---|---|
| Presentation and cash flows | Complete statement line mapping, subtotals, comparative and transition handling, cash classification, material policy choices and disclosure validations. |
| Consolidation | Control assessment, acquisition accounting, ownership changes, goodwill, NCI, eliminations, group policy uniformity, FX and group note disclosures. |
| Revenue | Contract identification, performance obligations, transaction price, allocation, timing, contract assets/liabilities, principal/agent and disaggregation. |
| Leases | Recognition, measurement, remeasurement, exemptions, lessor accounting, maturity and qualitative disclosures. |
| Financial instruments | Classification, measurement, impairment/ECL, hedge accounting where applicable, liquidity/credit/market risk and fair value disclosures. |
| Inventory | Cost formula, overhead allocation, NRV write-down/reversal, agricultural/production-specific requirements and historical valuation. |
| PPE and impairment | Recognition, componentisation, cost/revaluation model, depreciation, derecognition, impairment and disclosure roll-forward. |
| Provisions, tax and employee benefits | Recognition thresholds, measurement assumptions, deferred tax, current tax, defined benefit obligations and disclosures. |
| Foreign currency | Functional currency, transaction-date and closing rates, translation differences, hyperinflation and group translation. |
| Related parties, segments and subsequent events | Completeness of relationships, aggregation, segment basis, adjusting/non-adjusting events and material disclosure tests. |
| Public-sector topics | Budget/actual comparison, non-exchange revenue, transfer expenses, service concessions, heritage assets, service performance and public-sector combinations. |

## Group qualitative and statutory disclosure templates

The Group pack now exposes a per-entity checklist and consolidated-group checklist. A disclosure is linked using a stable FinancialStatementNote title prefix, for example [BASIS-OF-PREPARATION]. Required notes include basis/policies, significant judgements, estimation uncertainty, going concern, subsequent events, commitments, contingencies and related parties. Conditional notes require a recorded applicability decision; “Not applicable:” must be supported by a rationale. Group-level templates cover group composition, consolidation policies, NCI, FX translation, intercompany eliminations and dividends.

IPSAS/public-sector templates include budget comparison, non-exchange revenue, service concessions and heritage assets. Zimbabwe entities must assess the PAAB adoption/local-pronouncement note. The checklist is an evidence-completeness control, not an assertion that every listed note is required for every entity. Framework, jurisdiction and materiality assessment remains necessary.

## Release gates

1. Exact-head backend, PostgreSQL, migration, frontend, dependency and browser acceptance.
2. Topic-level executable engine tests and independent accounting review for each framework/edition/jurisdiction claimed.
3. PAAB local adoption and current Gazette pronouncement verification for Zimbabwe entities.
4. Complete group notes, statutory disclosures, source-subledger bridges and reporting-dimension reconciliation.
5. Approved production Neon security configuration, current-schema restore drill, encrypted off-provider backup, RPO/RTO and migration parity.

No certification, audit opinion or independent accounting sign-off is provided by this engineering register.
