# Reporting & BI and accounting-framework completion audit

**Audit baseline:** repository `main` at `bb6de3db12a4b91c48e1d3e5089df4df360926ff`, with the tenant/journal-line hardening changes from PR #58 as the stacked engineering base for this remediation.
**Purpose:** establish what exists, identify missing or unsafe reporting behavior, and define the implementation and acceptance boundary. This is an engineering audit, not an audit opinion, statutory certification, or assertion that the product already complies with every framework.

## Implementation update — 9 December 2026

Financial statement PDF and XLSX exports now require the dedicated `reports.export` permission rather than inheriting ordinary financial-report read access. The permission is registered in the role permission catalogue, and authorization regression tests assert that both export actions use it. Existing `reports.financial.read` remains the permission for viewing reports; role administrators must grant `reports.export` separately where export access is intended.

The reporting branch now resolves framework profiles and individual standard references using each statement pack's own reporting-period end date. The comparative pack carries separate current-period and comparative-period framework contexts. This prevents a report generated in 2027 from incorrectly applying a 2027-effective standard to a 2026 comparative period. The framework-profile starter also registers IFRS 18 as effective for annual periods beginning on or after 1 January 2027. The profile API rejects a self-declared `complete` coverage status; it accepts only `baseline-only` or `partial` until an independently validated standards-to-requirements assessment and acceptance evidence are available.

This is a period-selection and metadata control, not the complete IFRS 18 accounting implementation. A governed MPM disclosure register is now implemented: it requires a supported comparable IFRS subtotal, a quantified reconciliation that ties to the management measure, the stated management use and external communication channel, tax and non-controlling-interest effects for each reconciling item, and independent approval by a user other than the preparer. Read access is separate from disclosure preparation/approval. The MPM register is included in the full statement-pack API response and PDF/XLSX exports, including comparative packs. A first IFRS 18 profit-or-loss presentation foundation is now implemented. Company-scoped mappings explicitly classify every income/expense account as operating, investing, financing, income tax or discontinued operations; no account-name inference or default category is applied. Mapping drafts carry effective dates and a documented accounting-policy rationale; a different user must approve each mapping. Overlapping periods are rejected, and statements only use approved classifications that cover the entire reporting period. Legacy direct mappings are retained as review-required rather than treated as approved. The API calculates operating profit or loss, profit or loss before financing and income taxes, profit or loss before income taxes, profit or loss from continuing operations and total profit or loss from posted journal activity in the company's functional currency. Missing, draft, legacy-unreviewed or period-incomplete classifications are surfaced and prevent a complete-mapping status. Mapping preparation and approval require `reports.disclosures.manage`; mapping reads and presentation reads require `reports.financial.read`. The presentation is included in full/comparative statement-pack responses and PDF/XLSX exports. This is a classification and subtotal foundation, not a validated IFRS 18 presentation: category judgement for unusual/main-business activities, aggregation/disaggregation, required line items, complete MPM assessment and disclosures, retrospective comparative restatement, transition disclosures and full IFRS 18 validation remain outstanding. The main-business-activity assessment is now a separate company-scoped, effective-dated governance register. It requires explicit yes/no declarations for whether investing in assets and/or providing financing to customers is a main business activity, a rationale for each declaration and evidence references for affirmative declarations, and separates preparation from independent approval. Overlapping draft/approved periods are blocked and lifecycle events are audited. The profit-or-loss presentation response includes only an independently approved profile covering the entire reporting period and reports explicitly when no such profile exists. The profile is contextual input to entity-specific classification judgement; it does not infer or alter account categories. This closes the profile-governance foundation only; independent accounting review must still validate the entity's assessment and each resulting classification. The same boundary applies to IFRS for SMEs, US GAAP and IPSAS: a published framework profile is not a recognition/measurement engine.

The existing repository already contains IPSAS 24 budget-comparison workflows, statutory-pack governance, consolidation FX translation and intercompany reconciliation services, plus PostgreSQL integration tests for several of those paths. Their existence does not establish completion of all applicable legal reporting requirements or a successful current-branch acceptance run.

**Current implementation status:** period-end framework resolution and the IFRS 18 effective-date reference are implemented. IFRS 18 MPM reconciliation/approval, explicit profit-or-loss category mapping/subtotal foundations, and effective-dated main-business-activity declarations with evidence references and independent approval are implemented, with company scoping and regression tests. A limited short-term cash forecast and basic PDF/XLSX statement-pack export foundation are implemented. Full framework accounting engines, complete disclosures, budget/scenario forecasting, statutory filing templates, report issuance controls and end-to-end independent framework validation remain open. Do not mark the work complete or assert statutory/GAAP compliance until those acceptance items pass.

## Executive conclusion

ApexERP has a meaningful ledger-derived reporting foundation: trial balance, income statement with OCI, statement of financial position, statement of changes in equity, indirect cash-flow statement, notes schedules, financial trends, a control dashboard, consolidation and IPSAS 24 budget comparison. The platform also has linked accounting services for revenue recognition, impairment/ECL, inventory valuation/NRV, fixed assets, payroll, tax, grants, projects, procurement commitments, FX revaluation and close controls.

The reporting layer is not yet complete for an international enterprise ERP. It exposes only a subset of the available source modules and does not yet demonstrate complete framework-specific recognition, measurement, presentation or disclosure coverage. Comparative framework context and date-change invalidation have been implemented, but complete comparative statements and notes, dimension-aware budget/forecast analysis, report issuance controls and independent source reconciliation remain incomplete.

**No blanket claim of IFRS, US GAAP, IPSAS or statutory compliance is justified by the current code.** The application must identify the selected framework and version, apply the effective standards and jurisdictional endorsement, and disclose unimplemented requirements rather than silently presenting an incomplete pack as compliant.

## Existing capabilities found

| Area | Existing implementation | Assessment |
|---|---|---|
| Core statements | Trial balance, profit or loss/OCI, financial position, changes in equity, indirect cash flows | Implemented foundation; comparative, metadata, validation and disclosure coverage incomplete |
| Notes | PPE, inventory, receivables/payables ageing, share capital, related parties, optional segments, free-form disclosures | Partial; not a complete framework-driven note checklist |
| Integrity | Trial-balance balance, accounting equation, unbalanced posted journals, pending journals | Implemented; needs report-level status and subledger completeness |
| Trend | Monthly income, expense and net profit from posted journal lines | Implemented; no dimensions or budget/forecast comparisons |
| Executive dashboard | Cash, AR/AP ageing, working capital, control health, compliance and operational indicators | Partial; some operational sources are not represented |
| Consolidation | Group structure, translation evidence, intercompany elimination and NCI controls | Service and endpoint exist; full consolidated statement presentation and exception experience need expansion |
| Public sector | IPSAS 24 budget comparison, cash/accrual source controls, Treasury-oriented evidence | Substantial specialist implementation; not a complete IPSAS financial-statement suite or statutory certification |
| Statutory packs | Versioned, reviewed, approved and published jurisdiction rule packs | Jurisdiction configuration mechanism; not a standards interpretation or accounting engine |
| Accounting policies | Versioned policy records and governance approvals | Foundation exists; explicit framework/standard/version/effective-date linkage is not complete |
| Data dimensions | Company, cost centre, segment, branch, fund centre, grant and project dimensions exist across parts of the model | Reporting dimensions are not consistently available in all reports |

## Defects and gaps requiring remediation

### 1. Reporting context and provenance
- Display the legal reporting entity, tenant scope, jurisdiction, selected framework and edition, framework configuration status, accounting basis, functional/presentation currency, fiscal year, reporting period, generation timestamp and report status.
- Resolve the framework from the selected legal entity's effective jurisdiction configuration. Do not silently assume IFRS when no approved framework profile exists.
- Persist/report the standard-set version and effective date used for each published pack.

### 2. Comparative statements and analysis
- Provide a complete current/comparative period pack, including all five statements and notes where required.
- Add actual-versus-budget and actual-versus-forecast reporting, month/year comparisons, variance amount and percentage, and dimension drill-down.
- Preserve explicit comparison dates; do not infer a prior period when fiscal calendars differ or the user has selected a different comparative basis.

### 3. Export and UI correctness
- Changing dates must invalidate previously loaded figures and disable export until the selected report has been reloaded for the current date range. The reporting UI now implements this control; regression acceptance must continue to cover every report tab and export action.
- Add loading, validation, empty-state and report-generation error states.
- CSV must include every displayed note section, including related parties, segments and other disclosures.
- Provide controlled PDF and multi-sheet Excel statutory/management packs with metadata and reconciliation status; exports must match the rendered report data exactly.

### 4. Cash-flow correctness
- Entity and group IAS 7 cash-flow schedules now share line-level activity allocation for mixed journals; classified counterpart totals must reconcile to the exact journal cash movement, and unexplained or conflicting classifications block report approval. The indirect method removes investing/financing P&L effects from operating profit and reconciles opening/closing cash.
- Depreciation and profit-or-loss impairment adjustments are source-journal-backed; reversals are reflected in their effective reporting periods. Non-cash investing/financing transactions are separately disclosed without double-counting debit and credit legs.
- For full-IFRS periods beginning on or after 1 January 2027, or earlier periods covered by an effective published IFRS 18 profile, the indirect method starts from IFRS 18 operating profit or loss plus the income-tax expense add-back. Incomplete approved mappings, unreconciled P&L totals or unsupported discontinued-operation allocation remain report exceptions.
- Remaining cash-flow acceptance still includes restricted cash/cash-equivalent treatment, tax-paid evidence, and the applicable interest/dividend classification policy; no blanket IAS 7 compliance claim is made.
- Do not treat fixed-asset acquisition cost as cash paid or disposal proceeds as cash received without matching cash/bank evidence; reconcile non-cash acquisitions, disposals on credit, and proceeds actually collected.
- Separate non-cash investing/financing transactions, FX effects on cash and cash equivalents, restricted cash/cash equivalents, tax paid, and the selected policy for interest/dividends.
- Identify missing or conflicting cash-flow classifications as report exceptions; never silently substitute zero or force a reconciliation.

### 5. Financial statement presentation and disclosures
- Add framework-specific line-item mappings, current/non-current classification, operating/investing/financing categories, materiality and disclosure checklists.
- Complete note schedules for financial instruments/credit risk/ECL, revenue, leases, income tax, employee benefits, provisions/contingencies, commitments, related parties, events after reporting period, going concern, accounting judgements/estimates, fair value, impairment, grants, segment disclosures and relevant sector-specific matters.
- Add accounting-policy and estimate-change disclosures with effective-dated approvals and audit trails.
- Segment reporting must be governed by the selected framework's applicability and operating-segment rules; it must not be labelled IFRS 8 for every entity by default.

### 6. Operational module coverage
Build controlled reports and reconciliation bridges for:
- AR: invoicing, receipts, credit notes, contract assets/liabilities, revenue recognition and ECL.
- AP/procurement: invoices, payments, commitments, purchase orders, contract changes, three-way match, accruals and supplier balances.
- Cash/bank: cashbook, bank reconciliation, restricted cash, liquidity and cash forecasts.
- Inventory/manufacturing: quantity/value roll-forward, FIFO/AVCO, NRV, WIP, standard/actual cost, variances, obsolete/slow-moving stock.
- Fixed assets: additions, disposals, depreciation, impairment, revaluation, leases/right-of-use assets and roll-forward.
- Payroll/HR: payroll expense, statutory liabilities, employee benefits, leave and headcount; protect employee-level sensitive data with permission-scoped aggregation.
- Projects/grants/NGO: project budgets, donor restrictions, fund utilisation, eligible expenditure, sub-awards and donor reporting.
- Public sector: appropriation, original/final budget, actual on comparable basis, commitments, cash/accrual basis reconciliations, funds and Treasury classifications.
- Tax: VAT, withholding, income tax, deferred tax where configured, statutory returns and GL reconciliations.
- Group: entity trial balances, FX translation, intercompany balances/transactions, eliminations, NCI and consolidation exceptions.

### 7. Security, integrity and performance
- All reports must scope by authenticated tenant and selected legal company; group reports require explicit authorised group scope.
- Test positive and negative tenant/company cases at database and API layers, including every dimension and drill-through endpoint.
- Enforce report permissions separately for reading, preparing, reviewing, approving and publishing. The financial statement PDF/XLSX endpoints now require the distinct `reports.export` permission; role administrators must explicitly grant it. Export permissions for other sensitive report families and field-level export controls remain to be assessed.
- Use bounded queries, paging for detail reports, aggregation in SQL, cancellation tokens and appropriate indexes.
- Record report generation parameters, source data cutoff, user, company, framework version, output hash and approval/publishing events for issued packs.

## Framework coverage strategy

Frameworks are separate rule sets, not interchangeable labels. A legal entity selects one primary framework for statutory accounts and may have additional management/consolidation reporting bases only where permitted and properly reconciled.

| Framework/profile | Intended scope | Engineering requirement |
|---|---|---|
| IFRS Accounting Standards (IAS/IFRS/IFRIC/SIC) | Publicly accountable and other eligible entities | Versioned standard catalogue, effective dates, accounting policy elections, presentation, measurement, disclosures and transition controls |
| IFRS for SMEs | Eligible SMEs | Separate recognition/measurement and disclosure profile; never reuse full-IFRS rules by merely hiding notes |
| US GAAP (FASB ASC; SEC rules where applicable) | US reporting entities/subsidiaries | Separate US GAAP mapping, accounting treatments, disclosures and SEC extensions; FASB Codification is authoritative |
| IPSAS accrual | Government/public-sector entities | Separate IPSAS standards, fund and budget presentation, public-sector disclosures and transition controls |
| IPSAS cash basis / modified cash configuration | Only where lawfully selected | Distinct accounting basis and cash reporting rules; do not blend with accrual financial statements |
| Jurisdictional/local statutory overlays | Zimbabwe and future jurisdictions | Effective-dated adoption/endorsement, local law, regulator/Treasury templates and statutory reporting rules |
| Other national GAAP profiles | Future supported markets (e.g. UK FRS 102) | Add only after authoritative source, effective date, licence/usage terms, mappings, tests and acceptance evidence are registered |

### Zimbabwe regulatory profile

The framework resolver must account for the current Zimbabwe prescription/adoption position, including the Public Accountants and Auditors (Prescription of International Standards) Regulations, 2026 (S.I. 137 of 2026), and current PAAB/ZAPB adoption/endorsement, Treasury and sector-specific requirements. Publicly accountable entities, eligible SMEs and public-sector entities may not all use the same framework. The product must not treat an old Treasury circular or a generic ZW pack as proof of current statutory compliance.

### Standards and effective-date watchlist

- IFRS 18 replaces IAS 1 for annual periods beginning on or after 1 January 2027 (early application permitted). It introduces defined profit-or-loss subtotals and management-defined performance measure disclosures and requires retrospective comparative presentation. The reporting engine needs a 2027 transition profile and prior-period restatement support.
- IFRS 19 and amendments effective from 1 January 2027 must be represented in the effective-date catalogue where applicable.
- The IFRS Foundation's 2026 required/issued material and the IPSASB's 2026 Handbook/standards updates must be versioned by issue and effective date.
- FASB Accounting Standards Codification updates must be tracked by applicable effective date; an ASU is an update vehicle, not itself the authoritative codification.
- PAAB/ZAPB and Treasury local adoption, amendments and circulars must be separately tracked and approved.

### Licensing and authority boundary

The IFRS Foundation states that use of IFRS materials in products/services requires a licence for commercial integration (non-commercial disclosure use is treated differently). ApexERP must not copy licensed standard text, taxonomy content or proprietary implementation guidance into its distributable product without confirming the appropriate licence. The product can store standard identifiers, effective dates, controlled mappings, customer-owned policy choices and links to authoritative sources, subject to applicable terms. US GAAP and other standards content must follow their own access and licence terms.

## Required target architecture

1. **Framework profile**: framework code, jurisdiction, standard-set edition, effective-from/to, transition status, accounting basis, functional/presentation currency and approval state.
2. **Standards catalogue**: standard/interpretation identifiers, amendments, issue dates, effective dates, supersession, applicability and authoritative source/licence metadata.
3. **Accounting policy register**: framework + standard references, policy choice, rationale, estimate/judgement, effective period, preparer/reviewer/approver and immutable version history.
4. **Chart-of-accounts and dimension mappings**: effective-dated mapping from operational/GL accounts to framework statement line items, cash-flow categories, disclosure tags, fund/programme and tax classifications.
5. **Reporting adjustment layer**: controlled, auditable framework-specific adjustments and parallel reporting ledgers where recognition/measurement differs. Never overwrite the source operational/GL ledger to simulate another GAAP.
6. **Statement and disclosure engine**: framework-driven presentation, comparative periods, notes, materiality, cross-casting, reconciliations and missing-data exceptions.
7. **Report issuance**: draft → prepared → reviewed → approved → published, with frozen parameters, data cutoff, source references, hashes and reproducible exports.
8. **Analytics layer**: dimension-aware actual/budget/forecast/consolidated reporting with permission-safe drill-through.

## Acceptance criteria

- A report cannot assert a framework or compliance status without an effective, approved framework profile and standard-set version.
- Every statement and disclosure can be traced to posted GL, controlled framework adjustments, subledger evidence or a documented manual disclosure.
- All five statements cross-cast and reconcile; cash reconciles to cash equivalents with explicit FX/non-cash treatment.
- Comparative amounts and note comparatives follow the selected framework and transition rules.
- AR, AP, inventory, fixed assets, payroll, tax, projects/grants, procurement, cash/bank and public-sector balances reconcile to GL or expose quantified exceptions.
- Company, tenant, group and user permissions are tested for every report and drill-through.
- CSV/PDF/XLSX output matches the on-screen report and carries report metadata.
- Standards changes are tested against effective dates, transition rules and approved local adoption.
- CI tests run against disposable PostgreSQL with no skipped reporting integration tests; persistent production evidence remains separately required.
- A framework is labelled “supported” only after standard-by-standard requirements mapping, functional tests, independent accounting review and any required licensing/adoption confirmation.

