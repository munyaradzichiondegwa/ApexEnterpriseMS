<p align="center">
  <img src="docs/images/apexerp-hero.png" alt="ApexERP: Integrate. Optimize. Scale." width="100%">
</p>

<h1 align="center">ApexERP</h1>

<h3 align="center">Integrate. Optimize. Scale.</h3>

<p align="center">
  A multi-tenant ERP platform for businesses, NGOs and public sector institutions, bringing finance, operations, people and compliance onto a single ledger.
</p>

<p align="center">
  <a href="https://apex-enterprise-ms.vercel.app"><b>Live demo</b></a> |
  <a href="#features">Features</a> |
  <a href="#getting-started">Getting started</a> |
  <a href="#configuration">Configuration</a> |
  <a href="#documentation">Documentation</a>
</p>

<p align="center">
  <img alt=".NET 8" src="https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white">
  <img alt="Next.js 15" src="https://img.shields.io/badge/Next.js-15.5-black?style=for-the-badge&logo=next.js&logoColor=white">
  <img alt="PostgreSQL 16" src="https://img.shields.io/badge/PostgreSQL-16-336791?style=for-the-badge&logo=postgresql&logoColor=white">
  <img alt="TypeScript 5" src="https://img.shields.io/badge/TypeScript-5-3178C6?style=for-the-badge&logo=typescript&logoColor=white">
  <img alt="MIT License" src="https://img.shields.io/badge/License-MIT-green?style=for-the-badge">
</p>

<p align="center">
  <a href="https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/workflows/build.yml">
    <img alt="Build" src="https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/workflows/build.yml/badge.svg">
  </a>
</p>

---

## Contents

- [Overview](#overview)
- [Features](#features)
- [Architecture](#architecture)
- [Getting started](#getting-started)
- [Configuration](#configuration)
- [Security and multi-tenancy](#security-and-multi-tenancy)
- [API](#api)
- [Testing](#testing)
- [Deployment](#deployment)
- [Documentation](#documentation)

## Overview

ApexERP's operational modules post to a shared double-entry ledger, so finance, payroll, inventory, procurement, manufacturing, projects, grants and public sector budgets feed one set of books. Each company's data is isolated, and related companies can be consolidated into a group.

| Organisation | Typical use |
|---|---|
| **Businesses** | Accounting, receivables, payables, inventory, manufacturing, payroll, CRM, fixed assets and group reporting |
| **NGOs** | Grants and donors, restricted funds, indirect cost recovery, grant-level serialised sub-award commitments and disbursements, closeout reconciliation; grant currency defaults to the active donor's transaction currency (then company functional currency), sub-awards default to their parent grant currency, and grant/sub-award/disbursement capture shares the company-accounting-configuration lock with currency changes, beneficiaries and donor reporting |
| **Public sector** | Fund hierarchy, appropriations, append-only PO commitments and authorised adjustments, IPSAS cash-budget execution actuals from reconciled bank, AR/AP and authenticated external-cashbook sources, source allocations and independent certification, reversal evidence, budget comparison and procurement/asset verification. Payment-milestone certification requires independently accepted quantities tied to the exact PO line and its original GRN inventory movement and posted journal; a detached or altered GRN source cannot support a certified cash claim. Cash actual allocation, submission, certification, reversal, cashbook matching and transfer reservation are serialised against shared source/row locks to prevent a split receipt/payment being certified or reused while another source action is in progress. External-cashbook AR/AP matching verifies the exact source kind, internal document reference, date, balanced posted journal and absence of every direct reversal sibling; bank-transaction matching applies the same all-sibling reversal rule. Budget versions, fund-centre appropriations, functional-currency commitments, budget reconciliations, expected cash sources, source submissions, allocations and execution actuals are captured under the shared company-accounting-configuration lock. |

## Features

### Finance and accounting

| Area | Current implementation |
|---|---|
| **General ledger** | Configurable chart of accounts, cost centres and financial dimensions; new GL accounts default to company functional currency unless an explicit account currency is supplied; bank-designated accounts are restricted to Asset type before cash-equivalent classification is applied; authenticated sessions carry the selected legal entity's functional currency into financial dashboards, reconciliation, audit, governance and operational entry defaults, and amount formatting never silently labels an unknown currency as USD; controlled journal preparation, approval, posting and reversal; trial balance and ledger integrity checks; monetary-item and cash-flow account classifications cannot be retroactively changed after posted activity, and classification/activation changes are audited and serialized against GL posting; effective-dated FX rates, direct/inverse FX rate-tolerance controls and rounding in the entity's functional currency, IAS 21 monetary-item revaluation that carries forward prior posted functional-currency adjustments and nets controlled revaluation reversals; revaluation and realised AR/AP settlement accept only effective rates with independent approval, a named source and source-document reference, so unapproved, stale, future or provenance-incomplete quotes cannot drive ledger adjustments; the shared selector applies the same approval/provenance gate to manual journals, payroll, sales-order invoicing, AR/AP historical ageing, ECL and group translation; the configured maximum-rate-age gate is enforced for manual journals, payroll, sales-order invoicing, IAS 21 revaluation and realised AR/AP settlement, with direct/inverse quotes resolved by effective date and manual-override precedence; company functional-currency changes are serialized and blocked once currency-bearing accounting, project, inventory, grant, public-sector, tax, bank-import or reporting source records exist, including implicit-currency tender bids, billable project timesheets and unposted measurement registers; period close and fiscal-year close workflows; idempotent year-end close results reject journals with any direct reversal sibling. |
| **Receivables** | Customer master, invoices, receipts, historical ageing reconstructed from exact posted invoice journals and dated receipt allocations, including partial/full settlements and source-linked invoice reversals at their effective dates, and statements; sales-order conversion; source-linked customer returns and AR credit notes with inventory/COGS, VAT and AR-control reconciliation, with credit-note reversals reconstructed in their effective historical periods; credit limits/overrides and expected-credit-loss workflows. AR invoice capture acquires the shared company-accounting-configuration lock before reading customer and accounting dimensions, then rejects inactive customers, invalid ISO currency/exchange rates, empty or non-positive lines, and foreign/non-income ledger, project or inventory dimensions; posting rechecks customer eligibility; invoice numbers are allocated inside a transaction-scoped company/prefix lock with persistence to prevent concurrent duplicates; receipt settlement requires the exact same-company posted, unreversed AR invoice journal; the legacy ECL provision-matrix workflow now reuses the historical invoice/receipt/credit-note/reversal population, translates foreign-currency exposures using dated IAS 21 closing-rate evidence, snapshots the selected rates, and posts the allowance movement in company functional currency. ECL runs reject future reporting dates and duplicate company/reporting-date calculations under a transaction-scoped lock; prior allowance movements are rolled forward only from the latest posted run strictly before the selected reporting date, preserving correct backdated measurement. Approval and posting are serialized per run, require independent preparer/approver/poster identities, and revalidate same-company active posting accounts and their expense/contra-asset classifications. |
| **Payables** | Supplier invoices, payments and payment runs; PO/GRN/AP three-way matching and discrepancy controls; serialized supplier bank-detail verification and payment release; historical supplier statement reconciliation in functional currency using dated invoice, payment, credit and reversal evidence; withholding schedules; supplier-return credit notes linked to exact return, GRN, PO and AP invoice lines; every credited return line revalidates its exact GRN inventory movement and posted journal; source AP journals are reconciled to invoice, VAT, WHT, currency and functional-currency amounts before credit creation; VAT/WHT returns include supplier-credit note adjustments at the credit-note transaction-date rate, independently validate the source invoice's historical-rate tax journal, and retain exact reversal evidence; VAT/WHT, AP-control, settlement application and reversal controls revalidate exact posted and unreversed source and target journals. Active credit applications and active supplier credit notes prevent source invoice reversal; after a supplier credit note or credit application is reversed, the affected source/target AP invoice reversal cannot be backdated before that linked reversal date. Posted AP payment reversals are available in the payment register only to users with the independent GL journal-reversal permission; the API verifies the original posted journal and rejects an existing reversal. AP invoice capture acquires the shared company-accounting-configuration lock before reading supplier, purchase-order and accounting dimensions; AP payment release also requires a valid payment date and three-letter ISO currency before supplier, invoice and bank-origin settlement; normalized supplier invoice-number and same-supplier, same-currency amount/date duplicate checks are revalidated under transaction-scoped locks, AP document numbers are allocated atomically with invoice persistence, and posting rechecks supplier activity while preserving the WHT amount captured on the draft; payment allocation also requires the exact same-company posted, unreversed AP invoice journal; PO-linked AP activity requires an explicit, evidenced AP-supplier-to-procurement-vendor crosswalk. Project-linked AP invoice posting, supplier-return credit notes, AP payments, revaluation and realised-FX settlement preserve project and configured cost-centre attribution through exact source-linked reversals. Cross-project supplier-credit applications clear both source and target AP-control dimensions, with FX differences and reversals tied to their originating projects and cost centres. AP ageing, reconciliation and period-close checks validate the same application journal, reversal chain and source/target project dimensions; every direct reversal sibling, including non-posted siblings, is considered before settlement evidence is accepted. A filtered unique PostgreSQL index enforces one non-reversed credit note per company, supplier return and source AP invoice under concurrent writes; the service-level return lock and descriptive trigger remain additional controls.  IAS 7.44F–44H supplier-finance arrangement register links posted AP invoices to provider settlements only when the exact posted AP source journal has no direct reversal sibling, including draft siblings; link creation serializes against invoice reversal, and AP reversal is blocked while provider-payment events remain linked to the supplier-finance liability; the register captures contractual terms, statement-of-financial-position classification and comparative payment-date ranges; disclosure remains explicitly incomplete until provider-liability opening/closing balances, repayment/reclassification journals and required FX evidence reconcile to the ledger. Provider-payment references are case-insensitively unique per company and liability at the PostgreSQL index level, closing the concurrent case-only duplicate gap; every provider settlement requires a provider-statement evidence reference, rejects future-dated or pre-invoice/pre-arrangement payment events, serializes settlement attempts per liability, and revalidates that the linked invoice remains posted and its exact original AP journal is still posted, correctly referenced, and has no direct reversal sibling; provider-payment posting also serializes against AP invoice reversals and direct settlements, uses the residual AP supplier-payable balance after direct payments and approved credits, and the ordinary AP payment path includes recorded provider-paid amounts in its remaining-balance guard to prevent double settlement; the database liability-row lock independently enforces the cumulative supplier-payable ceiling under concurrent inserts, with race-time ceiling violations returned as a controlled client error. |
| **Cash and bank** | Bank accounts, statement import and source validation, matching, reconciliation and independent certification. Bank-account creation defaults the mapped GL account to IAS 7 cash-and-cash-equivalents classification, but entity, group and consolidated cash statements include only Asset GL accounts explicitly carrying that classification; legacy bank flags without valid classification are surfaced as exceptions rather than counted as cash equivalents; the same invalid-classification predicate is shared by entity and group statements, including non-bank GL accounts incorrectly labelled as cash equivalents; petty cash and cash forecasting. AR receipts and dividend payments retain their originating bank account and create linked, unreconciled cashbook transactions from their exact posted journals; bank-account mapping, currency and ambiguity are checked. Dividend declarations default to company functional currency and use the dated declaration rate; foreign-currency payments use the settlement-date rate and post realised FX gain/loss against configured FX accounts; payment is blocked unless its original declaration journal remains posted and exactly one bank-register mapping exists. Bank-account setup runs in a transaction under the company-configuration lock and a bank-GL mapping lock, requiring one active, bank-designated Asset GL account per register record and inheriting the GL currency. Bank-statement and external-cashbook imports and matching operations acquire the same company-configuration lock before their source/batch locks, so currency changes and GL reversals cannot race statement/cashbook source validation. Displayed register balances are derived from posted/reversed same-company ledger lines in the account currency, not a stale independently maintained balance. Petty-cash replenishments also create an exact-journal-linked unreconciled bank transaction and require one registered source bank account in functional currency. Bank reconciliation certification rechecks the bank ledger and unreconciled cashbook totals under an account-scoped lock, rejects stale preparations, and refuses certification while any unexplained statement-to-book difference remains; reviewer notes cannot substitute for a reconciled balance. Petty-cash funds and vouchers enforce Asset/Expense account classifications, and petty-cash journals use the company's configured functional currency rather than a hard-coded denomination, and voucher/replenishment postings serialize against the same fund balance. Posted Manual/Bank journals can be registered once as unreconciled cashbook movements; the bank-statement reference is captured separately and the cashbook debit/credit signs are mapped inversely to the bank GL movement. The forecast includes a trailing posted-ledger baseline and scenario assumptions; it is not an approved budget or a complete statistical cash forecast. |
| **Fixed assets** | Asset register with normalized physical tag/barcode/RFID capture and company-scoped duplicate prevention; separately captured acquisition and available-for-use dates, with depreciation commencing from the available-for-use date under IAS 16 and legacy records falling back to acquisition date; parent/component relationships; acquisition- and disposal-journal source linkage; depreciation, revaluation, impairment, component cost allocation; physical verification batches with found, missing, unregistered and condition-changed tag results; lifecycle/control-account reconciliation of acquisition source cost, disposal gross cost and accumulated depreciation to original journals and subsequent component/valuation movements, including exact acquisition-journal cost agreement after posted parent-to-component cost transfers; active lifecycle sources are invalidated by any direct reversal sibling, including draft or duplicate siblings; acquisition links must identify the exact posted AP invoice asset-cost line or asset-specific opening journal line, not merely a same-date unrelated manual debit; cash disposal proceeds posted to a bank-designated GL account create an unreconciled BankTransaction linked to the exact disposal journal and require one registered bank-account mapping; receivable-account proceeds remain non-bank movements; all disposal proceeds must use a functional-currency GL account, and neither asset-cost nor accumulated-depreciation control accounts may be selected as proceeds accounts. Disposal requires active, postable same-company asset-cost and accumulated-depreciation control accounts and an exact posted Assets-source journal assigned to an accounting period containing the disposal date, depreciation-journal source/reference/accounting-period/date, functional-currency and base-value agreement, and exact expense/accumulated-depreciation amounts by cost centre, and disposal-date agreement with acquisition chronology and the exact posted disposal journal date; disposal lines must also reconcile to functional currency, unit exchange rate, exact base amounts and asset cost centre. |
| **Accounting schedules** | Accruals, prepayments and IFRS 15 revenue-contract creation are serialized with company accounting-configuration changes; foreign-currency accrual and prepayment postings use the dated transaction rate, while revenue billing and recognition resolve the applicable posting-date rate; inventory NRV assessment and ECL source capture use the same company lock; ECL schedules accept an empty receivables population only with an explicit evidence-linked nil assessment, while income-tax schedules require a separately evidenced nil assessment when no temporary differences exist; ECL still reconciles the complete posted receivables population; NRV and ECL posting use the company functional currency; inventory valuation controls and source-to-ledger reconciliation; IAS 7 cash-flow reporting includes only explicitly classified cash-and-cash-equivalent GL accounts (a bank-account flag alone is insufficient), traces depreciation and profit-or-loss impairment adjustments to exact source journals, validates every direct depreciation-reversal sibling against the shared line-level ledger reversal validator (including duplicate, draft and altered compensating journals), reflects only verified reversals in their effective reporting periods, and flags unsupported journal links; entity and group schedules allocate mixed operating/investing/financing journal legs only when the category amounts reconcile to the cash movement, remove investing/financing P&L effects from indirect operating cash flow, reject ambiguous evidence and separately disclose supported non-cash investing/financing transactions without double-counting both journal legs; GL account setup identifies interest paid/received, dividends paid/received and (for US GAAP) capitalised-interest payable accounts explicitly; paid capitalised interest is included in interest-paid cash flows under IAS 7.32 and classified using the approved IAS 7 policy or IFRS 18 main-business-activity/P&L rules; where related interest expense spans multiple P&L categories, the approved single-category policy choice must be one of those associated categories; IPSAS capitalised-interest treatment remains blocked pending framework-specific implementation; US GAAP retains the ASC 230 investing classification for qualifying PP&E and other productive assets; bank accounts default to cash equivalents and historical posted accounts protected from retroactive reclassification, with GL posting and account reclassification serialized on the same account-scoped transaction lock; for pre-IFRS 18 periods, an effective-dated IAS 7 policy register records the permitted interest-paid/received and dividends-paid/received classifications, requires rationale/evidence and independent approval, rejects overlapping policies and is shared by entity and group cash-flow engines; missing or ambiguous policies surface as classification exceptions; IFRS 18 entity and group statements instead resolve the related cash flows using the effective-dated approved main-business-activity profile and P&L category, requiring one approved policy choice when related items span multiple P&L categories, and surface missing or conflicting evidence as classification exceptions. Income-tax source schedules reconcile current tax payable and separately recognise current tax overpayments/prepayments as a current tax receivable, with ledger-mapped opening balances, prepayments, refunds and applications; they also require an evidence-linked nil assessment when no temporary differences exist, because an empty deferred-tax schedule alone is not proof of completeness. For full-IFRS periods beginning on or after 1 January 2027 (or an earlier period covered by an effective published IFRS 18 profile), the indirect method uses the IFRS 18 operating-profit-or-loss starting subtotal; incomplete presentation mappings, unsupported discontinued-operation allocation, or income-tax expense without approved tax cash-flow control-account evidence keep the report in exception status. IAS 7 financing-liability movement disclosures reuse the entity cash-flow engine's exact historical cash-journal reversal-evidence gate, so draft, duplicate, altered or otherwise invalid reversal siblings block the financing-liability reconciliation rather than being silently included. |

### Operations and people

| Area | Current implementation |
|---|---|
| **Inventory** | Warehouse-specific balances, transfers and warehouse-boundary controls; evidenced allocation of existing opening stock to warehouses without reposting company stock value, preserving FIFO cost layers and lot/serial/expiry quarantine identity; FIFO and weighted-average costing; sales reservations and controlled fulfilment; independently posted physical counts and variance reconciliation; lot/serial/expiry traceability; FEFO issue selection for expiry-tracked stock; lot quarantine, independent release history and expiry alerts; expiry write-offs require the exact quarantined source lot and proof that it was expired on the write-off date; stock, movement, layer and valuation reconciliation; general-ledger-only reversals of inventory NRV, obsolescence and write-off journals are blocked because they cannot restore the affected cost layers or physical stock, so NRV must be reassessed and write-off recovery must be evidenced through a controlled physical count and stock adjustment. Unmatched legacy movements and exceptional tracked-stock adjustments still require controlled source reconciliation before they can be relied on. |
| **Supply chain** | Vendor and purchase-order lifecycle, approval, goods receipt, GRNI/PPV, line-level three-way match and procurement lifecycle reconciliation; supplier qualification/performance measures; source-linked partial supplier returns and full-GRN reversals restricted to source goods receipts with complete inventory-movement and posted-journal evidence; FIFO layer reversal and AVCO price-variance journals; invoiced-return AP credit-note creation/posting with VAT/WHT, AP-control, settlement application and reversal, with historical chronology guards for application reversals and replacement credit notes. Supplier quality scoring depends on complete accepted/rejected receipt-inspection evidence; procurement reconciliation excludes posted AP invoices, payments and supplier credits that have any direct reversal sibling, and only counts reversed settlement amounts when exactly one posted line-level reversal validates; PO-linked AP activity requires an explicit AP-supplier-to-procurement-vendor crosswalk. |
| **Manufacturing** | Bills of materials and production work orders; production-warehouse issue/receipt; persisted work-centre routing operations; finite-capacity reservations, scheduling and rescheduling; operation start/completion; operation, independent reinspection of posted rework, and final inspections; terminal disposition requires reconciled rework, carries forward rejected quantities, and locks subsequent inspection and rework preparation; controlled scrap and rework preparation, independent approval and posting; rework and scrap posting and reinspection enforce source-inspection and posted-journal accounting chronology; production completion revalidates each scrap/rework journal's exact record reference, WIP/expense account roles, amount, functional currency, cost centre, project and grant dimensions; final disposition cannot predate earlier inspections, and completion cannot predate final disposition or its posted journals; scrap valuation uses consistent six-decimal rounding; standard-versus-actual production variance records/journals and WIP reconciliation. Customer work-centre calendars, capacity, standard costs and quality criteria must be configured and validated against factory practice. |
| **CRM and sales** | Auditable lead progression, sales orders, effective-dated order-to-invoice conversion, inventory reservation and fulfilment, controlled cancellation, and source-linked customer returns/AR credit notes with inventory/COGS, VAT and AR-control reversal. |
| **Projects** | Project budgets and tasks with predecessor dependencies; project budget capture shares the company-accounting-configuration lock, and non-zero project budgets prevent later functional/base-currency changes; timesheet submission/approval and labour allocation; resource plans with measured actuals reconciled to approved timesheets, project-tagged stock issues or goods receipts backed by exact GRN inventory movements and posted journals, net of posted supplier returns whose source GRN evidence remains intact; milestone approval and partial AR billing; milestone credit-note linkage reconciles exact posted revenue, VAT and AR-control journal legs (including source-line tax allocation) before reducing project revenue, rejects every direct reversal sibling on invoice and credit-note sources, and project closeout revalidates the linked journal, currency and amount rather than trusting the saved credit allocation; source-linked project-cost journals preserve the project's grant dimension across timesheet, inventory and vendor-plan costs, and require AP invoice grant dimensions to match the project; controlled closeout evidence and reconciliation before project closure, with independent approval invalidated when reviewed source evidence changes, including the complete completed-resource-plan commercial basis (planned and actual quantities/costs, employee-plan reconciliation to current approved timesheet hours and prevention of overlapping resource plans that would double-claim source actuals, resource identity, dates, approval/completion actors and timestamps), and the workspace requiring renewed approval before closure. |
| **HR and payroll** | Employee and department lifecycle, leave, payroll preparation/review/posting, payslips, effective-dated statutory packs, PAYE/NSSA/AIDS Levy calculations and statutory-liability reconciliation that rejects non-posted, duplicate or altered direct reversal siblings and nets only one exact posted reversal in its effective period; omitted employee, payroll-run and statutory-filing currencies default to the company functional currency, while statutory bands and rates are currency-specific rather than silently defaulting to USD; statutory-rate approvals and country-pack publication serialize with payroll calculation, overlapping effective periods fail closed, PAYE schedules are checked for one active version, valid bracket ordering and coverage of each employee's gross pay, country-pack activation bounds new schedules around future versions, and payroll drafts are recalculated before posting if salary, statutory rates or allocation dimensions have changed. Statutory payment confirmation is linked to the exact posted tax-liability clearing journal, registered bank transaction and independently authenticated, completeness-certified statement row; amount, date and bank reference are derived from that transaction. Authority-specific filing layouts and direct transmission remain dependent on current provider acceptance. |

### NGO and public sector

| Area | Current implementation |
|---|---|
| **Grants and donors** | Grant master and restricted-budget controls, GL-account-level budgets, budget-versus-actual and periodised reporting, period-aligned donor budget/actual reports and net indirect-cost recovery reporting; recovery totals accept only exact two-sided, grant-tagged posted journals with valid account classification, currency, amount, reference and reversal linkage; indirect-cost recovery retries validate the original posted journal (grant tags, reporting period, recovery accounts, functional currency and base amounts); donor-report FX variance is shown only when supported by source-linked currency evidence, and is explicitly marked not calculated rather than deriving a misleading amount from functional-currency totals; sub-award commitments in the grant award currency and within the grant period, serialized disbursement controls constrained to the approved sub-award period, reconciled to immutable disbursement records and validated against same-company AP payment journals, supplier/vendor crosswalks and payment currency both at recording and again at grant closeout, including aggregate linked disbursements not exceeding the current AP payment amount, with payment-journal functional and base-currency totals reconciled, every direct reversal sibling is checked before AP disbursement evidence is accepted, grant-recovery reversals are validated against the shared line-level ledger reversal rules, beneficiary/distribution records and company-scoped closeout initiation/updates that reject missing or cross-company grant references and active or unreconciled sub-awards, with independent final acknowledgement. |
| **Public sector finance** | Fund-centre hierarchy, appropriations and budget versions, commitments and append-only commitment-ledger events for creation, realisation, release and reversal; procurement contract/PO links, change orders and payment milestones validated in the company functional currency, with unsupported cross-currency commitments rejected pending approved FX evidence; budget execution and variance reporting; cash-source registers/reconciliation and IPSAS 24-related reporting controls; budget-to-cash-flow bridges resolve the selected entity reporting framework and fail closed when cash-flow classification, tax evidence or the selected framework's cash-flow method is incomplete. |
| **Procurement** | Procurement-method catalogue and calendars, prequalification, tender/bid evaluation, awards, standstill, vendor portal, contract/procurement lifecycle controls, Section 69 evidence-file register, retention, legal hold and controlled disposal. PRAZ/e-GP publication requires provider access, adapter validation and acceptance. |

### Reporting and group

- Ledger-derived trial balance, statement of financial position, profit or loss/OCI, changes in equity and cash-flow statements, with notes and reconciliation checks.
- Comparative reporting, dimension drill-down, operational/subledger reconciliation, budget performance, management dashboards and scenario analysis; graphical financial and operational dashboard views for income/expense composition, reorder shortfalls, control-exception severity, approval queues, integration/job states and monthly tax indicators, alongside existing financial trends, working-capital and receivables/payables ageing charts.
- IFRS 18 presentation controls, including operating-expense analysis, management performance measures, main-business-activity assessments and transition/disclosure evidence.
- Effective-dated reporting-framework profiles and policy registers for IFRS, IFRS for SMEs, US GAAP and IPSAS; selected executable accounting treatments, advanced engines and source schedules are implemented and tested. Source-register publication now revalidates closing balances, non-zero opening balances and period movements against company-owned GL accounts, exact posted journal lines, reporting-period boundaries and exact reversal evidence; same-period compensating reversal lines are included once in net movement while later-period reversals remain in their own period; the same validators are reused by group statement packs. Income-tax source-register publication and cash-flow preparation additionally require each non-zero current-tax payment, tax prepayment and tax refund to match one exact equal-and-opposite same-currency line on an eligible cash-equivalent Asset account; withholding credits and tax balances applied against payables are not misrepresented as cash. Entity indirect-method and group cash-flow statements for IFRS, IFRS for SMEs, US GAAP and accrual IPSAS require an exact-period published income-tax register tied to the selected reporting framework, consume its verified movements as a separate cash-flow line defaulting to operating unless the related tax cash flow is specifically identifiable with investing or financing, translate group movements at transaction-date rates, and exclude mapped tax-control balances from working-capital adjustments; missing or mismatched framework, register or journal evidence keeps the report in exception status. IPSAS Cash Basis is not represented by the accrual indirect-method service; that path is explicitly marked incomplete pending the cash-receipts-and-payments presentation. Coverage is topic-specific, not a complete implementation or certification of any framework; transition, recognition, measurement, tax and disclosure treatments require independent accounting validation.
- Intercompany transaction mirroring (active linked supplier and mirror-specific AP journal reference/control narrative), elimination/netting, functional-currency translation and group financial statement packs, including controlled group snapshots; group receivables and payables notes reuse validated dated subledger ageing (including payment/receipt reversals, supplier-credit applications and later invoice cancellations) before translating functional-currency monetary balances at the group closing rate.
- Prepared/reviewed/approved/published report-issuance workflow, sealed statement snapshots and PDF/Excel exports. Company-pack approval rechecks the immutable notes schedules and blocks unreconciled financing-liability movements (including unexplained non-cash changes), unreconciled PPE movements and incomplete registered supplier-finance arrangements; unallocated financing movements cannot pass merely because the statement totals balance. Supplier-finance notes retain AP supplier balances separately from provider-paid amounts; unconverted foreign-currency provider settlements are withheld individually while eligible functional-currency settlements remain included, and conversion exceptions plus incomplete provider-liability roll-forwards remain approval-blocking.


### Zimbabwe compliance

- Effective-dated payroll statutory calculations and reconciliation for PAYE, NSSA and AIDS Levy.
- VAT and withholding-tax registers/reports and AP/AR tax-component reconciliation; posted AP supplier-return credit notes reduce input VAT and WHT in the credit-note period, with restoration only in the period of one exact posted reversal. Unlinked or additional direct reversal siblings are reported as exceptions while the original dated tax movement is retained.
- Electronic Commerce Operators' Tax and Digital Services Withholding Tax registers, calculations and filing records.
- FDMS fiscal-device signing and submission/retry queue capability. Live ZIMRA connectivity and authority acceptance require provider credentials, integration testing and acceptance; a local queue or configured signing key alone does not establish either.

### Governance and administration

- Role/permission controls, segregation-of-duties rules, delegations, approval matrices, materiality and policy registers.
- Control monitoring, exception queues, reconciliations, independent sign-off and evidence attachments.
- Scheduled processing for accrual reversal, prepayment amortisation, revenue recognition, control checks, reconciliation, integration retries and procurement deadlines.
- Tenant/company/branch/member/invitation and subscription-plan administration.
- Separate platform-administration control plane and tenant lifecycle workflows.
- Signed inbound webhooks, integration message queue and controlled retry/dead-letter handling; external banking, payment, mobile-money, authoritative FX and identity connections require provider credentials and acceptance.

## Architecture

```mermaid
flowchart LR
  Browser --> Web["Next.js web app"]
  Web -->|"/backend proxy"| API["ASP.NET Core API"]
  API --> Services["Application services"]
  Services --> DB[("PostgreSQL + PostGIS")]
  Jobs["Scheduled jobs"] --> Services
```

| Layer | Technology |
|---|---|
| Web | Next.js 15 (App Router), React 18, TypeScript, Tailwind CSS |
| API | ASP.NET Core 8, C# |
| Data | Entity Framework Core migrations, PostgreSQL 16 with PostGIS |
| Testing | xUnit, Vitest, Playwright |
| Delivery | Docker Compose, GitHub Actions |

```text
ApexEnterpriseMS/
├── backend/
│   ├── src/
│   │   ├── ApexERP.Domain/          Entities and enums
│   │   ├── ApexERP.Application/     Business logic and security
│   │   ├── ApexERP.Infrastructure/  Data access and migrations
│   │   └── ApexERP.API/             Controllers, middleware, jobs
│   ├── tests/ApexERP.Tests/         Unit and integration tests
│   └── database/                    Seed data and hardening scripts
├── frontend/                        Web app, unit tests and browser tests
├── docs/                            Guides and reference documents
├── scripts/                         Deployment, backup and recovery scripts
├── docker-compose.yml               Local development stack
└── docker-compose.prod.yml          Production overrides
```

## Getting started

### Prerequisites

- Docker with Docker Compose
- For development without Docker: .NET 8 SDK, Node.js 20 or later, and PostgreSQL 16 with PostGIS

### Run with Docker

1. Clone the repository.

   ```bash
   git clone https://github.com/munyaradzichiondegwa/ApexEnterpriseMS.git
   cd ApexEnterpriseMS
   ```

2. Create `docker-compose.override.yml` in the repository root. The database migrations require PostGIS, which the default database image does not include.

   ```yaml
   services:
     postgres:
       image: postgis/postgis:16-3.6
       # On ARM machines, you may also need: platform: linux/amd64
   ```

3. Start the stack.

   ```bash
   docker compose up --build
   ```

| Service | Address |
|---|---|
| Web app | http://localhost:3000 |
| API | http://localhost:8080 |
| Swagger | http://localhost:8080/swagger |
| PostgreSQL | 127.0.0.1:5432 |

This stack is for local development only. It applies migrations on startup, uses development credentials and allows users to approve their own journals.

### First run

1. Register at http://localhost:3000/register with your company details, reporting framework and an administrator account (password of at least 10 characters).
2. Registration starts a **30-day trial** with all modules, one company and up to five users.
3. Optionally, load the starter chart of accounts, tax codes and PAYE bands. First find your company ID:

   ```bash
   docker exec apexerp-postgres psql -U apexerp -d apexerp -c 'SELECT "Id", "Name" FROM "Companies";'
   ```

   Then load the data with macOS or Linux:

   ```bash
   docker exec -i apexerp-postgres psql -U apexerp -d apexerp -v company_id="'<company-id>'" < backend/database/seed.sql
   ```

   Or with PowerShell:

   ```powershell
   Get-Content backend\database\seed.sql -Raw | docker exec -i apexerp-postgres psql -U apexerp -d apexerp -v company_id="'<company-id>'"
   ```

### Run without Docker

Create an empty PostgreSQL 16 database with PostGIS available, then start the API:

```bash
export Jwt__Secret="$(openssl rand -base64 48)"
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=apexerp;Username=<user>;Password=<password>"
dotnet run --project backend/src/ApexERP.API
```

In a second terminal, start the web app:

```bash
cd frontend
npm ci
npm run dev
```

## Configuration

Set these as environment variables. `.env.example` provides examples for many Compose, provider and recovery settings; the production profile also requires secrets and values that must be supplied separately. Keep all secrets in a secret manager or ignored local `.env`; never commit secret values.

| Variable | Purpose |
|---|---|
| `Jwt__Secret` | Token signing key, at least 32 characters. Always required. |
| `ConnectionStrings__Default` | PostgreSQL connection. Always required. |
| `Frontend__Origin` | Allowed web origins, comma-separated. Required outside development. |
| `Security__RowLevelSecurity__Enabled` | Turns on signed-context PostgreSQL row-level security. Requires the HMAC key and a direct PostgreSQL connection; production profile enables it. |
| `APEX_RLS_CONTEXT_HMAC_KEY` | Signs the database security context. At least 32 bytes. Required with row-level security. |
| `Controls__JournalApproval__AllowSelfApproval` | Allows self-approval of journals. Off by default outside development. |
| `Jobs__Enabled` | Turns scheduled jobs on or off. On by default. |
| `Swagger__Enabled` | Exposes Swagger outside development. |
| `FDMS_DEVICE_KEY_PEM` | Fiscal device private key. Without it, invoices are not fiscalised. |
| `PLATFORM_JWT_PUBLIC_KEY_PEM` | Public key for tokens from the separate platform identity issuer (Docker Compose name). Platform authentication is unavailable until a valid key is configured. |
| `SMTP_HOST` and related | Email delivery for tenant/company invitations (Docker Compose names). Without SMTP, invitation delivery requires the administrator-controlled one-time token flow. |
| `OPERATIONS_WORKER_URL`, `OPERATIONS_WORKER_SECRET` | Optional HMAC-authenticated worker for protected tenant lifecycle and operations jobs. |
| `APEX_RUNTIME_PASSWORD` | Separate non-owner PostgreSQL API-role password for the production Compose profile. |
| `BACKUP_PASSPHRASE`, WAL and recovery variables | Encrypted backup, off-host WAL retrieval and approved recovery objectives. Required by the production operations profile; see the operations guide. |
| `PRAZ_EGP_*`, `PAYMENT_DISBURSEMENT_*`, `FX_RATE_SOURCE_*` and other provider variables | Optional external-provider configuration. Credentials alone do not activate or accept an integration; the corresponding release gate and evidence are required. |
| `NEXT_PUBLIC_API_URL` | API address for the web app. Set before building. |

## Security and multi-tenancy

- Role-based permissions, denied by default.
- 15-minute access tokens and rotating 7-day refresh tokens held in an HttpOnly cookie.
- Enrolable TOTP multi-factor authentication, account lockout and authentication rate limiting.
- Tenant and company query filters, with optional PostgreSQL row-level security as a second boundary.
- Membership, role and subscription state are checked on each signed-in tenant request.
- Segregation of duties, multi-tier approvals and an audit log.

Platform administration uses a separate identity. The platform identity issuer is not part of this repository.

## API

The REST API is served under `/api/v1`, with platform administration under `/api/platform`. In development, Swagger lists every endpoint.

| Endpoint | Purpose |
|---|---|
| `GET /health` | The API process is running |
| `GET /health/ready` | The API can reach its database |

## Testing

```bash
# Backend. Set APEX_TEST_DB to run the PostgreSQL integration tests (server must have PostGIS)
dotnet test backend/tests/ApexERP.Tests

# Web app
cd frontend
npm run typecheck
npm test
npm run build

# Browser tests (Playwright is installed on demand, as in CI)
npm install --no-save --package-lock=false @playwright/test@1.56.1
npx playwright install --with-deps chromium
npx playwright test
```

GitHub Actions runs the build, tests and database migration checks.

## Deployment

- Apply migrations as a separate, controlled step with a schema-owner identity. The API refuses automatic schema migration outside Development.
- Run the API as the dedicated non-owner, non-superuser `apex_app` role when row-level security is enabled; configure the signed tenant/company context key and direct database endpoint.
- Set real secrets, HTTPS origins, `NEXT_PUBLIC_API_URL`, runtime-role credentials and provider-specific settings before building.
- The production Compose profile requires tested WAL archive/restore commands, encrypted backup custody, off-host retention, alert delivery and owner-approved positive RPO/RTO targets. It is not a one-command deployment.
- The managed production release gate requires signed, digest-pinned environment acceptance evidence and approval. Provider-side auto-deploy must not bypass that gate; verify the hosting configuration independently.

See the [operations guide](docs/OPERATIONS.md) for upgrades, row-level security, backups and recovery.

## Documentation

- [Operations](docs/OPERATIONS.md)
- [Readiness tracker](docs/READINESS_TRACKER.md)
- [Module ownership and navigation](docs/ERP_MODULE_OWNERSHIP_AND_NAVIGATION.md)
- [Tenant isolation and organisation hierarchy](docs/TENANT_ISOLATION_AND_ORG_HIERARCHY.md)
- [Accounting and disclosure matrix](docs/FRAMEWORK_ACCOUNTING_DISCLOSURE_MATRIX.md)
- [Reporting and framework completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md)
- [Procurement file governance](docs/PROCUREMENT_FILE_GOVERNANCE.md)
- [Procurement integration blueprint](docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md)

## Contributing

Fork the repository, create a feature branch, commit your changes and open a pull request.

## License

Released under the MIT License.

## Author

**Munyaradzi (Bloodshed) Chiondegwa**, Full-Stack Software Developer and Fintech, Governance and Business Systems Specialist.

[Portfolio](https://munyaradzichiondegwa.netlify.app/) | [LinkedIn](https://www.linkedin.com/in/munyaradzi-chiondegwa/) | [GitHub](https://github.com/munyaradzichiondegwa) | [Email](mailto:chiondegwabm@gmail.com)