## Authoritative references reviewed

- IFRS Foundation, [Issued IFRS Standards](https://www.ifrs.org/issued-standards/) and [IFRS Standards Navigator](https://www.ifrs.org/issued-standards/list-of-standards/).
- IFRS Foundation, [IFRS 18](https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/), effective for annual periods beginning on or after 1 January 2027.
- FASB, [Standards and Accounting Standards Codification](https://www.fasb.org/standards).
- IPSASB, [Standards and Pronouncements](https://www.ipsasb.org/standards-pronouncements) and [2026 Handbook](https://www.ipsasb.org/publications/2026-handbook-international-public-sector-accounting-standards-board-pronouncements).
- PAAB, [Accounting Standards](https://paab.org.zw/accounting-standards/) and [ZAPB](https://paab.org.zw/zapb/).
- IFAC, [Zimbabwe jurisdiction profile](https://www.ifac.org/about-ifac/membership/profile/zimbabwe) (includes the 2026 statutory prescription context; verify any subsequent PAAB/Treasury notices before configuring a reporting year).

**Status:** audit baseline recorded. The engineering implementation and tests must be tracked separately from statutory adoption, professional judgement, independent review and production acceptance.


## Implementation progress — first remediation batch

The following changes have been committed on `feature/reporting-bi-framework-completion-20261209` (stacked on PR #58's journal-line tenant-filter hardening; not merged or deployed):

- Added `GET /api/v1/reports/context` to return the selected legal entity, jurisdiction, configured reporting framework/status, functional/base currencies, fiscal year start and accounting basis. The resolver explicitly returns **Not configured** when no jurisdiction profile exists; it does not silently label the entity IFRS.
- Added `GET /api/v1/reports/comparative-statement-pack` with explicit current and comparative date ranges. The existing `full-statement-pack` response fields remain compatible.
- Added bounded date-range validation to income statement, equity, cash-flow, notes and full-pack endpoints.
- Updated the report screen to load reporting context, show the framework context, refresh selected reports, invalidate old report data when dates change, disable export until the selected range is loaded, and display a comparative financial summary.
- Expanded CSV output to include related-party, segment and other disclosures, plus cash-flow non-cash items and classification exceptions.
- Corrected IAS 7 cash-flow treatment: investing/financing amounts come from posted cash/bank journal lines paired with classified activity accounts; non-cash transactions and ambiguous/unclassified movements are returned as exceptions. Fixed-asset register cost/proceeds are not presumed cash. Foreign-exchange revaluation entries are excluded from operating working-capital movements and investing/financing cash flows; non-cash FX gains/losses are adjusted out of profit, and the separate FX effect on cash and cash equivalents is presented and included in the reconciliation.
- Added a PostgreSQL integration test for a paid fixed-asset purchase versus a credit-financed acquisition and cash reconciliation.

**Verification state:** source changes and a PostgreSQL integration test have been added, but no local build or CI result is claimed yet. CI must pass before the batch is treated as verified. The cash-flow test uses a disposable PostgreSQL database; it does not validate production data.

### Next implementation batches

1. Framework profile/version register and effective-date selection; standards-specific mappings and transition disclosures.
2. Comparative notes and line-by-line statement comparisons; budget/forecast and dimension-aware reports.
3. Subledger report packs and reconciliation bridges for AR/AP, procurement, inventory, manufacturing, fixed assets, payroll, tax, projects/grants, cash/bank and public sector.
4. Complete framework-specific disclosure checklists and missing-evidence controls.
5. PDF/XLSX issue packs, report approval/publication history, immutable snapshots and output hashes.
6. Tenant/company/group isolation, export permissions, query performance and end-to-end acceptance tests.


### Additional 2026 standards updates verified after the first audit draft

The standards watchlist must not treat a handbook publication as a frozen list of all later pronouncements:

- **IFRS for SMEs:** the third edition issued in February 2025 is effective for annual periods beginning on or after 1 January 2027. The IASB issued the *Consolidation Exception* amendments on 30 November 2026, also effective from 1 January 2027 (early application where the third edition is applied early). The profile must distinguish the 2015 second edition from the 2025 third edition and include the new transition and consolidation-exception disclosure rules.
- **IPSAS:** the 2026 Handbook includes pronouncements published through 31 January 2026, but the IPSASB subsequently issued *Improvements to IPSAS Accounting Standards—Volume 10* and amendments to IPSAS 40 on 11 November 2026, and amendments to IPSAS 22 on 18 November 2026. The IPSASB also published amendments to IPSAS 31 on 1 December 2026. The standards register must incorporate post-handbook pronouncements and their individual effective dates rather than treating the handbook as the sole source.
- **IFRS licensing:** the IFRS Foundation expressly requires a licence for commercial integration of IFRS Standards or IFRS digital taxonomies into software/products/services supplied to customers, even where the customer uses the product only to prepare its own reports. Professional use for preparing/advising on reports is treated differently. ApexERP must secure the appropriate commercial licence before embedding IFRS text or taxonomy content; a public link or user subscription is not a product-integration licence.
- **US GAAP:** the FASB Accounting Standards Codification is the authoritative source of nongovernmental US GAAP (subject to SEC rules for registrants); Accounting Standards Updates communicate Codification amendments and are not themselves authoritative standards.

These updates are part of the required framework versioning and effective-date control. Sources: IFRS Foundation IFRS for SMEs and December 2026 update; IPSASB current standards/pronouncements; FASB Standards; IFRS Foundation Accounting Licensing.


## Implementation progress — cross-module operational analytics batch

The current main-targeted PR also adds a company-scoped `GET /api/v1/reports/operational-summary` endpoint and an Operational Analytics tab. It now aggregates:
- Inventory quantity, below-reorder/out-of-stock counts and valuation split (FIFO from remaining cost layers; AVCO from maintained moving average), with quantity/cost-layer exceptions.
- Active/disposed fixed-asset counts and active net book value.
- Approved/partially received purchase-order commitments calculated from outstanding quantities, not full PO totals; values remain grouped by currency and legacy/undetermined currency is explicitly shown as `UNRECONCILED`.
- Posted payroll totals and employee counts grouped by payroll currency.
- Active grant awards/budgets by grant currency and posted grant-tagged expense in the company's functional currency.
- Active project budgets, open work-order cost, open fund-centre appropriations and latest bank-reconciliation certification/difference indicators.

This is a **current operational snapshot**, not a historical as-at report. It does not pretend that current stock balances, current open commitments or cumulative payroll are historical values for the selected financial statement period. The user interface labels it as a current snapshot.

A second PostgreSQL integration test covers AVCO valuation, missing FIFO layers, outstanding quantities on partially received purchase orders, multiple currencies and legacy purchase orders with unreconciled currency.

### Remaining operational-reporting work

- Add transaction-level paginated drill-through and detailed subledger schedules for each module.
- Add period-aware snapshots for inventory, procurement commitments, payroll and grants where historical reporting is required.
- Add reconciliation bridges from each subledger to GL and quantified exceptions; summary KPIs are not a substitute.
- Add project actual cost attribution only where a unique project dimension exists; do not allocate a shared cost centre to multiple projects.
- Add foreign-currency translation to the reporting entity's functional/presentation currency only with approved effective-dated rates and explicit translation policy.


## Implementation progress — framework profile governance batch

A versioned framework profile register has now been added without introducing a new database table or migration. It stores metadata and official references in the existing company-settings store; it does **not** copy or redistribute copyrighted standard text or taxonomies.

- Framework identifiers are normalised for IFRS, IFRS for SMEs, US GAAP, IPSAS accrual/cash, UK FRS 102 and jurisdictional local GAAP profiles; the registry accepts additional national or sector-specific framework codes when accompanied by standard references and authoritative sources, rather than hard-coding a closed global whitelist.
- Each profile records jurisdiction, standard-set edition/cut-off, effective dates, accounting basis, coverage status, licensing status, standard references and authoritative HTTPS sources.
- Draft → Reviewed → Approved → Published lifecycle enforces separate preparer, reviewer, approver and publisher identities.
- Publication requires an existing company/tenant/jurisdiction record and cannot occur before a future effective date or after expiry; it updates the selected reporting framework and the company's accrual/cash accounting basis.
- Effective profile lookup is date-aware. Reporting context now displays the profile version, edition, coverage, licensing and resolution status; unresolved profiles do not prevent the financial report page from loading.
- The application always reports **Not certified**. Publishing a metadata profile—even one marked complete by its preparers—does not constitute an audit opinion, legal adoption, standards certification or independent accounting validation.
- The profile lifecycle has PostgreSQL integration tests for separation of duties, effective profile selection, accounting basis, jurisdiction selection, HTTPS source validation, cash-basis framework consistency and prevention of premature future-version activation. The registry accepts additional national/sector frameworks when their standard identifiers and authoritative sources are registered.

API routes:
- `GET /api/v1/reports/framework-profiles`
- `GET /api/v1/reports/framework-profiles/effective`
- `POST /api/v1/reports/framework-profiles`
- `POST /api/v1/reports/framework-profiles/{jurisdictionCode}/{frameworkCode}/{version}/review`
- `POST /api/v1/reports/framework-profiles/{jurisdictionCode}/{frameworkCode}/{version}/approve`
- `POST /api/v1/reports/framework-profiles/{jurisdictionCode}/{frameworkCode}/{version}/publish`

**Still outstanding:** framework-specific accounting rules, statement-line mappings, recognition/measurement adjustments, tax/deferred tax, full disclosure matrices, IFRS 18 presentation and MPMs, IFRS for SMEs 2025 third-edition transition, FASB ASC mappings, IPSAS updates, dual-GAAP adjustment journals and independent validation. The profile register is the governance/configuration prerequisite, not proof those accounting rules are implemented.


The cash-flow integration test also includes a posted FX revaluation of cash: the FX gain is removed from operating profit, the cash revaluation is shown separately, and the closing cash reconciliation remains zero.


The Reporting & BI UI now includes a **Data Coverage** view backed by `GET /api/v1/reports/data-coverage`. It inventories record availability across GL, AR/AP, sales/CRM, cash/bank, FX rates, inventory, fixed assets, procurement, payroll/HR, projects, manufacturing, grants, public sector, tax, revenue recognition, impairment/ECL, group reporting, financial-statement disclosures and accounting governance. Each source shows a record count and the reconciliation/control work that remains. The view explicitly does not equate record presence with completeness or reconciliation.


### Zimbabwe S.I. 137 of 2026 — full prescribed scope

The official PAAB Gazette instrument is broader than an accounting-framework selector. Its First Schedule prescribes:
- IASB: IFRS Accounting Standards and IFRS for SMEs.
- ISSB: IFRS Sustainability Disclosure Standards and other standards formally adopted by the ISSB.
- IPSASB: International Public Sector Accounting Standards.
- IAESB: International Education Standards.
- IAASB: International Standards on Auditing, quality control, review and other assurance/related-services pronouncements.
- IESBA: International Code of Ethics for Professional Accountants, including independence standards.

The instrument also gives PAAB power to adopt, adapt or revise standards by Gazette notice and states that a conflicting local PAAB pronouncement takes precedence to the extent of the inconsistency. The product therefore needs a **separate local adoption/endorsement register and precedence mechanism**. Do not treat an IFRS/IPSAS standard-set edition as automatically effective in Zimbabwe merely because the international board has issued it.

The current framework-profile register is for the accounting basis selected for financial statements. ISSB sustainability disclosures, ISA/ISQM assurance obligations, IESBA ethics and IAESB education standards are related compliance domains and must be represented in their own control/disclosure registers rather than mislabelled as accounting bases.


The framework profile register now has an application screen at `/reports/frameworks`, linked from Reporting & BI. Authorised users can create a versioned draft with standard/source JSON references, list profiles, and submit them for review, approval and publication. The UI displays lifecycle, effective dates, coverage, licensing and the non-certification boundary.


Currency integrity was extended to bank reconciliation analytics: the latest difference per bank account is grouped by that account's currency, never summed across USD/EUR or other currencies. The PostgreSQL test now asserts separate currency totals.


**Accounting-basis limitation:** the current company-level accounting-basis model supports Accrual and Cash. US governmental GAAP under GASB requires fund-level modified-accrual reporting alongside government-wide accrual reporting. The profile service explicitly rejects a single-basis GASB profile rather than silently configuring it as accrual. Fund-level basis accounting and reconciliation remain a required future implementation before GASB can be claimed as supported.

## Consolidated reporting delivery — 9 December 2026

The current implementation cycle closes a reporting authorisation gap: creating a financial-statement disclosure is now governed by the explicit `reports.disclosures.manage` permission, separate from read-only `reports.financial.read`. The permission is registered in the role catalogue so administrators can grant it deliberately. Existing read endpoints remain read-scoped.

A further review of the framework-profile controller identified that its draft, review, approval and publication actions were relying on the generic `reports.write` module default. These lifecycle actions now require the dedicated `reports.frameworks.manage` permission, registered in the role catalogue. Read-only users cannot create or advance framework profiles. Regression tests assert the permission on all four actions and verify that `reports.financial.read` does not imply framework-governance access.

The nine requested domains are tracked as one integrated acceptance scope, but they are not all complete in this delivery. Effective-dated standard references, comparative framework context, IPSAS 24 budget comparison, statutory issue governance, consolidation/FX/intercompany foundations and existing note schedules are present. Full IFRS 18 presentation and transition rules, separate recognition/measurement engines for IFRS for SMEs and US GAAP, IPSAS cash/accrual statement engines, PAAB requirement mapping, complete framework-driven disclosures, budget forecasting, full statutory PDF/XLSX workbooks, and granular export controls still require implementation and domain validation. CSV output is not represented as PDF/XLSX. No framework profile is treated as compliance certification.

**Acceptance status:** the disclosure-write permission change is implemented in this cycle. The broader accounting and statutory workstreams remain partial/not certified until their rule engines, source reconciliations, output formats, jurisdictional mappings and regression suites are implemented and independently reviewed. Do not merge or release on the strength of metadata or documentation alone.


### Cash forecast exposure through Reporting & BI

The Reporting API now exposes the existing company-scoped short-term cash forecast at `GET /api/v1/reports/cash-forecast`, with a validated 1–26 week horizon and a 13-week default. It reuses the established reconciliation service; it does not duplicate or alter forecast calculations. The underlying model now derives opening cash from posted bank-control GL balances in company base currency, avoiding direct addition of unlike native bank-account currencies; outstanding AR/AP are converted using invoice exchange rates and grouped into due-date weeks. It excludes payroll, tax and other unscheduled cash flows, so it is not a complete liquidity forecast and is not a substitute for budget-based scenario forecasting. A PostgreSQL regression test covers multiple bank-account currencies and exchange rates. A complete actual-versus-budget/forecast reporting layer still requires approved budget/forecast versions, dimension mappings, scenario assumptions, period-aligned actuals and quantified variance explanations.


The Reporting & BI workspace now exposes this forecast as a dedicated tab with weekly inflow, outflow, net movement and closing-cash presentation and CSV export. The UI repeats the source-model limitations rather than presenting the output as a complete liquidity or budget forecast. The generic actual-versus-budget and scenario-based actual-versus-forecast layer remains outstanding outside the existing government-specific IPSAS 24 budget-comparison workflows.


### Cross-framework accounting-policy note correction

The generated accounting-policies note previously hard-coded revenue, inventory, IAS 16 PPE and FX treatment while also allowing the company to be configured for cash accounting. Those assertions were not safe to reuse across IFRS, IFRS for SMEs, US GAAP and IPSAS. The note now states only the configured accounting basis and functional currency, makes policy choices subject to the effective approved framework, and explicitly records that generated schedules do not certify compliance. Management must complete and approve material policy, judgement, estimate, restriction, commitment, contingency and subsequent-event disclosures. This is a correctness guard, not a replacement for the missing framework-specific accounting engines and note matrices.


### Document export implementation — 9 December 2026

The Reporting API now provides two additional company-scoped, permission-protected full statement pack endpoints:

- `GET /api/v1/reports/full-statement-pack.pdf?from=YYYY-MM-DD&to=YYYY-MM-DD` returns a generated PDF document.
- `GET /api/v1/reports/full-statement-pack.xlsx?from=YYYY-MM-DD&to=YYYY-MM-DD` returns a genuine Office Open XML workbook with separate worksheets for financial position, profit or loss, changes in equity, cash flows, notes and report metadata.

Both endpoints reuse the existing statement-pack services and reporting context for the requested period; they do not calculate a second set of accounting figures. Date-range validation applies to both exports, and both now require the separate `reports.export` permission; `reports.financial.read` alone is insufficient. The UI exposes these full-pack downloads alongside the existing selected-tab CSV export. Regression tests verify the XLSX ZIP/package structure and multiple worksheets, the PDF header/trailer and nested data flattening. Frontend permission tests also verify that read-only financial-report access does not imply export access.

**Boundary:** this closes the document-format export foundation only. It does not supply framework-specific statutory templates, PAAB mappings, full legal disclosure matrices, filing validation, electronic signatures or independent accounting certification. The existing report schedules and their reconciliation limitations remain applicable to every output format.

### Export package integrity correction — 9 December 2026

The first CI execution exposed an XML namespace serialization defect in the generated XLSX package: the default namespace was being declared on an unqualified root element, which .NET's XML writer rejects. The exporter now converts each declared default namespace into namespace-qualified element names before writing each Open XML part. Regression coverage now parses the content-types, workbook, workbook relationships and worksheet XML, and asserts worksheet relationship IDs and sheet data. This specifically verifies XML well-formedness and package wiring; it does not yet validate rendering fidelity in Microsoft Excel/LibreOffice or make the workbook a statutory filing template.


## IFRS 18 operating-expense presentation — 10 December 2026 review

### Finding

The current `Ifrs18PresentationService` implements company-scoped, effective-dated and independently approved mappings of income/expense accounts to the five IFRS 18 profit-or-loss categories. It calculates category totals and the related subtotals from posted/reversed journal activity. This is a useful primary-statement foundation, but it is not the distinct operating-expense presentation and disclosure model.

A first backend operating-expense allocation service has now been added on PR #61. It stores company-scoped, effective-dated account allocations with Nature, Function or Mixed basis, required nature categories, optional functional lines (mandatory for Function basis), documented rationale, preparer and independent approval. Allocation drafts are accepted only for expense accounts whose primary five-category mapping is independently approved as Operating across the entire proposed period. The reporting endpoint reads posted/reversed journal activity for the selected company and period, returns presentation lines, required nature categories, nature-to-presentation-line reconciliation rows and explicit mapping/reconciliation status. Missing primary category mappings and missing expense allocations prevent a complete status.

The result is now included in full/comparative statement-pack responses and PDF/XLSX exports. Each explicitly selected period is evaluated against the effective-dated allocations applicable to that period. The company-level policy register and policy UI have since been implemented: policies are effective-dated Nature/Function/Mixed records with mandatory rationale, independent approval, overlap rejection and audit events. The report now requires an approved policy covering the full period and matching the account allocations. The comparative statement-pack API now retains the originally reported comparative and recalculates the comparative posted GL population using the current period's independently approved policy and allocations. It returns per-line original/restated movements and a SHA-256 source fingerprint; the Reporting & BI UI displays the bridge and its CSV export includes the movements. The exact posted/reversed expense journal-line population and governing primary classifications, policy and allocations are now included in the source fingerprint. Complete, reconciled comparative disclosures can be sealed and retrieved as company-scoped snapshots. One snapshot preserves both the IFRS 18 profit-or-loss category/account-line comparative bridge and the operating-expense nature/function bridge under a single SHA-256 integrity hash; sealing requires both bridges to be complete and reconciled, including arithmetic agreement of profit-or-loss subtotals, category totals and account-line totals. Comparative PDF/XLSX exports use both bridges from the same verified snapshot. PostgreSQL blocks update/delete of snapshot records and retrieval verifies the SHA-256 payload. A company-scoped register lists the latest verified snapshots, and Reporting & BI can reopen one using its original reporting periods. Comparative PDF/XLSX exports now include both periods, original/restated expense presentations and line movements. A PostgreSQL regression posts a capitalisation journal (asset debit, expense credit), verifies the capitalised amount is removed from operating expense, then reverses the capitalisation journal and verifies the expense balance is restored without double counting. PDF/XLSX export-service regression coverage verifies that both formats preserve the same original/restated lines, movements and source fingerprint. Authorization tests verify comparative pack read access and separate export permission. Browser-level snapshot lifecycle and role-permission acceptance tests are implemented and passed in CI run #48581194033; the workflow verifies both PDF and Excel comparative exports carry the same sealed snapshot hash. The latest source-population regression exercises every `JournalSource` enum value (Manual, AR, AP, Payroll, Inventory, Assets, Bank, Procurement, Manufacturing, Accrual, Prepayment, Revenue, Impairment, Provision and FxRevaluation), including capitalisation and reversal. Snapshot UPDATE, DELETE and protected-key takeover are rejected by PostgreSQL; ordinary CompanySettings updates remain permitted. Snapshot retrieval/listing tests cover both same-tenant cross-company and cross-tenant isolation. The source-population regression now exercises every `JournalSource` enum value; the capitalisation/reversal scenario uses the Assets source. Same-tenant cross-company and cross-tenant snapshot isolation, read/export authorization, negative snapshot-seal and export-control permissions, and comparative PDF/XLSX parity are covered. Independent accounting review and confirmation that the reporting entity's approved policy and effective-dated allocations are configured remain release gates. The output is not a certified IFRS 18 statement or note.

### Required implementation and acceptance

The design contract is in [IFRS18_OPERATING_EXPENSE_PRESENTATION_DESIGN.md](IFRS18_OPERATING_EXPENSE_PRESENTATION_DESIGN.md). It requires the expense policy and account allocations to be effective-dated, independently approved, company-scoped and auditable; to consume the existing approved IFRS 18 primary-category register; and to derive amounts from the selected period's posted GL population. It must distinguish operating expenses from investing, financing, income-tax, discontinued-operation and capitalised amounts. Function presentation must include the required nature disaggregation and a line-by-line reconciliation. Comparative periods must retain their own approved policy versions. Incomplete source coverage, missing mappings, duplicate allocations or unreconciled totals must block a complete-status response and statement-pack export.

### Status

- Existing primary-category mapping and subtotal foundation: implemented; current accounting judgement and independent review still required.
- Company-level expense presentation policy (nature/function/mixed): implemented as an effective-dated, audited, independently approved register; reporting is incomplete without a covering approved policy.
- Nature categories and function-line allocation register: implemented with independent approval and effective dates.
- Nature disaggregation and reconciliation to functional lines: implemented from posted/reversed GL activity; broader mixed-basis and exception tests remain.
- Comparative reclassification bridge: implemented in the comparative statement-pack API/UI and comparative PDF/XLSX exports using the comparative posted GL population under current approved policy/allocation versions; original and restated values plus line movements are returned.
- Immutable disclosure snapshots: implemented with company-scoped persistence, database-enforced append-only protection and SHA-256 integrity verification.
- Capitalisation: initial PostgreSQL regression verifies the expense-credit/asset-debit reclassification; broader source provenance and additional acquisition/capitalisation pathways remain to be tested.
- PostgreSQL regression suite: policy governance, Function-to-Nature comparative reclassification, snapshot immutability/company scope, capitalisation and reversal netting are covered. CI run #48581194033 passed all 565 backend tests, frontend typecheck/tests/build, Playwright browser acceptance tests, migration drift/clean-install, RLS/non-owner boot, backup/restore and PITR checks. Every `JournalSource` enum value is exercised; same-tenant cross-company and cross-tenant snapshot isolation, negative snapshot-seal/export-control permissions, API read/export authorization and PDF/XLSX parity are covered. Independent accounting review and approval remain outstanding and are a release acceptance gate.

The design contract remains the full acceptance target. Comparative handling, statement-pack/PDF/XLSX integration, UI and immutable snapshots are implemented. Do not mark the IFRS 18 workstream complete, remove its release gate, or claim full IFRS 18 compliance until independent accounting validation and the entity's approved policy/allocation configuration are confirmed. Browser-level workflow/role and negative export-control tests have passed in current-head CI run #48581194033.


## IFRS 18 paragraph B41 — prospective main-business-activity assessment changes (14 December 2026)

A review against IFRS 18 paragraphs 49–51 and application guidance B30–B41 identified that the earlier comparative bridge could reclassify a prior-period population under a later main-business-activity assessment. That treatment is not permitted for a change in the outcome of the assessment: paragraph B41 requires prospective application from the date of change and no reclassification of amounts presented before that date.

The comparative P&L bridge now preserves the originally reported comparative whenever the assessment outcome changes. It separately produces a disclosure-only analysis of affected prior-period account classifications, the effective date, and current-period P&L segments before and after the change. The current-period P&L presentation aggregates posted GL activity across effective-dated account-mapping and business-activity-profile segments, rather than requiring one mapping/profile to cover the entire year. The operating-expense comparative bridge also preserves the originally reported comparative when the P&L assessment must be applied prospectively. Snapshot sealing requires the P&L change disclosure and its before/after segments to reconcile; incomplete or discontinuous assessment coverage fails closed.

This is an implementation of the prospective comparative-treatment control and the specified B41 disclosure data path. It does not infer account categories from an entity's business-activity declaration: explicit account classifications remain independently prepared and approved. It does not establish full IFRS 18 compliance. Independent accounting review must still verify the entity's evidence, classification judgements, disclosures and the accounting-policy treatment of other presentation changes. Multiple assessment transitions in one current reporting period, or a comparative period containing multiple assessments, are preserved as originally presented and marked incomplete for a single-policy comparative bridge rather than being silently restated.



## Consolidation, FX and Reporting API verification — 18 December 2026

The current verified implementation increment provides a consolidated statement of financial position with reconciliation and NCI, comparative consolidated position movements, and consolidated profit-or-loss translated at posting-date FX rates. It exposes rate provenance and retains intercompany exceptions rather than silently eliminating unmatched or mismatched activity. Intercompany elimination evidence is restricted to GL accounts owned by the journal's legal company. Management reporting uses posted GL entries, compares selected periods, provides monthly/account detail and excludes year-end transfer journals. Sealed-snapshot PDF and XLSX generation has deterministic service-level output tests.

Authenticated PostgreSQL HTTP acceptance covers consolidated position, comparative position, consolidated P&L and management performance. Negative cases cover invalid period order, sibling-company and cross-tenant access, and missing group/export permissions. Browser acceptance covers comparative consolidated reporting, FX rate evidence, management reporting, and snapshot open/export controls.

**Verified code head:** `1219bbf723355f512e5b26276c7ebadeb0b3f08b`, GitHub Actions [#50211913922](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50211913922). Backend/PostgreSQL: **733 passed, 0 failed, 0 skipped**. Frontend typecheck, unit tests, production build and dependency audits passed. Playwright: **19 passed**. Migration drift, clean migration application, rollback/reapplication, signed RLS runtime-role boot, backup/restore, PITR fixture and fail-closed release gate passed.

**Compliance and completion boundary:** this does not certify the full Reporting & BI module or compliance with any complete accounting framework. Consolidated cash-flow, changes-in-equity and notes/disclosure integration; comparative consolidated P&L; framework-specific consolidated presentation/disclosures; and controller-level PDF/XLSX content-parity acceptance remain open. Full IFRS, IFRS for SMEs, US GAAP and IPSAS statements/disclosures require framework-by-framework acceptance and accounting review. The exact-head evidence above is for the code commit; the present audit-document update requires its own CI run. No production deployment or statutory sign-off is implied.


## Consolidated Reporting exact-head verification update — 18 December 2026

The documentation-inclusive PR #141 head `3ef1b20afe425139e5cc50790ec60155cb4634c7` passed GitHub Actions [#50223067671](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50223067671). All three jobs succeeded: backend/PostgreSQL integration, frontend typecheck/tests/build/dependency audits and IFRS 18 browser acceptance, and migration/drift/hardening/recovery lifecycle. The backend TRX artifact confirms **733 executed, 733 passed, 0 failed, 0 skipped**. Playwright browser acceptance passed (19 tests).

The current authenticated Reporting API acceptance includes comparative consolidated profit-or-loss, including the account-level movement bridge and invalid period-order rejection. The sealed-snapshot controller acceptance verifies PDF/XLSX responses against the same immutable snapshot after subsequent ledger activity, including repeated byte equality and content/hash parity. These items are no longer listed as outstanding.

**Still open:** consolidated cash-flow, consolidated changes-in-equity and consolidated notes/disclosures; integration of those statements into a translated/eliminated group statement pack; consolidated five-statement reconciliation; framework-specific consolidated presentation/disclosures and statutory templates; and independent accounting-policy review. The existing company-level schedules are not evidence of consolidated group statements. No framework compliance certification, production deployment or statutory sign-off is implied. Live Neon production RLS/runtime-role, production recovery, operational approvals and deployment gates remain separate release blockers. PR #141 remains draft, open and unmerged.


## Group financial statement pack implementation increment — 18 December 2026

PR #141 now contains the first integrated group-level statement-pack path: consolidated position and profit-or-loss, a direct-method group cash-flow schedule, changes in equity with ownership attribution, entity-scoped notes/disclosure schedules, cross-statement reconciliation, and group PDF/XLSX endpoints. Authenticated PostgreSQL HTTP coverage exercises the pack and both export formats.

The cash-flow schedule translates cash journals at their effective transaction-date rates, opening/closing cash at their respective balance-sheet dates, returns rate provenance, separates unclassified movements and non-cash investing/financing items, and eliminates matched internal cash settlements only when both linked journals exist and offset in presentation currency. Repeated references to the same journal pair through both an intercompany transaction and netting batch are treated as one settlement; partial overlap with a different pair remains an exception. Closing cash reconciliation now uses the translated account-identity population from consolidation rather than matching chart codes, avoiding collisions where different legal entities reuse a code for cash and non-cash accounts.

The consolidated equity schedule now exposes translation-reserve contributions by legal entity and allocates subsidiary CTA movement between parent owners and NCI using effective group ownership, including indirect ownership paths. Missing ownership and CTA reconciliation differences remain explicit review exceptions. The pack checks statement-of-financial-position balance, cash-flow arithmetic, cash-to-position tie, changes-in-equity arithmetic, equity-to-position tie and profit attribution.

**Important completion boundary:** group notes currently preserve entity-level schedules in each functional currency. PPE, inventory, AR/AP ageing, segment and other note schedules are not yet safely translated/aggregated into group presentation currency; the response explicitly reports this limitation and the pack's isComplete remains false while it applies. Dividend declarations also lack recipient classification and remain a review exception rather than being silently treated as external distributions. Framework-specific note matrices, statutory presentation, accounting-policy approval and independent accounting review remain outstanding. Group PDF/XLSX exports serialize the same group pack response; they do not certify that the notes or framework disclosures are complete.

**Verification:** the new integration coverage includes a matched USD/EUR cash settlement with a transaction-date FX rate, duplicate intercompany/netting references, NCI profit attribution, CTA owner/NCI allocation, note schedules in multiple functional currencies and group PDF/XLSX hash parity. A further regression reuses a cash-account chart code for a non-cash asset in the subsidiary to ensure the cash-to-position check uses account identity, not chart-code matching. These tests are committed but require the current exact-head CI run to complete successfully before being recorded as passed.

PR #141 remains draft, open and unmerged. Production Neon RLS/runtime-role, live recovery, approvals and deployment gates remain separate release blockers. No production deployment or statutory sign-off is implied.


## Group note FX translation and dividend recipient acceptance — 18 December 2026

The earlier note that all group notes remained only in functional currency is superseded by this implementation increment. The pack now preserves each legal entity's source schedule and additionally produces translated amount lines with explicit effective date, rate basis, applied rate and rate provenance. AR/AP outstanding balances are translated in the invoice currency at the reporting-date closing rate. Share capital and segment journal movements use transaction-date rates. FIFO inventory uses receipt-date cost-layer rates. AVCO inventory reconstructs a rolling weighted-average translation from complete dated receipts and issues, then checks both quantity and value against the current inventory register. PPE uses acquisition-date rates for historical-cost assets; revalued assets use the latest fair-value measurement-date rate, and subsequent depreciation uses each depreciation posting date. The translated PPE carrying amount is withheld if its derived functional amount does not reconcile to the fixed-asset register. Intra-group transaction disclosures use transaction-date rates. Missing rates, incomplete AVCO history, unsupported inventory methods and source-register differences remain explicit translation exceptions; no closing-rate shortcut is applied to non-monetary historical-cost balances.

Dividend declarations now record recipient classification (parent owners, NCI, intra-group company or unclassified) and optional recipient-company identity. Existing records remain unclassified until reviewed. Group equity attributes parent-owner and NCI distributions separately using declaration-date FX and requires a matching posted declaration journal dated on the declaration date. For NCI-only distributions, the schedule reallocates the parent ownership share between parent owners and NCI based on effective group ownership while preserving total group equity. Intra-group distributions are eliminated only with a matched, journal-linked intercompany transaction that agrees on recipient, date, amount and currency. An unmatched intra-group dividend remains a review exception and is not automatically eliminated. The authenticated API allows classification of existing declarations and rejects missing or out-of-tenant recipient entities.

**Current acceptance boundary:** authenticated PostgreSQL coverage now includes dated EUR share-capital note translation, rate-source evidence, parent-owner and NCI distributions, NCI attribution adjustment, unmatched intra-group dividend exceptions, and cross-tenant recipient rejection. The exact-head workflow for this increment is pending; these tests are not recorded as passed until backend/PostgreSQL, migrations/hardening and frontend/browser jobs all succeed on the same head. Qualitative disclosures, framework-specific note matrices, statutory presentation, independent accounting-policy review and production operational controls remain outstanding. PR #141 remains draft/open/unmerged; no production deployment or statutory sign-off is implied.


## Exact-head verification findings and remediation — 18 December 2026

The exact-head workflow [#50247719054](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50247719054), against PR #141 head `7cff5122fe322d284f926124b61ba7bb19c4c5ca`, completed with the following results:

- Migration drift, clean-install, rollback/reapply, hardening and boot workflow: **passed**.
- Frontend type-check, unit tests, production build and both dependency audits: **passed**.
- Browser acceptance: **21 passed, 1 failed**. The failure was in the group PDF/XLSX test's URL-array matcher: the browser correctly called the PDF endpoint, but the test used an element matcher against an array. Both PDF and XLSX assertions have been corrected to use the array-element matcher.
- Backend/PostgreSQL: **732 passed, 1 failed**. The group reporting API test expected NCI profit attribution of 15, while the actual subsidiary profit after its translated depreciation produces NCI of 12 (20% of 60); parent-owner attribution remains 68. The assertion has been corrected to 12. This preserves the underlying accounting result rather than weakening the test.

The corrections are committed on the same PR branch. A new exact-head workflow is required; the previous failed run is historical evidence only and must not be reported as a pass.

**Current group reporting implementation:** group cash flow, consolidated changes in equity, translated note schedules with source-date rate provenance, dividend recipient classification, intercompany elimination evidence, cross-statement reconciliation and PDF/XLSX export endpoints are implemented in this branch. Acceptance still needs to pass on the corrected exact head. The group pack currently reports DRAFT/incomplete where source, translation, classification or reconciliation exceptions remain.

**Remaining audit items:** durable group-pack seal/list/reopen snapshot lifecycle; framework-specific recognition/measurement and presentation/disclosure engines; complete qualitative/statutory note matrices; actual-versus-budget/forecast and dimension drill-down; full subledger-to-GL bridges; controlled report issuance lifecycle and export governance across all pack families; independent accounting-policy review; production Neon RLS/runtime-role and recovery evidence; and production release approvals. Framework metadata and passing software tests do not establish IFRS, IFRS for SMEs, US GAAP, IPSAS, PAAB or statutory compliance. No commercial IFRS text/taxonomy integration should occur without the required licensing.


## Group snapshot issuance — implementation added, verification pending (18 December 2026)

A dedicated `GroupFinancialStatementSnapshotService` now stores the exact group five-statement JSON payload under the root company, alongside the authenticated preparer, period, SHA-256 hash and sorted member-company IDs. Freezing membership is important: a later group-tree change must not alter the meaning of an earlier report. The Group API now exposes seal, list, hash-verified reopen, and snapshot-based PDF/XLSX export routes. The UI exposes sealing, saved-snapshot listing, reopen and exports. Snapshot exports read the stored JSON and do not recalculate against current ledger activity. Storage reuses the existing `CompanySettings` append-only reporting-snapshot guard; the new key prefix is covered by the existing `reporting.%snapshot.v1.%` trigger.

PostgreSQL service tests now cover member de-duplication/order, root inclusion, root-company isolation, retrieval/listing and rejection of update/delete. Authenticated API tests cover seal/list/reopen, frozen group membership, repeatable PDF/XLSX and separate export permission. These tests are **implementation coverage only until the new exact-head CI run passes**. Remaining gaps include a full report-issuance state machine (prepared/reviewed/approved/published), explicit preparer/reviewer separation and approval evidence, independent framework-specific recognition/measurement and disclosure matrices, complete source-subledger bridges, production Neon recovery/security evidence and independent accounting-policy review. No statutory or framework certification is implied.

**Control refinement:** snapshot sealing now acquires the same tenant-scoped group-tree transaction lock used by hierarchy mutations, then calculates the pack and captures member IDs before releasing the transaction. This prevents a concurrent restructure from making the frozen membership inconsistent with the report calculation. Seal and PDF/XLSX snapshot export require both `group.consolidation.read` and `reports.export`; list/reopen requires group-read. The Group UI hides seal/export actions without `reports.export`. This remains subject to exact-head CI.

The PostgreSQL acceptance test also reparents a subsidiary after sealing and verifies the saved snapshot still contains the original member-company ID and exact report JSON. This confirms that historical group scope is retained independently of later hierarchy changes.


## Group and Reporting & BI hardening follow-up — 18 December 2026

The group snapshot acceptance now exercises retrieval isolation for both another group in the same tenant and a company in a separate tenant. The immutable-snapshot migration rollback guard has also been widened to cover every `reporting.%snapshot.v1.%` family, including group snapshots; rolling the migration back is refused while any protected reporting snapshot exists. This prevents rollback from silently removing append-only protection around group evidence.

Company statement-pack snapshots and their PDF/XLSX exports now carry a reconciliation-derived issue status. An unreconciled pack is labelled `DRAFT — reconciliation exceptions require review`; a reconciled pack is labelled `RECONCILED — subject to approval`. The status is returned on seal/reopen and included in export metadata. It does not represent approval, publication, statutory sign-off or compliance certification.

The exact-head browser run exposed a strict-locator ambiguity because the same group snapshot hash appears in both the saved-snapshot list and the reopened report. The test now selects the first matching saved-list element before reopening; this corrects the assertion without weakening the underlying workflow. All latest changes remain subject to exact-head CI.


## Reporting, framework and production evidence update — 18 December 2026

### Group report issuance

The current PR implementation includes an append-only, SHA-256 hash-chained issuance event service for immutable company and group statement snapshots. The lifecycle is Prepared → Reviewed → Approved → Published. The authenticated actor is derived by the API; the workflow rejects preparer self-review, reviewer approval, approver publication, invalid ordering, altered event history and duplicate/invalid transitions. Separate review, approval and publication permissions are registered. Group endpoints and the Group workspace expose the issuance timeline and decision actions. Approval/publication fail closed when the snapshot's required reconciliation flags are incomplete.

A new positive PostgreSQL group-lifecycle test was added to exercise four distinct actors through all four states and verify that the saved event hashes can be reopened. Existing tests also cover blocked approval for incomplete group packs, self-review, reviewer/approver separation, immutable event rows and company scope. The new test is not yet verified: the exact final branch head must pass backend/PostgreSQL, migration/hardening/recovery, frontend and Playwright CI. The workflow is implementation-complete at source level but is not accepted until those checks pass. A distinct human accounting review remains required; software role separation is not an accounting opinion.

### Framework-specific accounting and disclosure matrix

Added [docs/FRAMEWORK_ACCOUNTING_DISCLOSURE_MATRIX.md](FRAMEWORK_ACCOUNTING_DISCLOSURE_MATRIX.md), a controlled 24-topic reference matrix mapping IFRS, IFRS for SMEs, US GAAP and accrual IPSAS to their authoritative topic identifiers. It records the edition/effective-date controls, where frameworks have no direct equivalent, minimum recognition/measurement/presentation/disclosure acceptance and required evidence fields. It includes IFRS 18, the 2025 third edition of IFRS for SMEs, FASB ASC and the IPSASB 2026 Handbook plus post-handbook update handling.

This is a requirements index and review scaffold, not a completed accounting engine. Standard-by-standard paragraph mapping, approved accounting treatments, complete note schedules, local adoption, transition, licensing and independent technical accounting validation remain outstanding. No framework may be labelled supported or compliant on the strength of this matrix alone.

### Management reporting and subledger bridges

The existing operational summary, current cash forecast, grant/project budget views and IPSAS 24 budget comparison remain separate capabilities. Generic period-aligned actual-versus-budget and actual-versus-forecast reporting, versioned budget/forecast baselines, scenario assumptions, dimension-aware drill-through and quantified variance explanations are still outstanding. The current cash forecast excludes payroll, tax and other unscheduled flows and is not a full liquidity forecast.

The data-coverage endpoint inventories source populations; it does not reconcile balances. Detailed period-aware source schedules and quantified subledger-to-GL bridges remain required for AR, AP/procurement, cash/bank, inventory/manufacturing, fixed assets, payroll, tax, projects/grants and public sector. Authenticated cross-company/cross-tenant negative tests and browser acceptance must cover every report, filter, drill-through and export.

### Read-only production Neon inspection — 18 December 2026

A fresh read-only inspection of the production project and its default branch confirmed:
- PostgreSQL 18; Neon Free configuration with 0.25–2 CU autoscaling, default scale-to-zero timeout and 21,600-second (six-hour) history retention.
- RLS enabled and forced on 163 of 164 public base tables; the sole exception is PostGIS system table public.spatial_ref_sys. 161 policies cover 161 public tables.
- Runtime role apex_app is a login role with no superuser, create-role, create-database, replication or BYPASSRLS privileges.
- Neon Auth and the Neon Data API are both disabled on the production branch.
- Production branch protection is disabled; project IP allowlist is empty and block_public_connections is false.
- One manual Neon snapshot was visible, dated 9 December 2026. No fresh automated/manual snapshot was present in the returned snapshot inventory.

These are live configuration observations, not proof of authenticated application tenant isolation or a successful recovery. The existing encrypted logical-backup restore rehearsal remains separate from a production Neon PITR/time-travel exercise. Owner-approved RPO/RTO, a witnessed production recovery drill, off-platform backup retention, alert delivery and independent recovery sign-off remain open. No Neon settings, credentials, database contents or production data were changed during this inspection.

### Acceptance and release boundary

- [x] Add framework-specific reference matrix baseline and link it from README.
- [x] Implement group report issuance service, authenticated endpoints and UI actions in the open reporting PR.
- [x] Add a positive four-actor PostgreSQL group issuance lifecycle test.
- [ ] Pass exact-head backend/PostgreSQL, migration/hardening/recovery, frontend and browser verification on the final documentation-inclusive commit.
- [ ] Complete standard-by-standard accounting and disclosure engines and obtain independent accounting review.
- [ ] Implement generic actual-versus-budget/forecast, scenarios, dimension-aware reporting and source-to-GL reconciliation bridges.
- [ ] Complete authenticated tenant/company/group negative acceptance and production Neon recovery/security/release evidence.

No merge, production deployment, statutory filing or framework compliance certification is claimed by this update.

## Engineering cycle update — 18 December 2026

### Implemented on the active Reporting & BI / Group branch
- Added immutable Prepared → Reviewed → Approved → Published issuance events for company and group statement snapshots. Events include actor, timestamp, note/authority reference, previous-event hash and SHA-256 event hash; database mutation protection now includes issuance-event rows.
- Enforced maker-checker separation: preparer cannot review; preparer/reviewer cannot approve; preparer/reviewer/approver cannot publish. Approval/publication fail closed while numerical reconciliations, source exceptions, group qualitative notes or effective framework accounting-engine coverage remain incomplete.
- Added API and browser controls for issuance status and approval trail.
- Added a versioned, effective-dated framework accounting-policy register with separate recognition, measurement, presentation and disclosure-template fields; policy drafts use maker-checker review/approval/publication and prevent overlapping published periods in the same precedence layer.
- Added a separate Zimbabwe PAAB adoption register. S.I. 137 of 2026 prescribes standards from IASB, ISSB, IPSASB, IAESB, IAASB and IESBA; a PAAB Gazette local pronouncement takes precedence over an inconsistent international standard to the extent of the inconsistency. The adoption register is not the accounting framework selector.
- Added group qualitative disclosure templates and a per-entity checklist. Notes are matched by a stable title prefix such as [BASIS-OF-PREPARATION]; conditional disclosures require a documented applicability decision.
- Added company-scoped posted-GL dimension drill-down for cost centres, segments, fund centres and grants.
- Corrected AR/AP reconciliation period-end inclusion and excluded unposted invoice, receipt and payment activity from the subledger bridge; configured control accounts are validated for company, active status and account type.

### Framework coverage boundary
The new rule register stores entity-approved policy decisions and disclosure schemas. It does **not** itself implement or execute all IFRS, IFRS for SMEs, US GAAP or IPSAS recognition/measurement algorithms. CoverageComplete remains false until topic-level engines, tests, presentation mappings and disclosure validations are implemented and independently reviewed. Report issuance remains blocked accordingly. The IFRS for SMEs 2025 third edition and November 2026 amendments, IFRS 18, the 2026 IPSASB Handbook and the authoritative FASB ASC must be versioned by reporting date.

### Production Neon inspection — read-only
- Production branch: PostgreSQL 18.7; 66 migrations, latest 20261213110000_VersionDeploymentProfileApplications.
- 163 of 164 public tables have RLS enabled and forced; the sole non-RLS table is PostGIS spatial_ref_sys. The inspected tenant tables have RLS policies. Runtime apex_app is not superuser, has no BYPASSRLS, CREATEROLE, CREATEDB or replication privilege, and is not a member of the owner role.
- Production branch is unprotected; Neon Free does not permit branch protection. Project IP allow-list is empty, public connections are allowed, and organisation MFA enforcement is off. No access-control change was made because safe IPs and an MFA enforcement/lockout plan were not established.
- PITR history retention is 21,600 seconds (six hours). Only one manual snapshot is listed, dated 9 December 2026; a new snapshot attempt was rejected because the project snapshot limit is reached.
- The existing restore rehearsal branch is based on the 9 December snapshot. It has only five migrations through 20261126165020_AddCustomerOrganisationTenantFoundation and zero RLS-enabled tables; it is not current-production restore evidence and must not be accepted as a recovery test.
- The database-management inspection session reported pg_stat_ssl.ssl=false; this does not establish the TLS state of the application connection and must be verified from the deployed application connection separately.
- A production restore drill from the current schema, current encrypted off-provider backup evidence, RPO/RTO proof, current migration parity and recovery sign-off remain release blockers. No production data, branch or credentials were changed.

### Verification and release gates
All new code remains subject to exact-head backend/PostgreSQL, migration drift/clean install/rollback, frontend, dependency and browser tests. External independent accounting review, PAAB adoption confirmation, production recovery proof and unresolved topic-engine coverage remain open. No merge or production deployment is implied.


### Budget performance and scenario analysis — 18 December 2026
- Added a Reporting & BI budget-performance facade over the existing approved Public Sector Budget Allocation, Grant Budget and Project budget services. The API preserves the basis of each source: public-sector fiscal-year approved allocation vs posted GL actual; grant-to-date budget vs grant-tagged posted GL actual; project-to-date budget vs approved timesheet billable value (not ledger cost).
- Added an assumption-driven management scenario API and Reporting & BI screen. It uses the trailing three calendar months of posted GL income/expense as a baseline and compounds user-supplied monthly growth assumptions for up to 24 months. It is explicitly not an approved budget, statistical forecast, full cash forecast or accounting measurement.
- Reconciliation now blocks historical inventory, fixed-asset and bank reconciliations when only current-position registers are available. Payroll reconciliation is restricted to same-company posted payroll journals and periods on or before the as-of month.
- Still required: periodised commercial/NGO budgets, approved forecast versions, dimension-level budget/actual comparisons, quantified variance explanations, seasonal/backlog/capacity/working-capital/FX assumptions and complete historical inventory/fixed-asset/bank source snapshots. Historical payroll liabilities, PAYE/NSSA, tax, projects, grants and public-sector commitment bridges need dedicated control-account acceptance.

## Exact-head and production evidence update — 18 December 2026

### Group issuance and independent review
The active branch implements a group snapshot lifecycle with Prepared, Reviewed, Approved and Published events. The event trail is append-only and hash-chained; review, approval and publication require distinct actor IDs and separate permissions. A group lifecycle PostgreSQL test exercises four distinct actors and reopening the event chain. Approval/publication are fail-closed while the snapshot reports incomplete reconciliation or policy coverage. This is software maker-checker evidence, not an accounting opinion.

Added [GROUP_REPORT_INDEPENDENT_ACCOUNTING_REVIEW_CHECKLIST.md](GROUP_REPORT_INDEPENDENT_ACCOUNTING_REVIEW_CHECKLIST.md) to prepare a qualified independent review. The reviewer must verify competence, independence, consolidation perimeter, FX, eliminations, NCI, equity, cash flows, notes, source bridges, framework and issuance evidence, and sign a conclusion. No independent review has yet been performed or signed.

### Framework-specific matrix boundary
The four-framework reference matrix and effective-dated entity policy register now enumerate topic references, version/effective-date controls, recognition, measurement, presentation and disclosure policy fields, and a separate Zimbabwe PAAB local-override layer. This is requirements governance, not four completed accounting engines. RecognitionMeasurementEngineComplete, PresentationEngineComplete, DisclosureTemplateEngineComplete and CoverageComplete remain false by design until executable topic treatments, source mappings, transition/comparative behaviour, disclosure schedules and independent validation exist. IFRS, IFRS for SMEs, US GAAP and IPSAS compliance must not be claimed.

### Management reporting and source-to-GL bridges
The Reporting & BI workspace now exposes the existing public-sector approved fiscal-year budget vs posted GL actual, grant-to-date budget vs grant-tagged posted GL actual, project-to-date approved timesheet billable value vs project budget, user-assumption management scenarios and posted-GL dimension drill-down for branch, cost centre, segment, fund centre and grant. Branch drill-down resolves company-owned branches through their assigned cost centres; it does not infer a branch where no cost-centre allocation exists. The grant/project measures are not selected-period GL actuals; the scenario is a management what-if, not an approved forecast or cash-flow forecast. The current reconciliation areas are AP, AR, Inventory, FixedAssets, Payroll, Bank and Tax. Tax compares approved effective-dated VAT/WHT control-account mappings and immutable invoice tax components linked to exact posted journal lines against the full mapped GL control-account movements; unlinked/manual movements remain differences. PAYE/NSSA/AIDS Levy payroll-to-GL reconciliation is now implemented; filing/payment evidence and withholding filing liabilities, grant, project, procurement, manufacturing and public-sector commitment bridges still need dedicated period-aware acceptance. Periodised commercial/NGO budgets, approved forecast versions, dimension-level budget/actual comparisons, quantified variance explanations, seasonality/backlog/capacity/working-capital/FX modelling and complete historical source snapshots remain open. Tax, grant, project, procurement, manufacturing, public-sector commitment and other specialist bridges still need explicit control-account definitions and acceptance.

### Production Neon read-only inspection
Read-only inspection of production project apexerp-ms, branch production, on 18 December 2026 confirmed:
- PostgreSQL 18; 66 rows in __EFMigrationsHistory, latest 20261213110000_VersionDeploymentProfileApplications. The active engineering branch contains 69 migration IDs; three branch migrations have not been applied to production.
- 164 public base tables; 163 have RLS enabled and forced. The only table without RLS is PostGIS spatial_ref_sys. ApexRlsContextSigningKeys and __EFMigrationsHistory have RLS forced but no policies; the runtime role has no SELECT/INSERT privilege on either. spatial_ref_sys is readable by the runtime role.
- 161 public tables have explicit RLS policies. apex_app is a login role without superuser, BYPASSRLS, CREATEROLE, CREATEDB or replication privileges and has no role memberships.
- Production branch protection is disabled; project IP allowlist is empty and public connections are enabled.
- Automatic snapshot schedule is empty. One manual snapshot is listed, dated 9 December 2026. PITR/history retention is 21,600 seconds (six hours).
- The Neon management SQL session reported pg_stat_ssl.ssl=false; this is not proof of the deployed application's connection TLS state. Application-side TLS evidence remains required.
- No production settings, schema, rows, branches or credentials were changed during this inspection.

### Verification
The prior exact-head run 50260037931 passed frontend and migration jobs but failed one backend group-note assertion: it expected a GBP/USD exception before the test fixture introduced the GBP transaction. The assertion was corrected to verify the PPE reconciliation exception already present in that initial snapshot; the later missing-rate scenario continues to assert the future-only GBP/USD exception. The corrected code head is subject to a new exact-head run. No test is accepted from a superseded commit.

### Remaining release gates
- [ ] Green backend/PostgreSQL, frontend, migration/rollback/recovery and browser tests on the final documentation-inclusive SHA.
- [ ] Complete executable framework recognition/measurement, presentation and disclosure engines and independent technical accounting validation.
- [ ] Complete periodised budget/forecast baselines, scenario drivers and dimension-level budget/actual comparisons.
- [ ] Complete tax, grants, projects, procurement, manufacturing, public-sector and other applicable subledger-to-GL bridges.
- [ ] Obtain and record a qualified independent accounting review.
- [ ] Apply the three pending migrations only through a rehearsed, approved production release.
- [ ] Obtain owner-approved IP allowlist, public-connection restriction and MFA/access plan without locking out the deployed application.
- [ ] Establish an affordable current backup schedule/off-platform backup, verify app-connection TLS, and perform a witnessed current-schema recovery drill with approved RPO/RTO and sign-off.

No production deployment, framework compliance certification or independent accounting opinion is claimed.

### Periodised grant budget engineering — 18 December 2026
A new authenticated-company reporting operation, `GET /api/v1/reports/budget-performance/grants/{grantId}/period?from=YYYY-MM-DD&to=YYYY-MM-DD`, now compares calendar-period grant budgets with grant-tagged posted/reversed GL journal activity for the same date range. Monthly budget rows are selected by month overlap; annual budget rows are accepted only for a complete calendar year and only when no monthly schedule exists for that grant/account/year. Annual amounts are never prorated into partial years. Actual-only accounts and annual budget accounts excluded from a partial-year comparison remain visible. The result marks comparisons non-comparable when monthly coverage is incomplete, the requested range is not month-aligned for monthly schedules, annual budgets cannot be used at the selected granularity, or actuals have no matching period budget.

Two PostgreSQL acceptance tests were added for monthly period matching/cut-off and annual-budget non-proration. These tests are committed but have not yet been confirmed by an exact-head CI run. The implementation covers the grant budget periodisation gap only; commercial budgets, approved forecast versioning, project cost budgets, scenario driver breadth and dimension-level budget-versus-actual remain open.

### Payroll statutory liability bridge — 18 December 2026
Added a dedicated `PayrollStatutory` reconciliation area. It reconstructs PAYE, combined employee/employer NSSA and AIDS Levy liabilities from posted payroll-run lines, then matches each component one-to-one to the corresponding same-company posted Payroll journal liability credit. It validates source currency, exchange rate, functional-currency amount, active same-company Liability account classification, duplicate/missing journal legs and unposted payroll runs. No payroll activity is treated as a zero-balance period; draft/unposted runs and posted runs without valid posted Payroll journals remain blocking. Statutory filing acknowledgement and payment evidence remain separate controls. A PostgreSQL test covers a tied three-component bridge and a deliberate PAYE mismatch. Exact-head CI is still required.


### Periodised grant budget isolation acceptance — 18 December 2026
Added a PostgreSQL negative-case test for the selected-period grant budget report. It verifies that actual-only accounts remain visible and make the comparison non-comparable, while draft journals, activity outside the selected period and activity tagged to another grant are excluded. The expected selected-period totals are asserted against the budget and actual account lines. The test is committed on the active Reporting & BI branch; exact-head CI is still required. This does not close the broader commercial/NGO budget, approved forecast-version or dimension-level budget-variance gaps.

### Production Neon recovery/security evidence — 18 December 2026
The production-derived Neon backup and isolated recovery/migration rehearsal passed in GitHub Actions run [#50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455). The backup HMAC/SHA-256 checks passed; restore schema and extensions matched; the isolated copy advanced from 66 to 69 migrations; RLS hardening, runtime-role checks, signed RLS context, forged-bypass rejection and API health 200 passed. Measured RPO sample was 59 seconds and end-to-end restore-to-API-ready RTO sample was 79 seconds. Production was not modified. PITR itself was not exercised. The live security review still records an unprotected production branch, no IP allowlist, public connections enabled, two forced-RLS tables without policies, and no active app session to prove TLS at runtime. Independent signed sign-off remains open. Full evidence and machine-readable artifacts are recorded in `docs/release-evidence/production-neon-security-recovery-assessment-2026-12-18.md`.

## Final production-derived recovery evidence update — 18 December 2026

The daily encrypted Neon backup workflow was run from the active branch. Run [50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455) succeeded:
- Backup-age RPO 59 seconds; restore-to-API-readiness RTO 79 seconds.
- Production-derived encrypted logical backup restored to isolated PostgreSQL 18.7.
- Source backup contained 66 migration-history rows; the active branch migration rehearsal passed through **69 migrations**.
- Post-rehearsal API health HTTP 200; 163 RLS-enabled/forced tables; 161 tenant policies; 139 tenant-key tables; restricted runtime role; signed RLS context valid; forged bypass rejected; company/tenant assignments complete; zero cross-tenant parent links.
- Production database modified=false. Artifact digest and run scope are recorded in docs/release-evidence/neon-production-recovery-2026-12-18.md and the accompanying JSON evidence files.

The 59-second RPO is a single backup-age observation, not the maximum loss window of the daily schedule. The 79-second RTO is an isolated restore-to-health measurement, not a guaranteed SLA. PITR was not used or verified; six-hour history remains untested. Production still has public connections enabled, no IP allowlist and no branch protection; app-side TLS proof is outstanding. No production setting or row was changed.

The specialist matrix catalogue now includes share-based payments, held-for-sale/discontinued operations, insurance contracts, EPS, interim reporting, hyperinflation, exploration/evaluation and social benefits across all four frameworks, with no-equivalent cases explicit. This expands topic coverage only; all engine-completeness flags remain false pending executable treatment, disclosure and independent accounting validation.


### Tax return posting-evidence guard — 18 December 2026
VAT output/input and WHT invoice reports now require each source invoice to reference a same-company journal whose status is Posted. A non-draft invoice with no journal link, a draft journal link, or a journal belonging to another company is excluded. PostgreSQL acceptance now covers these negative cases alongside inclusive period-end and tenant/company isolation. This eligibility guard does not replace the tax-control-account reconciliation, filing acknowledgement, payment evidence or full reversal/credit-note return treatment.


### NGO grant cost-centre budget variance — 18 December 2026
Implemented cost-centre-aware grant budget lines and selected-period reporting. The grant budget API accepts an optional cost centre and validates that it is active and company-owned. The report aggregates posted/reversed grant-tagged journal actuals and periodised budget values by GL account plus cost centre, including unallocated rows and actual-only combinations. Monthly coverage and annual no-proration controls now operate at the account/cost-centre key. Added a unique PostgreSQL dimension-period index with NULLS NOT DISTINCT semantics, a restrictive CostCentre FK, and a PostgreSQL acceptance test covering two cost centres with different budget/actual variances. Migration `20261218150000_AddGrantBudgetCostCentreDimension` and model snapshot were added. Exact-head CI and migration execution are still required. Approved grant budget versions, scenario/forecast versions, commercial budget capability and broader dimensions remain open.

The grants workspace now exposes cost-centre selection when adding grant budget lines and refreshable period start/end controls for the periodised budget-performance endpoint. The result grid displays cost-centre and account-level budget, actual, variance and utilisation, with the comparison basis/comparability status visible to the user. Frontend typecheck/build remains part of the exact-head CI gate.


### Grant budget dimensional reporting implementation — 18 December 2026
Added nullable `GrantBudgetLine.CostCentreId`, same-company active cost-centre validation in `GrantService`, API request support and rate-limit key differentiation, an FK with restricted delete, and a unique dimension-period index using PostgreSQL `NULLS NOT DISTINCT` so unallocated rows cannot duplicate. `GetGrantPeriodAsync` now aggregates grant-tagged GL actuals by GL account and cost centre, keeps actual-only dimensions visible, refuses to prorate annual budgets into partial years, and marks incomplete monthly coverage or unresolved dimensions non-comparable. A PostgreSQL test asserts distinct North/South budget and actual variances. Initial CI exposed migration API/snapshot authoring issues; those were corrected, alongside a pre-existing ambiguous Playwright label selector. Exact-head CI remains required before acceptance.


### Exact-head CI corrections — grant budget and reporting browser — 18 December 2026
The backend compiled on the first rerun after the initial migration/snapshot corrections. The migration drift check then identified the obsolete GrantId-only FK index as redundant after introduction of the composite unique index whose leading column is GrantId. The migration now removes that redundant index, recreates it in Down, and the model snapshot removes the redundant index declaration. The reporting-dimensions browser acceptance passed the corrected exact-label selector and then exposed an assertion that incorrectly expected the account name to be a standalone text node; it is rendered beside the account code in the same table cell. The assertion now uses a substring locator. Fresh exact-head CI remains outstanding.


### Project-to-GL bridge boundary — 18 December 2026
The existing project report compared a lifetime project budget with approved timesheet billable value, explicitly not project cost or GL actuals. JournalLine has cost-centre, fund-centre and grant dimensions but no ProjectId. An incremental GetProjectGlBridgeAsync and authenticated read endpoint now reconcile project budget to posted/reversed expense GL lines only when the project's cost centre is exclusive to that project. If no cost centre exists or multiple projects share it, the GL amount is withheld and the response is non-comparable; it is not apportioned. Timesheet billable value is returned separately. This is a controlled cost-centre bridge, not full project allocation: direct project journal tagging, project-specific purchase commitments/receipts/invoices, payroll/labour actuals, WIP/capitalisation and periodised project budget versions remain outstanding. Exact-head CI and authenticated negative acceptance are required.

### Remaining planning and subledger engineering — 18 December 2026
- Commercial budget versions need period/account/dimension line items, draft-submitted-reviewed-approved lifecycle, distinct actors, immutable approved snapshots, amendment/reforecast lineage and company fiscal-calendar validation.
- Approved forecast versions and scenario management must be separate from the existing unapproved posted-GL what-if scenario; forecast assumptions, scenario baselines, approvals, version comparisons and forecast-vs-budget/actual reporting are not yet implemented.
- Commercial and NGO budget/actual reporting needs a common dimension contract (GL account, cost centre, segment, branch, project, fund/grant where applicable), period coverage checks, actual-only dimensions, currency basis and non-comparability rules. Grant cost-centre reporting exists; project cost-centre GL bridge is partial; public-sector approved budget versions and IPSAS 24 comparison remain a separate statutory workflow.
- Procurement requires exact posted journal links for PO commitments, goods receipts, AP invoices, accruals, payments, reversals and commitment release. Manufacturing requires work-order material issues, labour, overhead absorption, WIP and finished-goods postings reconciled to source records. Public-sector commitments, appropriations, receipts, payments, payroll and budget execution require complete dimension and period reconciliation.
- Framework policy configuration is not an executable recognition/measurement/presentation/disclosure engine. Each framework/topic needs independently validated decision logic, source-data contracts, effective dates, journal/measurement outputs, disclosure schedules and positive/negative acceptance. No framework compliance certification is implied.


### Exact-head follow-up — grant budget and payroll fixture corrections — 18 December 2026
The previous backend run exposed a partial-year grant test that expected an annual budget account row to remain visible even though its amount is excluded from the selected partial period. The reporting service now retains that account/dimension row with zero included budget and keeps the report non-comparable; it does not prorate the annual amount. A payroll statutory mismatch test also edited a posted journal line, contrary to the ledger immutability invariant. The fixture now creates a separate balanced posted adjustment journal to produce the deliberate PAYE mismatch. These corrections, the project GL bridge and its shared/unassigned-cost-centre negative test, and the 70-ID migration inventory correction all require a fresh exact-head CI run. No pass is claimed.


### Direct project attribution and subledger bridge expansion — 18 December 2026
The earlier project bridge depended on exclusive cost-centre attribution because JournalLine lacked ProjectId. Added nullable ProjectId to JournalLine, with a company-scoped project validation in GlPostingService, FK/index, and reversal preservation. Project reports now prefer direct posted/reversed expense line attribution and retain a fail-closed exclusive-cost-centre fallback for legacy journals. WorkOrder, PurchaseOrder and ApInvoice now have ProjectId; manufacturing inventory issues/receipts, GRNs and PO-linked AP expense/GRNI/price-variance/VAT/WHT journal legs carry the project tag. PO project must be in the same company and in Planning/Active state; linked project grant must agree. PostgreSQL tests added for direct project expense reporting, PO/GRN posting and PO-linked AP invoice posting. These changes await exact-head backend, migration and browser/API verification.

Remaining project gaps: payroll employee-cost allocation by approved timesheet/project and actual payroll journal source; labour/overhead absorption evidence and no-double-absorption controls; project-specific commitment ledger and AP payment/reversal bridge; project WIP subledger roll-forward and completed-project cost reconciliation; authenticated project/company/tenant negative tests.

### Manufacturing and procurement implementation boundary
Existing manufacturing code already atomically issues BOM components to WIP and receives finished goods at actual material + labour + overhead cost, with inventory/GL postings. This branch now propagates ProjectId through work-order material issue and finished-goods receipt. However, labour and overhead are currently entered as completion amounts rather than being sourced and independently reconciled to approved payroll/time/overhead journals. Project-specific WIP source-to-finished-goods reconciliation and reversal acceptance remain open. Existing procurement already creates commitments on approved public-sector POs, keeps commitments active at GRN, and realises/releases them against posted AP invoices. The new project tag now follows PO, GRN and AP postings; full project commitment/payment/reversal reporting and broader procurement negative acceptance remain open.

### Public-sector and framework-engine boundary
Existing public-sector code includes original/final IPSAS 24 budget versions, fund-centre commitments/commitment ledger, PO encumbrance, GRN/AP realisation, and accrual/cash actual-source reconciliation. Further work is required to reconcile every appropriation/commitment/payroll/receipt/payment class and all economic/objective classifications into complete statutory schedules with authenticated end-to-end acceptance. Framework policies remain narrative approvals and effective-dated coverage references. Executable topic-level recognition/measurement/presentation/disclosure engines and independent accounting review are not yet complete; no compliance certification is claimed.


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


### Exact-head follow-up — controlled note scope, AP actor context and payroll allocation concurrency — 18 December 2026
The latest code follow-up scopes group note reads to the explicitly requested legal entity while allowing the controlled parent-authenticated group operation to retrieve subsidiary inventory and movement history under the cross-tenant scope. The AP commitment acceptance fixture now supplies its authenticated posting actor, preserving the production requirement that commitment realisation is actor-attributed. Project labour allocation now serialises the unallocated-cost ceiling by company, posted payroll run and employee, in addition to the per-timesheet retry lock; a PostgreSQL integration regression races two separate approved timesheets against the same employee-period payroll ceiling and checks that only one allocation journal can commit. These changes are committed on PR #141. Workflow #50337928627 is pending at exact head `8a8e0be69daabe95a1cbfa94f5bc7f6d932df799`; none of these changes is accepted until the backend, frontend and migration jobs pass on that exact head.


## AP invoice reversal engineering increment — 18 December 2026

- Implemented a permission-protected reversal command for unpaid posted AP invoices. It serializes requests by company/invoice, also takes the AP settlement lock, and uses the existing atomic GL journal reversal. The original invoice and original journal reference are retained; separate compensating-journal, actor, timestamp and reason fields are persisted, and the source invoice is marked Cancelled.
- Supplier payment allocations and AP settlement-component allocations block reversal. The command also checks the expected unpaid balance before posting the compensating journal. VAT/WHT invoice tax-component source records are not deleted or rewritten.
- For PO-linked public-sector invoices, the same database transaction appends a RealisationReversed commitment-ledger event against the exact AP source reference and restores the commitment aggregate. The signed negative RealisedAmountDelta is permitted by the revised database check constraint; original events remain immutable. A fully realised commitment is reopened when a source invoice is reversed.
- Added PostgreSQL race/duplicate and payment-allocation guard assertions, authenticated API endpoint acceptance, and Playwright AP-register interaction coverage. These are implementation tests only until exact-head CI passes.
- Added migration 20261218210000_AddApInvoiceReversalEvidence; migration inventory records 75 IDs / 74 source files. Production migration history and production data have not been changed.
- **Verification status: pending.** Exact-head backend/PostgreSQL, migration clean-install/rollback/reapply, frontend typecheck/build, authenticated API and Playwright runs must pass before this work is accepted. No merge or production release is claimed.



### 18 December 2026 — PPE subsidiary-scope reconciliation correction
The prior authenticated group-reporting regression exposed a mismatch between the PPE translation source and the underlying PPE note schedule. The group pack's FX translator explicitly traversed subsidiary asset/revaluation/depreciation rows, but NotesToFinancialStatementsService.BuildPpeMovementAsync still used normal entity query filters for its category, fixed-asset, revaluation and depreciation reads. Because the authenticated group request remains scoped to the parent legal entity, the subsidiary PPE schedule was omitted and the translated calculation correctly failed closed. The correction applies IgnoreQueryFilters only within the existing GetNotesAsync controlled cross-tenant group scope and retains explicit CompanyId predicates on all four PPE reads. The API acceptance now asserts that the PPE carrying-value exception is absent while verifying the translated closing amount (EUR 110 / USD 165) and separately verifies revaluation and depreciation movements. This is not a relaxation of tenant isolation: group membership and company scope remain enforced by the group service and every source query is constrained to the selected legal entity. Exact-head CI remains the acceptance gate.


### 18 December 2026 — acceptance follow-up
The final-head run passed all frontend/browser and migration/RLS/recovery checks. Backend exposed a stale initial group-note expectation (translation is now complete after PPE scope correction) and stale tracked entity reads in the AP concurrency test. Both test assertions are corrected without relaxing production controls: the missing-rate and unposted-source cases still assert incomplete translation, and reversal state is verified after clearing the earlier EF change tracker. Exact-head backend rerun is required before merge.


### 18 December 2026 — maker-checker API test identity correction
The authenticated group report issuance test's final backend failure was traced to fixture identity claims. TenantMembershipValidator deliberately requires the signed subject, tenant, company, role ID, role name and full permission set to match active database membership. The test had generated distinct actor IDs without seeding users and had supplied descriptive role names/permission subsets that did not match the single stored role. The correction seeds the distinct issuance and accounting-policy actors as active company users, signs the exact stored role name and permission set, and uses separate exact-match roles/users for group-reader and financial-reader negative-permission cases. No production authorization checks were relaxed. Exact-head CI remains the merge gate.


### 18 December 2026 — framework policy coverage test status correction
The latest authenticated reporting test run reached the policy coverage stage after the maker-checker fixture correction. Its final failure was a stale status-string expectation: current service output is “Policy configured — executable accounting treatment not yet linked”, while the test still expected a prior label. The test expectation has been aligned to the live service contract. Coverage completeness and engine-completeness assertions remain false, so no framework certification is implied. Exact-head CI remains required.


### 19 December 2026 — AP reversal and procurement certification consistency
A further AP reversal control was identified during cross-module review: an unpaid posted invoice may already be referenced by an append-only certified procurement payment milestone. Reversing such an invoice without withdrawing the certification would leave procurement evidence inconsistent with AP/GL. PR #142 now checks the procurement lifecycle certification events for the invoice's purchase order and blocks reversal where a certification exists. There is no certification-withdrawal workflow in this increment; the control therefore fails closed and requires an independently authorised withdrawal process before reversal. This is not a claim that procurement certification withdrawal is complete. The PostgreSQL procurement milestone integration test now exercises both sides of the guard: an uncertified invoice is not blocked, while an invoice with a certified milestone is rejected. Tenant isolation is enforced by company predicates in the event queries. Exact-head CI remains required.


### 19 December 2026 — exact-head reporting FX acceptance correction
The full #142 pipeline reached 794/795 backend tests; frontend/browser and migration/security/recovery jobs passed. The sole failure was an obsolete assertion in the inherited Reporting & BI authenticated API test: the group-note translator identifies an intra-group disclosure by its stable schedule, source currency and effective date, while the test expected the human-readable transaction description (the service intentionally uses the transaction ID as the translated record description). The assertion now selects the CHF intra-group transaction disclosure by schedule, CHF currency and 10 January 2026 effective date, while retaining the expected translated amount and CHF rate-source evidence checks. This changes the test selector only, not accounting calculations or tenant controls. Correction commit: 6ddc69709bb772e363a1dbf04fd83730ae5d2526. A new exact-head full pipeline is required; PR #142 remains unmerged until it passes.


### 19 December 2026 — snapshot retrieval response parity correction
The exact-head PR #142 backend run exposed a real API response inconsistency in the inherited Reporting & BI snapshot workflow. Snapshot creation returned `issueStatus` at the response root; retrieval omitted it even though the value is preserved inside the sealed report JSON. The retrieval endpoint now surfaces the stored issue status at the same response level as creation while leaving the immutable report payload and hash unchanged. The existing authenticated API regression already checks response parity. Full exact-head verification remains required; no merge or production release is claimed.


### Framework engineering continuation — 19 December 2026

The following executable slices have now been added to the PR #141 branch. They are engineering increments, not a statement that any framework is fully implemented or certified.

- **Employee benefits:** the engine now covers defined-contribution and short-term benefits, actuarially supported defined-benefit and other-long-term benefits, and termination-benefit recognition triggers. Defined-benefit execution requires a dated actuarial valuation, named/credentialled actuary, framework-specific actuarial method, mortality assumption reference, funded-status values, current/non-current split, sensitivity values and an asset-ceiling assessment for surpluses. Remeasurement is separately exposed as OCI or profit-or-loss under the approved policy election. Defined-benefit valuation and actuarial report production remain external evidence inputs; settlements/curtailments, full demographic sensitivity and payroll/benefit-plan source integration remain open.
- **Grants and transfers:** recipient grant treatments are registered for IAS 20, IFRS for SMEs Section 24 and ASC 958-605 not-for-profit entities only. IPSAS 47 recipient revenue and IPSAS 48 provider transfer expense use distinct treatment codes and role checks. Income grants are matched to posted eligible expense activity; asset grants support deferred-income release and asset-cost deduction presentations. The grant service resolves award amounts, grant-period budget mappings and posted grant-tagged expense lines, rejects actual-only expense accounts and incomplete month/account budget coverage, and routes execution through the published policy service. Cash movement references must resolve to posted grant-tagged journals. US GAAP business entities deliberately fail closed rather than inheriting not-for-profit contribution guidance. Direct receipt/disbursement amount reconciliation, donor-condition subledger lifecycle, repayment and reversal posting, and full source-to-disclosure acceptance remain open.
- **Foreign currency:** the advanced engine now distinguishes monetary closing-rate remeasurement, non-monetary historical-cost translation, fair-value-date translation and foreign-operation translation. Foreign-operation CTA is reconciled using opening and closing rates, transaction-rate income/expense and owner transactions; qualifying net-investment monetary differences in consolidated statements can be classified to OCI. FX sign handling supports asset and liability balances. Existing FX revaluation journal posting remains a separate narrower workflow; rate-source registry integration, lack-of-exchangeability estimation governance, complete group CTA and subledger posting acceptance remain open.
- **Hyperinflation:** IAS 29, IFRS for SMEs Section 31 and IPSAS 10 support item-level restatement of non-monetary balances, equity and income/expense using dated general price indices, plus a net-monetary-position result. US GAAP ASC 830 highly-inflationary entities use a separate reporting-currency remeasurement schedule for monetary items, non-monetary historical-cost items and income-statement items. These schedules still require direct ledger extraction, comparative-period restatement, index-source approval and full financial-statement tie-out.
- **Presentation and disclosures:** framework-specific statement-set requirements and policy-defined statement/disclosure codes are checked against presented statements, mapped/reconciled source lines, comparative information, materiality, note cross-references and source-schedule reconciliation. IPSAS packs additionally accept original/final budget, actual, material variance explanations, budget-to-financial-statement basis reconciliation, appropriation-to-GL reconciliation and independently reviewed service-performance measures. This is a completeness gate over a supplied pack, not yet a complete ledger-driven statement and note generation engine.
- **Policy elections and transition:** the advanced engine distinguishes prospective estimate changes from retrospective policy changes and prior-period errors, requires rationale/evidence and distinct preparer/reviewer/approver identities, and calculates opening-equity and comparative movements. Standard-specific exemptions, first-time adoption schedules and impracticability evidence still need deeper treatment.
- **IFRS 18:** first-application comparative transition requires the preceding comparative period, approved Operating/Investing/Financing/IncomeTax/DiscontinuedOperations mappings, duplicate-account rejection, three distinct transition actors, preserved comparative profit-or-loss totals, MPM reconciliation, operating-expense presentation and required-note completion. Early application must be explicitly approved. Source-ledger comparative reclassification and the full standard-specific transition disclosure set remain open.
- **IPSAS public-sector reporting:** the policy catalogue now includes a dedicated public-sector statement topic. The execution gate requires the IPSAS statement set and notes, IPSAS 24 budget comparison where applicable, budget-basis and appropriation-to-GL reconciliation, and service-performance evidence where required by the entity's approved disclosure policy. Direct appropriation/commitment/subledger source assembly and complete IPSAS handbook disclosure coverage remain open.

The new engine is exposed through a permission-protected advanced framework accounting API; grants are routed through the grant subledger path so their award, budget and posted GL costs are checked. New deterministic tests cover the principal calculation and fail-closed paths. **No exact-head CI result has yet been established for this implementation increment.** No compliance certification, statutory sign-off or merge-readiness claim is made.


### 19 December 2026 — framework execution depth follow-up

Further fail-closed accounting controls have been added to the advanced framework engine:

- **Employee benefits:** long-dated termination benefits now require a positive, evidenced discount rate; multi-employer defined-benefit plans that cannot be reliably allocated separately recognise the contractual deficit-funding obligation in expense and liability, with funding, allocation, withdrawal and wind-up disclosures.
- **Grants and transfers:** IPSAS 47 non-binding recipient resources distinguish recognised revenue from a separately evidenced present obligation. IPSAS 48 provider accounting now requires recipient-performance evidence for binding arrangements or present-obligation evidence for non-binding transfers, reconciles prior-period expense, opening prepayment/payable, current disbursement and current expense to a signed closing asset/liability, and recognises a transfer advance only where an enforceable recovery right is evidenced. Grant repayment requests require a repayment demand and GL reconciliation evidence; the complete repayment journal/reversal lifecycle remains open.
- **Hyperinflation:** IAS 29 / IPSAS 10 now require actual comparative-period item schedules and dated comparative periods, rather than accepting a boolean assertion that comparatives were restated. Monetary and current-cost items are not indexed; historical non-monetary, equity and income/expense items use the reporting-date general price index. ASC 830 remains a separate remeasurement path.
- **Statement presentation and notes:** framework packs now require dated comparative periods and a complete comparative statement-line schedule with approved mappings, reconciled source evidence, a comparative source fingerprint and line-for-line coverage against the current presentation mapping. A comparative-present flag alone is insufficient.
- **Policy transitions:** where full retrospective application is genuinely impracticable, the engine now requires a documented reason, evidence and earliest practicable application date, and explicitly avoids fabricating prior-period or opening-equity adjustments.

These controls are now covered by deterministic regression fixtures. The current PR head must still pass the full backend/PostgreSQL, migration/security/recovery, frontend and browser pipeline. The new calculation contracts remain dependent on approved subledger/actuarial/rate/index source data and accounting-policy validation; they do not themselves post every resulting journal or establish full framework compliance. No independent accounting sign-off, statutory certification, merge or production release is claimed.


### 19 December 2026 — actuarial measurement and IPSAS cash-basis depth

Additional executable requirements now cover:

- Defined-benefit and other-long-term employee obligations are independently calculated from dated, evidenced projected benefit cash flows discounted at their cash-flow-specific rates. The resulting present value must reconcile to the actuarially reported obligation before the opening/closing obligation and plan-asset roll-forwards can be accepted. Long-dated termination benefits require an evidenced discount rate; multi-employer deficit-funding obligations are included in expense and liability.
- IFRS 18 comparative category reclassification from investing/financing to operating now requires an effective-dated, independently approved main-business-activity judgement for investing in assets or providing financing to customers. The judgement must cover the full first application period and be referenced by the affected comparative line.
- Cash Basis IPSAS now has a separate statement-pack execution path for cash receipts/payments, opening-to-closing cash reconciliation, prior-year comparative cash lines, budget-to-actual comparison, third-party payments, external assistance, controlled-entity inclusion/exclusion and restrictions/commitments note schedules. The engine requires reviewed, source-reconciled note evidence and returns incomplete when any schedule fails.

These are still bounded, source-driven execution paths. They do not generate the actuarial projections, establish all controlled-entity judgements, post every transition/grant journal or replace independent technical review. Exact-head CI and external accounting/adoption validation remain release gates.


### 19 December 2026 — measurement, transition and repayment reconciliations

The latest engineering increment tightens several calculation paths beyond evidence flags:

- **Employee benefits:** projected-benefit cash flows are discounted by their dated rates and must reproduce the actuarial obligation. Interest cost is recalculated from the opening obligation and discount rate; IFRS/SME/IPSAS plan-asset interest is recalculated from opening plan assets and the discount rate; US GAAP expected return is separately rate-based and evidenced. Actual plan-asset return must reconcile to interest/expected return plus remeasurement. Plan amendments, past-service cost, settlements and curtailments now require event-specific evidence and are included in period expense/roll-forward treatment.
- **Grant repayments:** IAS 20 repayments reduce unamortised deferred income first, with excess reversed through expense; asset grants deducted from asset cost require the asset carrying value and cumulative grant-related depreciation catch-up. ASC 958 refunds reduce refundable advances before previously recognised contribution reversals. IPSAS 47 recipient repayments settle unsatisfied obligations before revenue reversals. IPSAS 48 provider recoveries reduce cumulative transfer expense and reconcile against current/prior disbursements and prior-period expense. The grant service also requires the repayment amount/direction to match a posted bank journal with a grant-tagged non-bank offset.
- **Foreign operations:** CTA calculations now require separately evidenced opening/closing net assets, transaction-rate income/expenses and owner transactions. The reserve is allocated between owners and NCI; subsidiary partial disposals without loss of control reattribute the relevant parent share to NCI; disposal/loss-of-control events reclassify parent-attributable CTA to profit or loss. Net-investment monetary-item OCI treatment requires evidence of the settlement expectation.
- **Hyperinflation:** opening net monetary position is distinguished from dated net monetary-position movements, avoiding treating every period movement as a closing balance. Historical-cost control amounts must reconcile to the non-monetary restatement schedule.
- **Transitions and IFRS 18:** IFRS 1 opening reclassifications preserve equity and comparative adjustment lines require independent approval. IFRS 18 requires a separately evidenced transition note schedule set and effective-dated, independently approved main-business-activity judgements for investing/financing amounts classified as operating.

These changes are executable controls over supplied, source-backed schedules. They do not replace source-system extraction, full actuarial model production, independent standard-by-standard review or statutory adoption analysis. Exact-head CI and independent accounting validation remain mandatory.


### 19 December 2026 — ASC 832 business-entity government grants

The US GAAP grant profile separates ASC 958-605 not-for-profit contributions from ASC 832 business-entity government grants under ASU 2025-10. The business-entity path validates government-grant scope, probable receipt/compliance evidence, entity classification, effective date or approved early adoption, and the selected transition method. It implements asset-related grants under deferred-income or cost-accumulation approaches, income-related grant matching and immediate support/past-cost recognition, tangible nonmonetary fair-value disclosure, and repayment against unamortised deferred income or asset cost with depreciation catch-up. The path remains dependent on independently reviewed scope, cost, probability, fair-value, transition and posted-GL evidence; it does not claim completion of every ASC 832 disclosure or independent technical validation.


### 19 December 2026 — IFRS for SMEs third-edition transition

A separate 2015-to-2025 edition-transition path now requires the transition opening/comparative adjustment schedules, independently approved requirement assessments, the Section 23 retrospective/prospective election and contract-level evidence for contracts already in progress when the prospective option is selected. It also assesses the November 2026 consolidation exception and, when applied, requires evidence that the SME is a subsidiary of an investment-entity parent producing full-IFRS financial statements and measuring subsidiaries at fair value through profit or loss; the parent name, principal place of business and country are retained for disclosure. The engine enforces the 1 January 2027 effective date and early-application disclosure. This does not replace the separate Section 35 first-time-adopter workflow and remains subject to source-ledger posting and independent technical review.


## Project WIP reconciliation exception hardening — 19 December 2026

Project reconciliation now records invalid/missing WIP asset configuration in its reconciliation explanation instead of reporting only a generic labour-allocation failure. Per-work-order WIP validation failures represented as `InvalidOperationException` are captured as work-order-specific blocking reconciliation exceptions; caller cancellation is still propagated. The project bridge continues to mark the run unreconciled and includes recorded configuration/WIP exceptions in the evidence basis. A PostgreSQL regression test removes the company WIP configuration and asserts that the project reconciliation remains a result-bearing, explicitly unreconciled run with the configuration exception visible. Exact-head CI is pending; this is not yet accepted as passed.


## Reporting and BI verification — 19 December 2026

Exact source head `210894d41e9fcc0a56e120b123643b53a230a243` passed [workflow 50464336417](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50464336417): backend build and all 948 unit/PostgreSQL integration tests passed (0 failed, 0 skipped); frontend typecheck, tests, build and browser acceptance passed; migration drift, clean install, production SQL, rollback/reapply, runtime-role/RLS and recovery verification passed. This documentation commit advances the branch and requires its own exact-head verification before merge.

- Project labour reconciliation requires the exact original posted payroll-allocation journal, immutable allocation audit evidence, matching payroll period, employee, currency and balanced payroll source. Missing WIP configuration and work-order validation failures are recorded as blocking reconciliation exceptions.
- Grant recovery reversals are validated against the exact original journal rather than the original posting direction. PostgreSQL acceptance covers the exact recovery reversal and missing reversal evidence.
- Commitment-ledger sequence gaps and orphan AP realisation evidence are rejected. Framework acceptance covers statement control totals, comparative mapping, IFRS 18 expense analysis, IPSAS external assistance and SME transition elections.
- Passing automated acceptance does not constitute independent accounting certification. Remaining specialised framework coverage, authoritative disclosure review and source-to-ledger lifecycle scenarios remain tracked separately. No merge or production deployment is implied.

## 19 December 2026 — additional BI acceptance hardening

- Group AR/AP ageing translation now requires an eligible same-company posted invoice journal dated by the reporting cutoff; allocation journals must also belong to the same company. Missing or ineligible source evidence is a visible blocking translation exception. Negative or excessive allocations require an explicitly classified credit/reversal lifecycle rather than being silently capped.
- Added PostgreSQL group-pack regression for a posted invoice without a source journal. Additional positive/negative source-to-control-account and reversal scenarios remain to be verified.
- Framework statement-pack duplicate mappings and duplicate cash-basis disclosure evidence now produce incomplete results rather than throwing or selecting an arbitrary record; regression cases added.
- Company and group snapshot retrieval verifies the requested hash against the verified payload, in addition to the existing list and database immutability guards.
- Exact-head CI is required for these changes. The earlier 948-test pass applies only to its recorded earlier commit. Framework disclosure completeness, independent accounting review, group consolidation and source-to-ledger acceptance remain open; no merge or production release is asserted.


## 19 December 2026 — disclosure and group evidence hardening

- CI run 50469059694 passed at cd31e7aec72d5bb8fbc65dacbf31783d0239d468 after correcting the group-notes test fixture. This result does not cover subsequent commits.
- Framework statement-pack disclosure evidence must match the pack's source fingerprint; empty JSON objects are not accepted as schedules. Negative tests cover mismatched source fingerprints and empty schedules.
- Group AR/AP ageing rejects allocations whose receipt/payment and posted journal cannot be authenticated within the same company, rather than silently omitting them. A PostgreSQL regression covers an unposted receipt allocation.
- Remaining: independent framework-by-framework disclosure review and schedule-level content validation; positive and negative control-account and reversal acceptance; consolidated and management analytics acceptance; exact-head full pipeline and release evidence. No merge or production release is certified by this entry.


## Management analytics acceptance hardening — 19 December 2026

- Period-based management performance now returns a complete calendar-month trend, including zero-activity months; a month with no posted activity is no longer omitted from the timeline.
- Management performance now includes net margin and current-versus-comparative percentage movements for revenue, expenses and net result. Percentage movement is left undefined when the comparative base is zero; it is not represented as an infinite or fabricated percentage.
- Management performance and dimension drill-down explicitly scope both journal and account to the selected company. Dimension drill-down excludes year-end transfer journals, consistent with the operating-performance view, and rejects a requested company that differs from the authenticated legal-company context.
- PostgreSQL acceptance now covers zero-activity months, margin and percentage movement calculations, cross-company account-link contamination, and exclusion of year-end transfer entries. Frontend reporting exposes the added margin and movement measures.
- The changes are committed, but remain pending exact-head backend/PostgreSQL, frontend and migration pipeline verification. Management analytics still needs broader approved-budget/forecast integration, KPI definitions and drill-through acceptance before it can be considered complete.


## Management scenario tenant/company isolation — 19 December 2026

- Management scenario execution now enforces the same authenticated legal-company boundary already applied to management performance reporting. A caller cannot supply another company ID within the same tenant to obtain scenario actuals.
- Added PostgreSQL integration acceptance for a same-tenant, different-company request; the request must fail before reading or projecting GL activity.
- This is a source-level hardening increment. Exact-head backend/PostgreSQL, frontend, migration/hardening and browser verification remain pending; no pass, merge or release is claimed.


## Grant period budget actual basis hardening — 19 December 2026

- Periodised grant budget-versus-actual reporting now excludes year-end transfer journals from posted operating expenditure actuals, preventing retained-earnings/closing transfers from distorting programme expenditure variances.
- The PostgreSQL acceptance fixture includes a grant-tagged year-end transfer inside the selected dates and asserts it is excluded while ordinary posted grant-tagged journals remain included.
- Exact-head CI is required; the new regression is not yet accepted as passed.


## Tax source-to-ledger reversal timing — 19 December 2026

- Tax invoice-component balances now respect the effective reversal date. A source invoice journal marked `Reversed` remains in the subledger basis until its posted compensating journal falls within the selected as-of period; once the reversal date is reached, the original component is neutralised. The GL side continues to include posted and reversed journal movements, so historical as-of reports do not prematurely erase an invoice that was still outstanding at that date.
- PostgreSQL acceptance now reverses a VAT-bearing AR invoice, verifies the tax bridge nets to zero at the reversal date, and retains the pre-reversal-period manual control-account difference case.
- Exact-head backend/PostgreSQL and full pipeline verification are required before this correction is accepted.


## Multi-workstream reporting completion increment — 19 December 2026

### Framework-specific disclosure schedules
- Extended the consolidated group qualitative checklist with explicit applicability rows for IFRS 18, IFRS 15, IFRS 16, IFRS 7/9, IAS 12, IAS 19, IFRS 3/10; IFRS for SMEs group reporting and relevant Sections; US GAAP ASC 810, 805, 606, 842, 740, 715, 820 and 850; and accrual IPSAS 35/36/38, 24, 41, 43, 47/48, 39 and 45.
- Framework is not inferred. Each framework-specific row remains an applicability assessment until the entity's effective framework profile, edition and materiality conclusion are evidenced. This intentionally prevents a generic group note from being mistaken for framework-specific completeness.
- Added negative engine acceptance across all four accrual frameworks for foreign-framework grant treatment codes and for policies not yet effective at the reporting date.

### Payroll source-to-ledger reversals
- Payroll statutory reconciliation now includes original payroll journals in Reversed status and validates the exact posted compensating journal: same company/source, original link, equal-and-opposite amounts, currencies, rates and accounting dimensions.
- The statutory subledger remains outstanding before the reversal's effective date and is netted only from the posted reversal date onward. Missing, duplicate or non-exact reversal evidence blocks reconciliation.
- PostgreSQL acceptance reverses a posted PAYE/NSSA/AIDS Levy payroll journal on the following reporting date and proves the prior close remains 193 while the reversal-date close nets to zero.

### Management analytics integration
- Added a company-scoped management dashboard API composing comparative posted-GL performance, operational KPIs, data-coverage indicators and scenario analysis.
- The endpoint can include an explicitly requested approved public-sector budget for a selected fiscal year; it never fabricates a budget from actuals.
- The response exposes supported company-scoped dimension drill-through paths for branch, cost centre, segment, fund centre and grant.
- Added authenticated API acceptance for the integrated response and invalid budget-year rejection.

### Verification
- These changes are committed on the PR #141 feature branch. Exact-head backend/PostgreSQL, frontend/browser and migration/hardening pipelines must pass before these increments are accepted. Independent accounting review and production release approval remain separate gates.
## Cross-workstream engineering round — 19 December 2026

The current Reporting & BI branch received a combined acceptance-remediation batch across tax, payroll, project and public-sector reporting:

- Tax period acceptance now links the active AP return movement to its exact invoice journal reference and supplies a balanced posted journal fixture. The orphan AR tax-component regression now asserts the PostgreSQL same-company posted-invoice-journal guard rejects invalid source rows instead of attempting to persist an impossible orphan.
- Payroll statutory bridge acceptance now seeds an immutable filing snapshot tied to the exact posted payroll run IDs, period, currency, employee count and component totals, with separate ZIMRA/NSSA submission and accepted acknowledgement evidence. The negative unfiled-snapshot case remains in the same test. Zero-liability periods are tested with a complete zero-value statutory return rather than bypassing filing evidence.
- Project GL bridge acceptance now uses a completed project with an explicit end date before comparing lifetime budget and posted direct-project expenses.
- Public-sector dimensional actuals now include only valid company-owned fund-centre, cost-centre and account attribution. Missing cost-centre dimensions are not silently counted as a comparable approved allocation; cross-company cost-centre references are rejected. Fiscal-year configuration is resolved against the authenticated company explicitly and missing configuration produces a controlled validation error.
- IPSAS 24 budget comparison now states the missing/unmatched Fund Centre/cost-centre dimension reason directly in the comparability message.

The previous exact-head run #50479984443 remains historical evidence only: 956/963 backend tests passed, with seven failures. The remediation commits are newer than that run. The GitHub Actions push trigger now includes this Reporting & BI branch so a new branch push can request a complete verification run. No current-head backend/PostgreSQL, migration, frontend or browser pass is claimed. PR #141 remains open and unmerged; do not merge or deploy until exact-head CI passes and all broader framework-engine, source-to-ledger, consolidated-note, management-analytics and production-release requirements are evidenced.


## Reporting & BI continuation — 19 December 2026

- Group note translation no longer silently drops posted income/expense lines whose cost centre lacks a valid same-company segment mapping. The group pack records a blocking segment-note translation exception and therefore cannot present that note as complete.
- Added authenticated PostgreSQL group-pack acceptance with a balanced posted journal assigned to an unmapped cost centre; the test asserts the exception is retained.
- Management scenario analytics now emits a continuous three-calendar-month actuals series. A month with no posted activity is returned with zero revenue, expense and result instead of disappearing from trend output. PostgreSQL acceptance covers this zero-activity month while preserving the actuals baseline and scenario calculations.
- Exact-head verification for the current branch head is queued; neither new acceptance test is marked passed until backend/PostgreSQL, migration/hardening and frontend/browser jobs complete successfully.
- Framework-specific executable recognition/measurement and disclosure schedules, full source-to-ledger lifecycle coverage, consolidated framework-specific presentation and independent accounting review remain open. PR #141 remains unmerged; no deployment is claimed.


## Management dashboard budget and project drill-through increment — 19 December 2026

- The integrated management dashboard now accepts one explicit approved budget scope: a public-sector financial year, a grant, or a project. Multiple simultaneous scopes and empty identifiers are rejected rather than combining unlike budget bases.
- A selected grant is returned as a period-aligned grant budget versus posted grant-tagged GL actual report for the dashboard's selected period. Annual grant budgets are not prorated into partial periods; incomplete monthly coverage and actual-only combinations remain visible as comparability limitations.
- A selected project returns its project GL bridge, preserving posted expense, direct project attribution, exclusive legacy cost-centre treatment, and approved timesheet billable value as distinct measures. The bridge does not mislabel billable value as payroll cost or ledger actual.
- Project is now an executable reporting dimension for direct journal-line drill-through. The project must belong to the authenticated legal company; only posted/reversed same-company journals and same-company GL accounts are included, and untagged activity is not inferred into project totals.
- Added PostgreSQL service acceptance for direct project attribution, exclusion of untagged and other-company activity, and rejection of cross-company project IDs. Authenticated dashboard acceptance now checks project/grant drill-through metadata and rejects conflicting budget selectors.
- Exact-head backend/PostgreSQL, frontend and migration verification remain pending for these latest changes. No merge, accounting-compliance certification or production release is claimed.


## Reporting & BI multi-milestone continuation — 19 December 2026

### Consolidated group presentation and NCI
- Updated the authenticated group-reporting acceptance totals for the balanced EUR 1 unmapped-segment journal. The journal contributes USD 1.50 at the relevant translation rate to consolidated revenue, operating cash movement and closing cash; the test now carries the related net-result and 20% NCI effects through comparative reporting.
- The fixture remains deliberately unclassified for segment disclosure, so the financial totals include the posted journal while the group note separately retains the missing segment-mapping exception. Classification gaps are not used as a reason to silently omit posted ledger activity.

### Management analytics and dimension drill-through
- Added direct project as a supported reporting dimension. Project drill-down validates that the project belongs to the authenticated company and returns only journal lines explicitly tagged with that ProjectId; shared or untagged cost-centre activity is not inferred into a project.
- Added PostgreSQL acceptance for direct project attribution, untagged-cost exclusion, account/company isolation and rejection of a project belonging to another company. The management-dashboard metadata now advertises project drill-through alongside branch, cost centre, segment, fund centre and grant.
- The management dashboard now composes the selected approved grant-period budget or project GL bridge with comparative performance, operational KPIs, data coverage and scenario analysis, while keeping approved budget scopes explicit and avoiding substitution of billable timesheet value for posted project cost.

### AR output VAT credit-note bridge
- VAT output returns now deduct posted AR credit notes only when the credit-note journal is same-company, posted, dated in the selected return period, sourced from AR, and references the exact credit-note number.
- The credit-note journal must contain the exact expected revenue reversal, VAT output and receivable legs, including account, currency, exchange-rate and base-currency amounts. Balanced but additional unauthorised journal legs are rejected.
- A credit note is also required to resolve to its original same-company posted AR invoice journal, with the invoice reference/date and (when configured) the original VAT output credit matching the invoice record. Missing journal links, orphaned invoices and malformed journals are surfaced as VAT-return exceptions rather than silently reducing output VAT.
- Added PostgreSQL acceptance for valid partial credit-note VAT, balanced extra-line tampering, missing original invoice journal and missing credit-note journal link. The output VAT amount is reduced only by the valid source-backed credit note.

### Verification state
- These source and acceptance changes are on PR #141, current head 83577208265faabe907ac14fa97ed8f39baefc99.
- Workflow 50491030459 is pending for this exact head. The earlier run on b3da3816 was superseded by the additional tax negative-case test and does not verify this commit.
- No exact-head pass, merge or production deployment is claimed. Continue to require backend/PostgreSQL, frontend/browser and migration/hardening success before release consideration. Framework-by-framework accounting and disclosure completeness, remaining source-to-ledger lifecycle acceptance, independent accounting review and production release evidence remain separate open gates.


## AP tax source-journal component validation — 19 December 2026

- VAT returns and WHT reports now accept AP invoice movements only when the immutable invoice VAT/WHT amounts reconcile to the exact same-company posted AP source journal tax-control lines.
- VAT input evidence requires the recorded VAT input account to be a same-company asset account, positive debit-only tax lines, matching invoice currency and exchange rate, matching base-currency values, and a summed debit equal to the invoice VAT amount.
- WHT evidence requires the recorded WHT payable account to be a same-company liability account and exactly one credit line equal to the invoice WHT amount, with matching currency, rate and base value.
- Added a balanced-but-misclassified source journal regression whose VAT control debit is one unit below the invoice VAT amount; it must not inflate the VAT return. Exact-head CI remains pending.


## Inventory framework-engine hardening — 19 December 2026

- Inventory execution now rejects unrecognised cost formulas rather than silently applying lower-of-cost-and-NRV to unsupported methods. The executable set is explicitly limited to FIFO, weighted-average and specific identification; US GAAP LIFO/retail remain outside this treatment and require a separately validated lower-of-cost-or-market engine.
- Specific identification now requires an explicit justification and source reference demonstrating non-interchangeable items or project segregation. The evidence reference is included in the disclosure schedule.
- Both lower-of-cost-and-NRV and IPSAS non-exchange current-replacement-cost measurements now require dated valuation evidence, surfaced in the generated schedule.
- Added framework-matrix negative acceptance for unsupported formulas, positive formula acceptance, specific-identification evidence, and missing valuation evidence.
- These are bounded treatment controls, not complete inventory-framework coverage. NRV/replacement-cost valuation methodology, cost-flow calculations and other specialised inventory scenarios still require broader executable schedules and independent accounting review.
- Exact-head backend/PostgreSQL, frontend/browser and migration/hardening verification is required before this increment is accepted. No merge or release is implied.


## Consolidated PPE note period-boundary correction — 19 December 2026

- Group note translation now limits PPE revaluation and depreciation movements to the requested reporting period, inclusive of the period end. Future-dated movements are no longer pulled into an earlier group reporting pack.
- Added PostgreSQL group-pack acceptance with both in-period and subsequent-period revaluation/depreciation records; the pack must include only the in-period movements.
- Exact-head backend/PostgreSQL, migration/hardening and frontend/browser verification remains the acceptance gate. The test is not considered passed until CI completes on the final branch head.


## Consolidated note presentation aggregation — 19 December 2026

Group note schedules now expose a separate presentation-level aggregation alongside the retained company-level translated rows. Aggregation is by schedule and disclosure caption, reports the presentation currency and contributing-entity count, and does not discard the source-company translation/rate evidence. The first PostgreSQL assertion covers PPE movement aggregation and source-detail retention. This is a presentation aggregation layer, not a substitute for framework-specific note rules, intercompany note eliminations, or independent accounting review. Exact-head backend/PostgreSQL, migration, frontend and browser verification remains required.


## Source-to-ledger, group-note and management-analytics continuation — 19 December 2026

- Project labour reconciliation now distinguishes the unique original timesheet allocation from its reversal lifecycle. An allocation is accepted as active only when posted with no reversal, or as reversed only when exactly one same-company posted journal exactly reverses every original line and preserves source, reference, account, currency/rate and dimensions. This avoids treating an exact reversal as a duplicate original allocation while preserving fail-closed handling for malformed or partial reversals. PostgreSQL acceptance covers an exact project allocation reversal; exact-head verification is pending.
- Group notes now expose aggregated presentation amounts by schedule/caption while retaining company-level translated amounts and rate evidence. PostgreSQL assertions cover PPE movement aggregation and source detail.
- Management scenario actuals now include a same-company posted-GL account breakdown with account IDs/codes, journal counts and line counts. Positive acceptance reconciles the account breakdown to the scenario baseline and excludes non-P&L accounts.

These are bounded improvements, not completion of all tax/payroll/project/grant/public-sector bridges, all framework disclosures, or group accounting-policy requirements. Exact-head backend/PostgreSQL, migration/hardening, frontend and browser verification remains outstanding.


## Source reversal and monthly management drilldown hardening — 19 December 2026

- Payroll statutory reconciliation now uses the shared line-by-line exact reversal validator. Reversals must match every original journal line, including account, amounts, base amounts, currency, exchange rate and dimensions; aggregate totals alone no longer establish an exact reversal. PostgreSQL acceptance adds a negative case where a balanced reversal has a changed source currency.
- Project labour reconciliation adds a corresponding negative PostgreSQL case for a project allocation reversal whose currency differs from the original source journal.
- Management scenario analytics now provides monthly account-level actuals alongside three-month account totals. Monthly account revenue and expense must tie to the corresponding monthly actual series; non-P&L accounts remain excluded.
- Group note presentation totals continue to preserve source-company translated detail and rate evidence.

The new tests and query changes require exact-head backend/PostgreSQL, frontend and migration/hardening verification. These changes do not close remaining source-to-ledger bridge, framework disclosure, consolidation elimination or management analytics scope.


## Cross-entity presentation and source-to-ledger acceptance — 19 December 2026

- Consolidated PPE additions are now explicitly tested across two legal entities sharing the same disclosure caption: the group row must sum both translated amounts and report two contributing entities, while company-level movement rows remain distinct by source asset ID.
- Payroll statutory exact reversal and project labour exact reversal both have negative acceptance for a source-currency mismatch despite matching nominal amounts.
- Management analytics adds monthly GL account drilldown, including journal and line counts, and reconciles each month back to the revenue/expense series.
- Latest test additions are pending exact-head verification. Remaining tax/payroll, project/WIP, grant and public-sector bridge coverage, full framework disclosure, elimination exceptions and BI drilldowns remain in scope.


## Management actual source-journal drill-through — 19 December 2026

- Account-level and monthly account-level actuals now include the exact distinct source journal IDs behind each reported amount, in addition to journal and line counts.
- Source identities are retrieved from the same company-scoped, posted/reversed, non-year-end and period-bounded population as the reported balances. This enables reviewers to trace the aggregate back to its ledger evidence without treating counts as sufficient provenance.
- PostgreSQL acceptance now checks that each source-ID list is distinct, non-empty and agrees with its journal count at aggregate and monthly levels.
- This is management-report traceability, not a substitute for source-subledger reconciliation or transaction-level permission controls. Exact-head CI is required before acceptance.


## AP/AR payment and receipt reversal as-of reconciliation — 19 December 2026

- AP and AR invoice subledger populations now retain a source invoice through its historical reporting dates and exclude it only from periods on or after an effective posted compensating reversal.
- AP payment and AR receipt allocations are eligible only until their posted compensating journal becomes effective. A currently reversed settlement therefore remains reflected in earlier as-of periods but is restored to the open invoice balance from the reversal date.
- Added PostgreSQL acceptance covering both AP and AR, checking pre-reversal and post-reversal subledger totals against the complete GL control-account balance.
- This corrects settlement lifecycle timing; it does not close the remaining AP/AR credit-note, FX revaluation, allocation integrity and broader source-evidence cases. Exact-head CI is required.


## Cross-workstream reversal timing and dimensional ledger drill-through — 19 December 2026

- AP/AR reconciliation now reconstructs invoice and settlement eligibility at the selected as-of date using the effective date of posted compensating journals. PostgreSQL acceptance covers invoice and payment/receipt reversals in both AP and AR, with pre- and post-reversal balances tied to the control-account GL.
- Monthly dimensional drill-down rows now include the distinct source journal IDs behind each account/source/currency aggregate. Segment and project PostgreSQL acceptance checks that the provenance is returned with the aggregate.
- Management scenario account totals and monthly totals retain their own source journal ID lists, giving reviewers traceability at both the P&L account and dimension drill-through levels.
- These additions improve lifecycle and evidence traceability; they do not close all procurement accrual/payment reversals, framework disclosure topics, approved commercial forecasts or independent accounting review. Exact-head CI remains required.


## Consolidated intercompany disclosure source evidence — 19 December 2026

- Group intercompany note rows now retain the exact source and mirror journal IDs and independently report each journal's evidence status against the expected sending/receiving legal company.
- Missing links, missing journals, wrong-company journals and non-posted journals are recorded as group-note translation exceptions, keeping the note pack incomplete rather than presenting an unsupported intercompany disclosure as clean.
- Added PostgreSQL group-pack acceptance for a matched intercompany transaction, verifying both source/mirror journal identities and posted evidence statuses.
- This strengthens note provenance; it does not replace the consolidation engine's reciprocal balance and P&L elimination controls or close remaining framework-specific group disclosure requirements. Exact-head CI is required.


## Unified management dashboard budget scope composition — 19 December 2026

- The management dashboard now accepts public-sector financial-year, grant-period and project-budget scopes together when explicitly selected.
- Each budget population remains a separate response object with its own basis and comparability controls. The dashboard does not aggregate or substitute unlike budgets; `BudgetBases` exposes each selected basis while the existing singular `BudgetBasis` remains available as a combined explanatory string.
- Authenticated API acceptance now confirms multiple selectors pass request validation and reach company-scoped service resolution. The fixture uses unknown IDs and therefore expects a scoped conflict, not a successful multi-budget result; valid multi-scope positive acceptance remains to be added.

### Reporting engineering continuation — 19 December 2026
- AP/AR reconciliation now applies effective reversal dates to invoice, settlement and AR credit-note populations; added PostgreSQL before/after settlement reversal acceptance. The fixture was corrected after a test failure caused by querying unsaved seed entities.
- Group segment note extraction now surfaces unassigned and cross-company cost-centre lines as exceptions instead of silently dropping them.
- Management actuals now expose journal-source amounts and counts at account and monthly levels, with reconciliation assertions against the account totals.
- Exact-head verification remains required. Previous backend run failed one new fixture test (986 passed); frontend and migration jobs passed on that earlier head. No merge or deployment authorized by this evidence. Framework disclosure completeness, remaining bridge evidence, consolidated policy and approved-budget integration remain open.


## Management dashboard integration regression and exact-head verification — 19 December 2026

- Browser acceptance now exercises the integrated `POST /reports/management-dashboard` contract rather than the retired standalone scenario endpoint. The mocked response carries the dashboard envelope and nested scenario analysis, and the test asserts the actual endpoint and scope payload.
- Dashboard request composition keeps budget populations independent from the scenario baseline. A single explicit grant or project selector can supply the scenario primary scope when the body has none; multiple grant/project budget selectors require an explicit primary scenario scope. Conflicting implicit primary dimensions fail closed before service execution.
- Exact-head CI on `99b01b2a42e141ec410b623111ea6e4318a911e9` passed all three jobs: backend build and unit/PostgreSQL integration tests; frontend typecheck, unit tests, production build, dependency audits and IFRS 18 browser workflow/permission tests; migration drift, clean-install lifecycle, idempotent hardening, least-privilege runtime/RLS, backup/restore and recovery checks.
- This closes the regression and verification gate for this increment only. It does not certify complete framework-specific disclosures, all source-to-ledger lifecycle bridges, group elimination/accounting-policy completeness, valid multi-budget positive-path integration, or independent accounting review. Those remain explicit engineering and release gates.

## Integrated engineering increment — 19 December 2026

The following implementation and acceptance changes were added to the Reporting & BI branch:

- **Framework disclosure coverage:** a published executable treatment no longer counts toward disclosure-engine completeness when its disclosure template is only an empty JSON object or an empty/invalid schedule collection. Coverage now requires a populated schedule/field/section/disclosure-item collection. The maker-checker integration test covers both an incomplete template and a versioned populated template. Populated configuration still does not imply independent accounting validation or framework certification.
- **Group consolidation:** consolidated P&L elimination now rejects source or mirror journals linked to more than one intercompany transaction. Duplicate journal ownership is reported as an exception and neither transaction is eliminated. A PostgreSQL regression test verifies that duplicate links leave both revenue and expense visible.
- **Management analytics:** the authenticated management-dashboard PostgreSQL integration fixture now exercises a grant budget and a completed-project GL budget bridge together, while retaining the grant as the explicit scenario baseline. The acceptance path asserts separate budget populations and the grant-to-scenario comparison rather than combining the project and grant amounts.
- **Source-to-ledger regression scope:** the existing PostgreSQL suite already contains project payroll-allocation provenance and exact-reversal cases, project/WIP missing-configuration exceptions, grant period/reversal coverage, payroll statutory reversal and filing evidence, and tenant/company-boundary checks. Those existing cases remain part of the exact-head backend verification; this increment does not claim that every remaining statutory, grant, project or public-sector bridge is independently complete.

**Verification boundary:** these are implementation and test additions, not a completed release certification. Exact-head CI for the current branch commit must pass before these changes are treated as verified. Remaining framework-specific accounting policy and consolidated disclosure acceptance still requires full topic-by-topic executable coverage and independent accounting review. No merge or production deployment is authorised by this increment.

## Group accounting-policy consistency and disclosure-evidence hardening — 19 December 2026

- Added a root-company group policy consistency service for the selected jurisdiction, framework and as-of date. It evaluates the root and active subsidiaries, resolves each entity's own effective published policy, and reports topic-level missing policies and semantic divergences.
- The comparison includes edition, standard reference, recognition, measurement, presentation, disclosure template, local authority/instrument/pronouncement metadata, executable treatment and treatment parameters. It does not overwrite subsidiary policies or silently harmonise local statutory overrides.
- Exposed the comparison at `GET /api/v1/reports/group/accounting-policy-consistency`, protected by `group.consolidation.read`. PostgreSQL service acceptance covers a divergent subsidiary policy; authenticated API acceptance covers a missing subsidiary policy and permission denial.
- Tightened disclosure schedule evidence validation: blank strings, nulls, empty arrays and nested empty objects no longer count as prepared schedule evidence. Regression cases cover those false-positive forms.
- These additions are pending exact-head backend/PostgreSQL, migration and browser verification. The group comparison is currently limited to one selected framework and jurisdiction per request; cross-jurisdiction statutory differences, documented group exceptions, topic-by-topic executable disclosure coverage and independent accounting review remain open. No framework compliance certification is implied.

## Further framework disclosure and group policy engineering — 19 December 2026

- Approved statement-pack policy templates can define `requiredDisclosureFields` per disclosure code. The engine validates the configured schema and rejects missing, blank or empty field values in the source-linked schedule evidence. Negative acceptance covers omitted required fields; positive acceptance covers a populated framework-specific schedule.
- Empty JSON objects, blank strings, nulls, empty arrays and nested empty objects are rejected as disclosure schedule evidence.
- Group accounting-policy consistency is available through an authenticated reporting API and a new Group workspace tab. It compares effective policies across the root and active subsidiaries, shows topic-level divergence/missing configuration, and preserves subsidiary policy autonomy.
- The group API/service and browser tests cover divergence, missing policy configuration and permission denial. The selected comparison remains scoped to one framework and jurisdiction per request; cross-jurisdiction group harmonisation and formal acceptance/approval of policy differences are not yet implemented.

**Verification boundary:** the code and acceptance changes are committed, but exact-head backend/PostgreSQL, frontend/browser and migration/hardening results must pass before this increment is treated as verified. The framework disclosure engine still depends on approved policy schemas and supplied evidence; it does not derive every disclosure from subledgers or replace independent technical accounting review.


## Group statement-pack policy integration and cross-workstream acceptance — 20 December 2026

- The five-statement group pack, sealing workflow and current PDF/XLSX exports now accept an explicit framework and jurisdiction context. When supplied, the pack embeds the root-and-subsidiary effective accounting-policy consistency report, including missing/divergent topic status; incomplete or divergent group policy configuration is carried into completion limitations and prevents a misleading complete status.
- The Group workspace resolves the available reporting context and passes the framework/jurisdiction into pack retrieval, sealing and current exports. Saved snapshots retain that exact policy-consistency payload and their PDF/XLSX exports remain based on the sealed report.
- Framework statement-pack templates now fail closed when requiredStatementCodes or requiredDisclosureCodes are empty or contain non-string/blank entries; malformed requirements are no longer silently discarded.
- Comparative consolidated profit movement acceptance now reflects the signed current-minus-comparative result. Management scenario acceptance now seeds and excludes draft, year-end, out-of-period and other-company ledger activity while retaining company-scoped posted actuals.
- Tax source-to-ledger reconciliation now includes evidenced AR credit-note VAT and effective-date-aware exact reversals; the integration test covers manual control-account offsets and historical balances before/after reversal.

**Verification boundary:** these changes are implementation and acceptance additions, not yet accepted as passed. Exact-head backend/PostgreSQL, frontend/browser and migration/hardening CI must pass. Cross-jurisdiction group policy harmonisation, group policy exception approval, complete source-derived framework disclosure schedules, approved-budget-constrained multi-dimensional scenarios and independent accounting validation remain open. No compliance certification, merge or deployment is claimed.


- Group qualitative disclosure checklist now scopes IFRS, IFRS for SMEs, US GAAP, IPSAS accrual and IPSAS cash-basis templates to the selected framework instead of treating every other framework's disclosures as pending applicability work. Generic entity and group disclosures remain in scope; framework-specific applicability is not inferred from company names or charts of accounts. Integration acceptance asserts IFRS inclusion and excludes unrelated IPSAS, US GAAP and SME templates.

- The Zimbabwe PAAB adoption-register checklist is now shown only when the consolidated pack is requested for jurisdiction ZW; non-Zimbabwe IFRS packs do not inherit a Zimbabwe-only disclosure assessment. API acceptance covers this jurisdiction boundary.

## Cross-jurisdiction policy governance and source-derived disclosure evidence — 20 December 2026

- Group policy comparison now treats each company's verified tenant-jurisdiction and reporting-framework profile as authoritative. A topic absent from a company's framework catalogue is classified as not applicable, not as a missing policy; this does not count as cross-framework consistency.
- Shared topics across different frameworks are explicitly marked as requiring group-accountant assessment, with no presumed equivalence. Framework-exclusive topics remain complete only when the applicable entity's policy is configured, and are labelled non-comparable across the other framework(s). The report separately preserves missing policies, local overrides, divergent policy signatures and the root group presentation basis.
- Added PostgreSQL acceptance for a Zimbabwe IFRS parent and US GAAP subsidiary, including a shared revenue topic and an IFRS-only transition topic. Authenticated group-pack acceptance asserts that the API preserves each entity's own framework/jurisdiction and exposes the non-equivalence boundary.
- Group note evidence now counts actual AR/AP ageing rows when supporting IFRS 7/9 and IPSAS 41 risk disclosures. The returned status expressly limits that evidence: ageing does not establish ECL measurement, instrument classification, maturity, concentration or market-risk completeness.
- Lease, income-tax and actuarial employee-benefit disclosure codes now state the missing source schedule explicitly rather than implying that unrelated GL or payroll totals satisfy those requirements. Added focused source-evidence regression tests.
- Consolidation acceptance remains grounded in the existing FX, reciprocal elimination, duplicate journal ownership, unmatched/orphan, wrong-company, NCI, equity attribution and group-pack API tests. No consolidation exception is silently converted into an elimination.

**Verification boundary:** latest documentation-inclusive code head `23ede17380905a25158913c8de89f41c432d8f83`; exact-head GitHub Actions push run `50554006989` is pending. Do not mark these additions accepted until backend/PostgreSQL, migrations/hardening, frontend and browser jobs pass on this exact head. Still open: governed approval and resolution of policy differences, source models and complete executable schedules for leases, current/deferred tax, actuarial benefits, ECL and other topic-specific disclosures, full consolidated-note review, and independent accounting validation. No framework compliance certification, merge or deployment is claimed.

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
## Additional engineering corrections — 20 December 2026
The latest implementation round closes four integration/control defects across different workstreams: (1) lease right-of-use asset FX is now included in the roll-forward and exposed to dated movement FX and GL-line reconciliation; (2) Level 3 fair-value assets and liabilities have separate movement schedules and cannot be netted into one unsupported roll-forward; (3) IAS 7 intercompany cash elimination validates journal ownership against declared transaction counterparties; and (4) actuarial sensitivity assumptions must be unique. Regression tests have been added. No exact-head test run or independent accounting review is asserted by these changes.
- Credit-loss schedule support discovery now aligns with the implemented framework-specific measurement methods for IFRS, US GAAP, IFRS for SMEs and IPSAS accrual. The selector no longer hides non-IFRS implementations behind an IFRS-only predicate.
- The tax source schedule now reconciles deferred tax asset and liability movements independently by jurisdiction, tax authority and currency, and validates row-level source references. Group translation exposes each non-zero deferred-tax opening/movement for dated FX and ledger evidence; missing or mismatched roll-forwards prevent deferred-tax completeness.
- Null schedule payload sections now fail closed across lease, tax, actuarial and fair-value calculators. Credit-loss treatment discovery preserves the legacy IFRS provision-matrix code while adding explicit CECL, IFRS for SMEs and IPSAS accrual support.
- Group IAS 7 cash eliminations validate both intercompany transaction counterparties and netting-batch payer/payee ownership before offsetting cash journals.

## ECL framework-treatment routing audit — 20 December 2026
The policy engine and group-note executor now distinguish the IFRS 9 simplified-approach provision matrix from general IFRS 9 staging and non-IFRS credit-loss models:
- Only `ifrs.financial-instruments.ifrs9-ecl-provision-matrix` invokes ageing-band scenario validation and group AR ageing calculation.
- General IFRS 9, CECL, IFRS for SMEs and IPSAS credit-loss treatments use their own method catalogue and are not silently executed through the provision-matrix calculation.
- The generic controlled credit-loss source-register path requires an exact match between the published treatment code and the register method. It does not accept the provision-matrix code, which is executed through the separate posted-AR ageing path.
- Acceptance coverage includes a positive general IFRS 9 policy without matrix parameters, invalid provision-matrix scenario weights, and explicit rejection of policy/method cross-routing.
- Exact-head CI and PostgreSQL acceptance remain required; this is an implementation update, not a test-pass or accounting-validation claim.
