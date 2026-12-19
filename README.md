<p align="center">
  <img src="docs/images/apexerp-hero.png" alt="ApexERP: Integrate. Optimize. Scale." width="100%">
</p>

<h1 align="center">ApexERP</h1>

<h3 align="center">Integrate. Optimize. Scale.</h3>

<p align="center">
  The multi-tenant ERP platform for businesses, NGOs, and public-sector institutions, with a ledger-derived financial reporting foundation and a framework-aware roadmap for IFRS, IFRS for SMEs, US GAAP, IPSAS and jurisdictional requirements. Framework compliance is only asserted for a selected, effective, approved and independently validated profile.
</p>

<p align="center">
  <a href="https://apex-enterprise-ms.vercel.app"><b>Live demo</b></a> |
  <a href="#getting-started">Getting started</a> |
  <a href="#features">Features</a> |
  <a href="#financial-reporting">Financial reporting</a> |
  <a href="#regulatory-compliance">Compliance</a>
</p>

<p align="center">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white">
  <img alt="Next.js" src="https://img.shields.io/badge/Next.js-15.5.28-black?style=for-the-badge&logo=next.js&logoColor=white">
  <img alt="PostgreSQL" src="https://img.shields.io/badge/PostgreSQL-16-336791?style=for-the-badge&logo=postgresql&logoColor=white">
  <img alt="TypeScript" src="https://img.shields.io/badge/TypeScript-5-3178C6?style=for-the-badge&logo=typescript&logoColor=white">
  <img alt="License" src="https://img.shields.io/badge/License-MIT-green?style=for-the-badge">
</p>

<p align="center">
  <a href="https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/workflows/build.yml">
    <img alt="Build" src="https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/workflows/build.yml/badge.svg">
  </a>
</p>

---

## What is ApexERP?

> **ApexERP is an integrated, multi-tenant ERP platform that lets an organisation _integrate_ finance, operations, people, and compliance on a single ledger; _optimize_ how it runs, reports, and complies; and _scale_ from one company to a corporate group, an NGO portfolio, or a government institution.**

*Integrate. Optimize. Scale.* describes how the platform is built, not only how it is marketed.

| | What it means in ApexERP |
|---|---|
| **Integrate** | Every module posts through one double-entry engine (`GlPostingService`), so accounting, payroll, inventory, procurement, manufacturing, projects, grants, and public sector budgets all feed one set of books. Sales orders convert into AR invoices, payroll runs post to the GL, and inter-company transactions mirror across group entities. |
| **Optimize** | Five IFRS statements are computed live from posted ledger data, not templated. Perpetual FIFO and AVCO costing, three-way matching, auto-matching bank reconciliation, multi-tier approval chains with SLA tracking, and real-time budget enforcement replace manual work. Zimbabwe tax and statutory rules (PAYE, NSSA, AIDS Levy, VAT, Withholding Tax, ZIMRA FDMS) are built in. |
| **Scale** | Every business table is tenant-scoped, so many companies share one deployment with isolated data. Multi-entity consolidation, inter-company netting, and fund-centre and grant tagging take the same platform from a single SME to a group, an NGO, or a public sector body. The stack runs from one `docker compose up` to a hosted deployment. |

The codebase contains business logic and API foundations across 16 core ERP modules, but module-level product readiness varies: some screens still expose only a subset of the available backend workflows. A module is not considered complete merely because its entities, services or endpoints exist; see the [readiness tracker](docs/READINESS_TRACKER.md) for implemented workflows and outstanding acceptance gaps. ApexERP uses a hybrid **ASP.NET Core 8 Web API + Next.js 15.5.28** architecture backed by **PostgreSQL 16**.

### Who it is for

- **Businesses:** general ledger, receivables and payables, inventory, manufacturing, payroll, CRM, fixed assets, and group consolidation.
- **NGOs:** grant and donor management, restriction tracking, indirect cost recovery, sub-awards, beneficiary registers, and donor financial reporting.
- **Public sector institutions:** Vote, Program, and Sub-Program fund hierarchy, commitment accounting, PPDPA e-tendering, and asset verification.

---

## Table of Contents

- [Live Demo](#live-demo)
- [Features](#features)
- [Financial Reporting](#financial-reporting)
- [Tech Stack](#tech-stack)
- [Architecture](#architecture)
- [Product architecture and consolidation acceptance register](docs/PRODUCT_ARCHITECTURE_ROADMAP.md)
- [Enterprise module engineering status and acceptance scope](docs/ENTERPRISE_MODULE_ENGINEERING_STATUS.md)
- [Getting Started](#getting-started)
- [Configuration and Secrets](#configuration-and-secrets)
- [Security and Multi-Tenancy](#security-and-multi-tenancy)
- [Roles and Permissions](#roles-and-permissions)
- [Accounting Controls](#accounting-controls)
- [Public Sector Cashbook and IPSAS 24 Controls](#public-sector-cashbook-and-ipsas-24-controls)
- [Testing](#testing)
- [Regulatory Compliance](#regulatory-compliance)
- [External Integrations](#external-integrations)
- [Procurement external-integration readiness and placement blueprint](docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md)
- [Operations and Documentation](#operations-and-documentation)
- [Development Status](#development-status)
- [Roadmap](#roadmap)
- [Contributing](#contributing)
- [License](#license)
- [Author](#author)

---

## Live Demo

The web application is deployed on Vercel: **[apex-enterprise-ms.vercel.app](https://apex-enterprise-ms.vercel.app)**

### Current production deployment and security/recovery status — 18 December 2026

The current mainline includes the accepted Payroll & HR, AP/AR settlement, and GL/Financial Period Close increments. PR #127, PR #129 and PR #130 are merged. Mainline verification [#50151186176](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50151186176) passed backend/PostgreSQL, frontend and migration/hardening jobs. See the [readiness tracker](docs/READINESS_TRACKER.md) for the complete evidence register and all outstanding work.

- **Frontend:** the latest mainline Vercel status check reports success on the existing Free plan. Authenticated browser acceptance against the live API is still required; a successful provider deployment check is not a substitute for end-to-end verification.
- **API:** Render service `ApexEnterpriseMS` remains on the Free plan. Deployment `dep-dci4dds0916s73964u20` for commit `b297b5b98a72d8bf5b2580ce5ccdaa7f05ccbc5e` reports live and uses `/health/ready`. A fresh request-based cold-start and Neon reconnection smoke test remains outstanding because Neon Free compute suspends after inactivity.
- **Database and tenant security:** the latest detailed production evidence records 66 applied EF migrations, RLS enabled and forced on 163/164 public base tables (the managed PostGIS system table is the exception), 161 policies, a least-privilege `apex_app` runtime role, four distinct company-to-tenant assignments and 118 validated foreign keys. Authenticated tenant A/B reads/writes, cross-tenant identifier denial, company switching without tenant switching and live child-row parent-integrity acceptance remain open.
- **Recovery:** an encrypted logical-backup/isolated-restore rehearsal measured 67 seconds backup-age RPO, 1 second restore duration and 64 seconds end-to-end RTO. These are rehearsal results, not approved service objectives. Neon Free provides a six-hour history window with a 1 GiB change-history limit; actual PITR/time-travel recovery, owner-approved RPO/RTO, independent recovery sign-off, monitoring/alert delivery and retention/erasure evidence remain outstanding.
- **Operations and release control:** the external tenant-lifecycle worker is not configured. Render currently reports provider-side automatic deployment enabled for pushes to `main`; verify that provider auto-deployment cannot bypass the signed managed-host release workflow and its required environment approvals.
- **Accounting:** GL and year-end close logic passed code-level acceptance, including 697 backend/PostgreSQL tests, 65 frontend unit tests and 10 browser tests on the recorded implementation head. No production fiscal-year close or permanent period lock has been executed. Production execution requires the company's actual fiscal-year settings, approved active/postable retained-earnings account, completed reconciliations and independent approvals.
- **External integrations:** PRAZ/e-GP, statutory identity/signatures, performance-security issuer verification, external DMS/notifications, payment-provider disbursement, provider-specific payment rails, authoritative FX and independent retention/erasure remain provider-dependent. They are explicitly deferred and must not disable unrelated core ERP workflows.

No paid hosting-plan upgrade has been introduced. Production readiness is not asserted until the outstanding live acceptance and recovery gates in the tracker are closed.

To explore the API, run the stack locally (see [Getting Started](#getting-started)) and open Swagger at `http://localhost:8080/swagger`.

---

## Features

### Financial Management and General Ledger
- Chart of accounts, cost centres, and accounting periods
- Shared double-entry posting engine (`GlPostingService`) used by every module. It validates debit/credit balance, enforces open-period rules, auto-numbers entries, maintains running balances, and supports reversal
- Inter-company mirroring: auto-creates a mirror AP invoice in a linked group company, with periodic netting and settlement
- Multi-entity consolidation: aggregates subsidiary trial balances, eliminates validated inter-company balances, and calculates non-controlling interest. The Group workspace also provides consolidated position, profit-or-loss, cash-flow and changes-in-equity schedules, translated group note schedules with rate provenance, owner/NCI attribution, dividend-recipient classification, cross-statement reconciliation and controlled PDF/XLSX export. This group reporting increment remains an implementation candidate until exact-head acceptance and independent accounting review are complete.

### Accounts Receivable and Payable
- Customer and supplier invoicing with per-line VAT codes
- Receipting and payments with multi-invoice allocation
- Withholding tax calculation on non-compliant suppliers
- AR and AP ageing analysis (current / 30 / 60 / 90+)
- Fund-centre and grant tagging with real-time budget enforcement
- Controlled reversal of unpaid posted supplier invoices through an atomic compensating GL journal; supplier payments and settlement allocations block reversal, and PO-linked public-sector commitment realisation is compensated through the append-only commitment ledger. Original invoice and VAT/WHT source evidence are retained. Acceptance is pending exact-head CI.

### Cash and Bank
- Bank account management
- Statement import with auto-matching reconciliation (date ± 3 days, exact amount) and manual reconciliation

### Inventory and Supply Chain
- Real perpetual **FIFO** and **AVCO** costing
- Purchase orders, goods receipt, and three-way matching
- Vendor management and low-stock alerts

### Manufacturing
- Bill of Materials with scrap factors
- Standard-cost roll-up
- Work order release and completion at actual cost

### Payroll and HR
- Company-scoped employee and department registers with controlled amendment, activation/deactivation and organisational-reference validation
- Audited employee lifecycle history for transfers, promotions, salary changes, suspension, termination and rehire
- Leave request submission, independent approval/rejection, overlap and balance checks, cancellation and annual-balance restoration
- Gross-to-net payroll runs using approved effective-dated PAYE and statutory-rate configuration, with arithmetic/employee-integrity review and GL posting
- Draft payroll recalculation with audit history, persisted fingerprint-bound exception snapshots and correction checks against employee salary/currency changes
- Fingerprint-bound independent payroll review; posting requires a different authorised preparer, reviewer and poster
- Monthly statutory snapshots with year-to-date reconciliation and separate ZIMRA/NSSA employee schedules, submissions, acknowledgements/rejections and agency-capped payment evidence; evidence files use the existing tenant-scoped SHA-256 evidence store, while official filing-template exports and direct external transmission remain separate integration gates

### CRM and Sales
- Lead pipeline and opportunity tracking
- Sales orders that convert directly into draft AR invoices

### Project Management
- Grant-linkable projects, tasks, and timesheets with approval
- Budget-versus-actual tracking

### Fixed Assets
- Asset register with barcode/RFID tagging
- Straight-line and reducing-balance depreciation, run as a monthly batch
- IAS 16 revaluation to fair value, with disposal gain/loss

### Grants, Donors, and NGO Management
- Grant master with donor, award, and restriction tracking
- GL-account-level budgets with real-time over-budget blocking
- Indirect cost recovery and sub-award disbursement tracking
- Beneficiary and distribution registers, and donor financial reporting

### Public Sector and Government
- Vote / Program / Sub-Program fund hierarchy
- Commitment (encumbrance) accounting as a budgetary-control ledger, separate from the GAAP GL
- Real-time budget utilisation tracking with over-90%-used alerts and year-end carry-forward
- PPDPA e-tendering with server-side bid timestamping, late-bid rejection, public-opening minutes request/fulfilment records, statutory estimate/threshold routing, section 18 committee and below-threshold PMU evaluator controls, approved method/standard-document catalogue and bid-currency reconciliation
- Invitation-only supplier portal with expiring hashed access tokens, tender-scoped bid submission and immutable retry handling
- Multi-PO contract allocation with independent commitment checks and per-PO payment-milestone ceilings
- Barcode/RFID asset verification against the fixed asset register

### Platform Administration
- JWT authentication and role-based access control (RBAC)
- Multi-tenant company, user, and role administration
- Configurable multi-tier approval chain engine (up to 5 sequential tiers with per-tier SLA tracking), reusable across purchase orders, journal entries, payments, and more
- Immutable, append-only audit log across all modules

### Controls, Automation and Operations
- Cross-module control workspaces are surfaced from their owning modules: payment and supplier controls within Accounts Payable; credit and collection controls within Accounts Receivable; bank reconciliation, petty cash and cash forecasting within Cash & Bank (with independent certification/approval permissions retained); and sub-ledger-to-GL reconciliation from General Ledger. Accruals/prepayments, IFRS 15 revenue contracts, IAS 36 impairment and IAS 2 inventory valuation are presented as shared accounting processes linked from their owning modules rather than top-level navigation modules. Period Close, Audit Workspace, Governance and Approvals, Integrations and Jobs, Account Security, and the executive dashboard remain separate cross-cutting workspaces. See [docs/ERP_MODULE_OWNERSHIP_AND_NAVIGATION.md](docs/ERP_MODULE_OWNERSHIP_AND_NAVIGATION.md).
- Upgrade, configuration, backup and recovery, monitoring and runbook guidance (see [Operations and Documentation](#operations-and-documentation))

---

## Public Sector Cashbook and IPSAS 24 Controls

ApexERP supports controlled reconciliation of imported public-sector cashbook evidence and the identification of internal transfers between independently sourced cashbook records.

- **Source-batch authentication.** Each imported cashbook batch must retain its independent evidence reference, review workflow, reviewer identity, source account identity, currency, and reporting period. The reviewer must be separate from the uploader.
- **Two-leg transfer evidence.** A proposed internal transfer must identify one outgoing and one incoming imported transaction. Both records must agree on the exact transfer reference, positive amount, currency, registered source account, and authenticated reporting period. Reversal rows and already-consumed source rows are not eligible.
- **Independent decision.** Approval or rejection requires an active company user assigned through the workflow. The proposer and anyone who uploaded, authenticated, matched, or excluded either source row is disqualified from deciding the pair. A decision comment and workflow approval evidence are retained for audit.
- **No premature budget recognition.** Pending proposals are not certified as transfers or treated as budget actuals. Approved pairs remain internal transfers; their source rows cannot also be captured as expenditure or revenue budget actuals.
- **Concurrency and database safeguards.** Pair proposals and decisions are serialised against source reconciliation. PostgreSQL constraints and trigger guards protect pair uniqueness, valid decision states, source-row eligibility, and source evidence integrity.
- **Source-linked cashbook reversals.** A reversal actual must cite a distinct authenticated reversal row through `ReversalSourceRecordId`. The original and reversal rows must match exactly as opposite debit/credit legs, use the same registered source account, currency and balance convention, and carry independently reviewed batch evidence. The reversal actual is independently certified; PostgreSQL prevents reuse of the reversal row or attaching reversal evidence to an ordinary actual.
- **Source-population and budget reporting.** Original and reversal rows are both mapped in record-level source reconciliation. The original actual moves to Reversed and the compensating actual remains Certified; both are included in IPSAS 24 actual totals so a full reversal nets to zero. This workflow is restricted to the same approved budget reporting period; cross-period reversals require a separate approved workflow.

Bank-origin cryptographic signature/API verification remains disabled pending a bank/provider specification, trust chain, key distribution and credentials. These controls support IPSAS 24 budget presentation and reconciliation workflows; they do not by themselves certify an entity's Statement of Comparison of Budget and Actual Amounts. Certification still depends on complete source registers, independently reviewed exclusions, reconciled live populations, and the applicable approval and attestation evidence.

---

## Financial Reporting

The Reporting & BI workspace provides ledger-derived company statement packs and comparative reporting, IFRS 18 classification/allocation and disclosure-governance foundations, management performance measures, cash forecasting, reconciliation exceptions and PDF/XLSX/CSV exports with separate export permissions. Group Consolidation extends this with a five-statement group pack and source-date-aware FX note schedules. Framework profiles are configuration and period-selection controls, not complete accounting engines. The executable treatment service currently includes bounded inventory, PPE, revenue, impairment, provisions and fixed-payment lessee-lease slices across the applicable frameworks; unsupported treatments fail closed. These slices do not establish complete standard coverage or independent compliance validation. Payroll-line and department project attribution are also included in the controlled accounting-dimension migration; exact-head clean-install and rollback verification remains a release gate. The migration preserves the legacy nullable AccrualSchedules.ProjectId database column pending a separate historical-data review. See the [Reporting & BI completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md).

ApexERP has a ledger-derived foundation for the five primary financial statements and supporting schedules. Reports are computed from posted ledger data rather than static templates. The current implementation is not yet a complete standard-by-standard IFRS/US GAAP/IPSAS reporting engine; see the [Reporting & BI and accounting-framework completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md) for the verified baseline, gaps, framework strategy and acceptance criteria.

1. **Statement of Financial Position** (Balance Sheet)
2. **Statement of Profit or Loss and Other Comprehensive Income**, including a real OCI section (asset revaluation surplus and foreign operation translation reserve)
3. **Statement of Changes in Equity**, reconciling opening balance, profit transfer, OCI movement, dividends, and share capital movements to the Balance Sheet
4. **Statement of Cash Flows** (indirect method), with working-capital movements derived from `GlAccount.CashFlowCategory`; investing/financing flows require posted cash/bank journal evidence, non-cash transactions and classification exceptions are separately disclosed, and FX revaluation gains/losses are adjusted with the separate IAS 7 effect on cash presented
5. **Notes to the Financial Statements**: current schedules include accounting policies, PPE movements, inventory, AR/AP ageing, share capital, related parties, optional segment data and manually prepared disclosures. The applicable framework determines which notes are required; segment reporting is not assumed to apply to every entity. Financial statement PDF and XLSX exports (`GET /api/v1/reports/full-statement-pack.pdf` and `.xlsx`) require the separate `reports.export` role permission; `reports.financial.read` alone does not grant export access. Preparing, reviewing, approving and publishing effective-dated framework profiles requires the separate `reports.frameworks.manage` permission; financial-report read access does not grant framework-governance rights.

Reporting APIs also expose the selected company's reporting context (`GET /api/v1/reports/context`), explicit current/comparative five-statement packs (`GET /api/v1/reports/comparative-statement-pack`), cross-module operational KPIs (`GET /api/v1/reports/operational-summary`), effective-dated framework profile governance (`/api/v1/reports/framework-profiles`) and ERP-wide data coverage/reconciliation checklist (`GET /api/v1/reports/data-coverage`). Full and comparative statement packs now resolve the approved framework profile and standard references at each period end, so a 2026 comparative period does not inherit a standard that only becomes effective in 2027. The framework-profile starter includes IFRS 18 with its 1 January 2027 effective date. A governed IFRS 18 MPM register is available at `/api/v1/reports/ifrs18/management-performance-measures`: it records management's stated use and external communication, reconciles each measure to a supported IFRS subtotal, captures tax and non-controlling-interest effects, and separates preparation from independent approval. Approved and draft MPM reconciliations for the selected period are included in the full statement-pack API response and PDF/XLSX exports. An IFRS 18 presentation foundation is also available: `/api/v1/reports/ifrs18/presentation-mappings` reads company-scoped account classifications, `PUT` creates effective-dated mapping drafts with an accounting-policy rationale, and `POST /api/v1/reports/ifrs18/presentation-mappings/approve` requires independent approval under `reports.disclosures.manage`. `GET /api/v1/reports/ifrs18/profit-or-loss-presentation` calculates operating profit or loss, profit or loss before financing and income taxes, profit or loss before income taxes, continuing operations and total profit or loss from posted functional-currency GL activity. The presentation is aggregated across effective-dated segments; within each segment only approved mappings covering that segment are applied. Draft, legacy-unreviewed, missing or period-incomplete classifications are surfaced and block a complete-mapping status. Account names are never used to infer categories. Category totals and subtotals are included in full/comparative statement packs and PDF/XLSX exports. These controls are a presentation foundation, not a complete IFRS 18 accounting engine or compliance certification. The entity's main business activities are now governed separately through `/api/v1/reports/ifrs18/business-activities`: the profile requires explicit yes/no declarations for whether investing in assets and/or providing financing to customers is a main business activity, with separate rationale for each declaration and evidence references required for every affirmative declaration. Profiles are company-scoped, effective-dated drafts and require approval by a different user; overlapping draft/approved periods are rejected and all lifecycle actions are audited. The profit-or-loss presentation response exposes the approved profiles applied to each effective-dated segment and flags incomplete profile coverage; it exposes one profile as the period-wide profile only when that profile covers every segment. This profile informs entity-specific classification judgement but does not automatically reclassify accounts or replace the separately approved account mappings. Operational analytics are a current snapshot; they do not represent historical balances for the selected financial-statement period. Framework profiles cannot self-declare complete coverage: the API permits only baseline-only or partial until an independently validated standards-to-requirements assessment and acceptance evidence exist. Profile publication records configuration; it does not certify compliance.

---

## Tech Stack

**Backend**
- ASP.NET Core 8, C#
- Entity Framework Core (versioned migrations)
- PostgreSQL 16
- JWT authentication, BCrypt password hashing
- Docker

**Frontend**
- Next.js 15.5.28 (App Router)
- React, TypeScript
- Tailwind CSS
- Axios
- Vitest for unit tests

**Infrastructure**
- Docker Compose (Postgres, API, and Web in one command)
- GitHub Actions CI (restore, build, migration check, frontend type-check and build)

---

## Architecture

```text
ApexERP/
├── backend/                         ASP.NET Core 8 solution (C#)
│   ├── src/
│   │   ├── ApexERP.Domain/          Entities, enums (no dependencies)
│   │   ├── ApexERP.Application/     Services (business logic), Security (JWT/BCrypt, permissions, config checks)
│   │   ├── ApexERP.Infrastructure/  EF Core DbContext, tenant query filters, migrations
│   │   └── ApexERP.API/             Controllers, authorization, request transaction filter, Program.cs, Dockerfile
│   ├── tests/ApexERP.Tests/         xUnit unit tests and PostgreSQL integration tests
│   └── database/
│       ├── hardening/               SQL guards: append-only audit log and ledger, optional row-level security
│       └── seed.sql                 Zimbabwe chart of accounts, VAT/WHT codes, PAYE bands
├── frontend/                        Next.js 15.5.28 (App Router, TypeScript, Tailwind)
│   ├── app/                         One route per module (dashboard, gl, ar, ap, inventory, group, public-sector, grants, reports, ...)
│   ├── components/AppShell.tsx      Responsive, permission-aware sidebar (desktop) / hamburger drawer (mobile)
│   ├── lib/                         API client, auth context, session storage, permissions, config
│   └── tests/                       Vitest unit tests
├── docs/
│   ├── REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md  Reporting gaps, framework strategy and acceptance criteria
│   ├── images/apexerp-hero.png      README hero image
│   ├── AUDIT_REMEDIATION.md         What the security/accounting audit found and what was done about it
│   ├── OPERATIONS.md                Upgrades, configuration, backups, monitoring, runbooks
│   └── READINESS_TRACKER.md         Status of every readiness specification item
├── scripts/                         Migration generators, schema export, smoke test
└── docker-compose.yml               Postgres, API, and Web, one command to run everything
```

**Integrate: the GL posting pattern.** No controller writes directly to `journal_entries` or `journal_lines`. Every module posts through `GlPostingService`, the single source of truth for balance validation, period-open checks, entry numbering, and account balance maintenance. Posted lines can carry a `FundCentreId` and/or `GrantId`, so one posting engine feeds the GAAP books, public sector budget-versus-actual, and donor reporting at the same time. Each mutating API request runs in one database transaction, and the posting engine takes transaction-scoped locks for numbering and period changes.

**Scale: multi-tenancy.** Every business table carries a `company_id`. EF Core global query filters, set per request by tenant middleware from the JWT, scope every query automatically. This is the application-level equivalent of PostgreSQL row-level security. The filters **fail closed**: with no tenant context a query returns nothing. Cross-tenant services (`InterCompanyService`, `ConsolidationService`, sign-in) explicitly opt out with `IgnoreQueryFilters()`, since their job is to read and write across companies. Each such query still filters explicitly by the relevant `companyId`, and group features are limited to the caller's own group.

**Frontend.** A responsive `AppShell` (persistent sidebar on desktop, hamburger-triggered drawer on mobile), proper `viewport` meta and theme colour, mobile-first Tailwind layouts, a PWA manifest with install icons, and horizontally scrolling data tables on narrow screens.

---

## Getting Started

### Prerequisites
- Docker Desktop
- .NET 8 SDK (for local backend development and migration generation)
- Node.js 20+
- PostgreSQL 16 (only if running outside Docker)

### Clone the repository

```bash
git clone https://github.com/munyaradzichiondegwa/ApexEnterpriseMS.git
cd ApexEnterpriseMS
```

### Quick start (Docker)

```bash
docker compose up --build
```

The EF Core migrations are committed to the repository. The local Development configuration applies pending migrations on startup for convenience. This compose file is a **local development stack** (it runs the API in the `Development` environment and uses a development database owner). Production deployments must apply migrations separately with a deployment identity, then run the API with a least-privilege runtime role. See [Database migrations](#database-migrations) and [Configuration and Secrets](#configuration-and-secrets).

| Service | URL |
|---|---|
| Web app | http://localhost:3000 |
| API | http://localhost:8080 |
| Swagger | http://localhost:8080/swagger |
| PostgreSQL | 127.0.0.1:5432 (`apexerp` / `apexerp_dev_password`: development only, reachable from this machine only) |

**First run**
1. Open [localhost:3000/register](http://localhost:3000/register) and create your company and admin user (password: at least 10 characters). This seeds a Company, an Administrator role holding every permission, and your user.
2. Run `backend/database/seed.sql` against the new database (fill in your company UUID from the `companies` table) to load a starter Zimbabwe chart of accounts, VAT/WHT tax codes, and PAYE bands.
   > ⚠️ The PAYE bands in `seed.sql` are illustrative placeholders modelled on ZIMRA's tax-table structure. Verify and replace them with the exact bands from the current ZIMRA Public Notice before relying on them for real payroll.
3. Log in and start creating customers, suppliers, and inventory items, and posting transactions. Manual journals follow the [approval workflow](#accounting-controls). In Development, one user may prepare, approve and post their own journal so a single-person setup can try it out.

### Manual setup

**Backend.** `dotnet run` uses the committed launch profile (`Properties/launchSettings.json`), which selects the `Development` environment, so the development-only settings in `appsettings.Development.json` apply. You need a local PostgreSQL 16 matching its connection string.

```bash
cd backend
dotnet restore
dotnet build
dotnet run --project src/ApexERP.API
```

**Frontend**

```bash
cd frontend
npm ci
npm run dev
```

### Database migrations

ApexERP uses real, versioned EF Core migrations (never `EnsureCreated()` or hand-run SQL). The migrations are committed under `backend/src/ApexERP.Infrastructure/Data/Migrations`. Automatic migration is enabled only in the local Development configuration. Outside Development, `Database__ApplyMigrationsOnStartup` defaults to `false` and the API refuses to start if automatic migration is requested. Apply migrations as a separate deployment step using a dedicated schema-migration identity; start the API afterwards with a runtime identity that has no DDL privileges, is not a table owner, and has no `BYPASSRLS` privilege.

When you change an entity class under `ApexERP.Domain/Entities` (or the model configuration in `ApexErpDbContext`), generate a new migration and commit it:

```powershell
.\scripts\generate-migrations.ps1 -MigrationName AddCustomerLoyaltyPoints     # Windows PowerShell
```

```bash
./scripts/generate-migrations.sh AddCustomerLoyaltyPoints                      # macOS/Linux
```

The `AuditHardeningPhase1And2` migration adds the exception queue and the unique and check constraints that protect the ledger. It is documented in [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md). The current connection-string, approved legacy tenant backfill, child-row RLS and migration-safety work is documented in [Production configuration and tenant-isolation hardening](docs/PRODUCTION_CONFIGURATION_AND_TENANT_ISOLATION_HARDENING.md). **Before applying any migration to a database that already holds data**, review its preconditions and prepare any required data backfill. The tenant-foundation migration deliberately leaves `Companies.TenantId` nullable and does not assign existing companies to tenants.

---

## Configuration and Secrets

The API checks its security-critical configuration when it starts and **refuses to start outside `Development`** if anything is missing or unsafe. There are no fallback secrets in the code.

| Setting | Environment variable | Required | Notes |
|---|---|---|---|
| JWT signing key | `Jwt__Secret` | Always | At least 32 characters. Outside Development it is also rejected if it looks like a placeholder or has too little variety. Generate one with `openssl rand -base64 48`. |
| Token issuer | `Jwt__Issuer` | Always | `ApexERP` by default (`appsettings.json`). |
| Database | `ConnectionStrings__Default` | Always | Use a least-privilege runtime identity. Production must not use the development password or a schema-owner account. |
| Startup migrations | `Database__ApplyMigrationsOnStartup` | Optional | `false` outside Development. Production schema changes must run as a separate deployment step. |
| PostgreSQL RLS | `Security__RowLevelSecurity__Enabled` | Optional | `false` by default. When `true`, startup verifies that tenant tables have `FORCE ROW LEVEL SECURITY` and the runtime role is neither superuser, `BYPASSRLS`, nor owner of protected tables. |
| Web app origin(s) | `Frontend__Origin` | Outside Development | Comma-separated real `http(s)` origins, never `localhost`. |
| Journal self-approval | `Controls__JournalApproval__AllowSelfApproval` | Optional | `false` by default (segregation of duties). Set to `true` only for single-user development. |
| Swagger UI | `Swagger__Enabled` | Optional | On in Development; elsewhere only when set to `true`. |

Development-only values live in `appsettings.Development.json`. In production, supply secrets through environment variables or your platform's secret store, and set `ASPNETCORE_ENVIRONMENT=Production`. `.env.example` lists what `docker compose` reads.

**Web app (Vercel or any host).** `NEXT_PUBLIC_API_URL` is compiled into the browser bundle at **build time**, so it must be set in the hosting project's environment variables *before* the build. A build on Vercel without it fails with a clear message, and a production build without it shows a configuration screen instead of silently calling `localhost`. After deploying, set the API's `Frontend__Origin` to the web app's URL, otherwise browsers cannot call the API.

---

## Security and Multi-Tenancy

- JWT authentication. Access tokens last 15 minutes. Refresh tokens use a different audience, so they can never be used as access tokens.
- BCrypt password hashing, with a minimum password policy (10+ characters).
- **Deny-by-default RBAC.** Every endpoint requires a permission (see [Roles and Permissions](#roles-and-permissions)), and a test fails if any endpoint is left open.
- **Tenant isolation fails closed.** Tenant and company query filters return nothing when their identity is missing, and authenticated requests without valid `tenant_id` and `company_id` claims are refused. PostgreSQL RLS is an additional boundary; `IgnoreQueryFilters()` does not bypass it. Cross-company operations use narrowly scoped `CrossTenantScope`, while platform operations use a named `SystemAccessScope`. A missing company identity never grants bypass.
- Group, consolidation and inter-company features are scoped to the caller's *own* group. A company can only be attached under another company when both sides have agreed.
- Immutable, append-only audit log. A ledger cannot be edited once posted; corrections are made by reversal.
- One database transaction per mutating request, so multi-step postings are all-or-nothing.
- Configurable multi-tier approval chain engine (up to 5 sequential tiers). Approvers must hold the tier's role and cannot approve their own requests.

---

## Roles and Permissions

A role's permissions are a JSON array of keys, for example `["gl.journals.create","reports.financial.read"]`. The Administrator role created at registration holds `["*"]`. A key ending in `.*` grants a whole branch (`"gl.*"`).

- **Module defaults.** Any endpoint without a more specific key needs `{module}.read` (GET) or `{module}.write` (anything else), for example `payroll.read`, `ar.write`, `fixed-assets.write`.
- **Sensitive actions have their own keys**, including `gl.accounts.manage`, `gl.journals.create`, `gl.journals.approve`, `gl.journals.post`, `gl.journals.reverse`, `accounting.period.close`, `accounting.period.reopen`, `reports.financial.read`, `reports.export`, `reports.disclosures.manage`, `reports.frameworks.manage`, `ar.invoices.post`, `ap.invoices.post`, `ap.payments.create`, `payroll.runs.post`, `payroll.config.manage`, `fixed-assets.depreciate`, `fixed-assets.dispose`, `fixed-assets.revalue`, `equity.dividends.manage`, `group.structure.manage`, `group.consolidation.read`, `group.netting.execute`, `exceptions.manage`, `workflow.decide`, `admin.users.manage`, `admin.roles.manage` and `admin.company.manage`. `GET /api/v1/admin/permissions` returns the full list.
- **No privilege escalation.** A user can only grant a role, or assign a user a role, that contains permissions they hold themselves.
- Roles are created with `POST /api/v1/admin/roles`, for example `{ "name": "Accountant", "permissionsJson": "[\"gl.*\",\"reports.financial.read\"]" }`. Users are created with `POST /api/v1/admin/users`.
- The navigation hides modules a user cannot use, but the **API enforces every permission** regardless of what the interface shows.

> If you created custom roles before this change, their old keys (for example `gl.journal.post`) no longer match the catalogue. Edit them to use the keys above. The Administrator role is unaffected.

---

## Accounting Controls

**Manual journals** follow a controlled lifecycle: `Draft → Submitted → Approved → Posted → Reversed`, with `Rejected` and `Cancelled` as exits.

- Creating a journal saves a **draft**. Nothing reaches the ledger or any account balance until it is posted.
- **Segregation of duties.** The person who prepared a journal cannot approve it, unless `AllowSelfApproval` is enabled (which is only the Development default).
- Posting re-validates the journal from its stored lines, takes the final `JE-yyyyMM-nnnnn` number, and updates balances in one transaction. Repeating a request is harmless.
- System postings (AR, AP, payroll, inventory, and so on) post immediately through the same engine.

**Posting rules.** Every journal must balance in base currency. Lines are single-sided and non-negative. The exchange rate must be positive and the currency a valid 3-letter code. The period must be open, and deactivated accounts accept no new postings (reversals excepted). The database enforces the amount and rate rules again as check constraints.

**Reversal.** A posted journal can be reversed once, atomically. The reversal keeps the original's cost-centre, fund-centre and grant tags, so dimension reports net to zero. A unique index makes a second reversal impossible even under concurrent requests.

**Periods.** Closing is refused while the period still holds unposted journals. Closing is serialised against posting, and can be undone only by an audited reopen with a reason.

**Numbering.** Journal and document numbers are allocated under a transaction-scoped lock, so concurrent requests cannot collide.

**Reports.** Ledger reports include posted *and* reversed journals (a reversal offsets its original). They include deactivated accounts with history, treat "as of" dates as the whole day, and show prior-period and current-year profit separately on the balance sheet, so it balances whether or not year-end closing entries were posted. `GET /api/v1/reports/integrity-check` returns the control totals (trial-balance difference, accounting-equation difference, unbalanced journals, journals awaiting approval). Every difference should be zero.

**Exceptions.** Work that cannot complete automatically, such as an inter-company mirror that fails after the local invoice posted, becomes a visible item in **Exceptions**. It can be retried, resolved or dismissed with a note, rather than being silently swallowed.

**Audit trail.** Each journal's history (who did what, and when) is available at `GET /api/v1/gl/journal-entries/{id}/history`.

---

## Testing

```bash
# Backend unit tests (no database needed)
dotnet test backend/tests/ApexERP.Tests

# Backend integration tests against a disposable PostgreSQL server (the user must be allowed to create databases and roles)
APEX_TEST_DB="Host=localhost;Username=postgres;Password=postgres;Database=postgres" dotnet test backend/tests/ApexERP.Tests

# Frontend
cd frontend && npm test && npm run typecheck

# End-to-end smoke test against a running stack (Development API)
./scripts/smoke-test.sh
```

The integration tests create a throw-away database per test and apply the real migrations to it. Coverage includes tenant isolation, PostgreSQL RLS under a non-owner/non-`BYPASSRLS` role, concurrent numbering, atomic and single reversal, reports, approval workflows, period locking, ledger immutability, public-sector cashbook transfer-pair persistence and source-row protection, source-linked cashbook reversals, record-level reconciliation of original and reversing rows, Zimbabwe ECOT operator registration/quarterly filing/payment evidence, and DSWT AP/bank reconciliation. They are skipped when `APEX_TEST_DB` is not set. The connection user must be allowed to create databases and roles (`CREATEDB` and `CREATEROLE`, or a superuser). GitHub Actions runs these tests against an isolated PostgreSQL service.

---

## Regulatory Compliance

**IFRS**
- IAS 1: full five-statement presentation
- IAS 16: property, plant and equipment revaluation to fair value, with the surplus recognised in OCI/equity

**Zimbabwe tax and statutory compliance**
- PAYE, calculated from database-stored ZIMRA tax bands
- NSSA contributions (3% employee / 3% employer)
- AIDS Levy (3% of PAYE)
- VAT and Withholding Tax with configurable tax codes
- Electronic Commerce Operators' Tax (ECOT/DST): 5% foreign-operator register and manual quarterly filing/payment evidence; not a customer surcharge.
- Digital Services Withholding Tax (DSWT): separate intermediary-withholding register with AP/bank reconciliation and manual TaRMS evidence.
- ZIMRA FDMS fiscalisation: NIST P-256 ECDSA invoice signing, the 16-character MD5 QR digest ZIMRA's specification requires, and a 72-hour offline retry queue

---

## External Integrations

Each integration is isolated behind a service boundary, so a production credential or hardware connection drops in without touching business logic.

| Integration | Status |
|---|---|
| ZIMRA FDMS fiscal signing | Crypto and offline queue implemented. A production device certificate requires ZIMRA registration. |
| ZIMRA e-filing (VAT/PAYE portal submission) | Calculations complete. The portal submission call is a placeholder. |
| EcoCash / OneMoney / PayNow / ZimSwitch / bank APIs | Provider-neutral HMAC-signed webhook intake, replay protection, duplicate-delivery protection, atomic AR receipt + GL posting, retry/dead-letter handling and reconciliation implemented. Provider-specific protocols, credentials and live sandbox certification remain pending. |
| ZimSwitch direct debit | Not implemented. Bank statement CSV import with auto-matching is available instead. |
| SMS OTP / TOTP two-factor auth | TOTP login challenge, authenticator setup, and single-use recovery codes are implemented. SMS delivery/OTP provider integration remains pending. |
| Redis-backed refresh tokens | Currently issued as signed JWTs. Redis-backed rotation planned. |
| Background scheduling | Hosted scheduler runs accrual reversal, prepayment amortisation, revenue recognition, control tests, nightly reconciliation and integration retries. Tenant lifecycle jobs are dispatched to a separately configured worker; production worker deployment remains an operational acceptance item. |
| PPDPA public e-tendering portal | Tender lifecycle, invitation-only and self-registration vendor portal, token-bound bid submission, immutable evaluation evidence, procurement method/document catalogue, Section 69 file register, retention/legal holds and controlled disposal are implemented internally. Live PRAZ/e-GP publication/receipt and external statutory acceptance remain outstanding. See the procurement readiness documents. |
| Barcode / RFID hardware | Matching logic implemented. Physical scanner/reader integration pending. |
| S3, Meilisearch, SignalR | Not yet implemented. |

---

## Operations and Documentation

| Document | Purpose |
|---|---|
| [docs/OPERATIONS.md](docs/OPERATIONS.md) | Upgrade steps (generate the migration first), configuration, backups and recovery, monitoring and runbooks |
| [docs/READINESS_TRACKER.md](docs/READINESS_TRACKER.md) | Status of every item in the APEXERP readiness specification |
| [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md) | What the security and accounting audit found, what changed, how it was verified, and what is still open |

---

## Development Status

The enterprise module families (CRM, Grants, Group, Public Sector, Tax, Reporting, Governance, Exceptions, Organisation and Platform Administration) are being completed in current-main-based engineering branches. The active [enterprise module engineering status](docs/ENTERPRISE_MODULE_ENGINEERING_STATUS.md) records exact branch scope, implementation changes, verification boundaries and remaining acceptance work. Existing module code or a successful source-branch build is not treated as proof of production readiness.

Core implementations exist across the 16 ERP modules, but implementation breadth is not the same as complete customer acceptance or production readiness. The current production status and remaining release gates are recorded above; see [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md) for the engineering remediation history.

The GitHub Actions workflow (`.github/workflows/build.yml`) builds and tests the backend and frontend for pull requests, pushes to `main`, and the procurement governance branch. `scripts/smoke-test.sh` exercises the posting lifecycle and access control end to end.

The authoritative schema is always the committed EF Core migrations. `scripts/export-schema.sh` writes them out as one idempotent SQL script (`backend/database/schema.generated.sql`) for DBAs and audits. The older hand-written `schema.sql` was removed because it drifted.



### Procurement implementation and release status — PR #53

The procurement work was consolidated and **merged into `main` through PR #53** on 8 December 2026 (squash merge `c3b0eba9b71c6be257edc3cc1504bc62c213ef02`). It includes the Section 69 file-governance workflow (confidentiality permissions, authority-referenced retention schedules, legal holds, integrity-checked evidence storage and controlled disposal), procurement method/document catalogue and tender gates, vendor portal and bid controls, structured evaluation-report attestation, committee amendment/recusal controls, and procurement-to-AP settlement safeguards. Merge and CI success do not themselves authorise production deployment.

The production deployment gate is fail-closed. CI self-tests prove that a complete signed fixture is accepted and that missing provider credentials, disabled RLS and manifest tampering are rejected. This proves gate behaviour only; it is not external acceptance or a production deployment test.

**Historical verification note:** workflow [#49365789635](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49365789635) belongs to the earlier 8 December code head and is not the current release check. The 15 December production RLS activation and direct-endpoint evidence above supersede the older statement that production RLS was inactive. Current mainline verification is tracked by [#49657672418](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49657672418).

**Frontend dependency remediation: completed and verified.** The generated `frontend/package-lock.json` was committed in `d662354b9b26024ea37b70bb0de4fe1b921ce89b`. CI now uses the committed lockfile directly with `npm ci`, verifies that installation leaves it unchanged, and does not mutate dependencies or regenerate the lockfile during verification. The final production and full-tree npm audits both report **zero vulnerabilities**; the resolved dependency tree has no reported problems.

**External acceptance still outstanding:** PRAZ/e-GP, statutory identity/delegation, qualified signatures and revocation, independent performance-security issuer confirmation, third-party DMS, final notification delivery, payment disbursement, authoritative FX, production object-store immutability/version expiry, off-site WAL/PITR and secure-erasure evidence. These require real provider specifications, trust material, credentials and target-environment tests. Internal adapters, manual workarounds and CI fixtures do not close these gates.

The authoritative detailed status is [docs/READINESS_TRACKER.md](docs/READINESS_TRACKER.md), with the integration placement and acceptance plan in [docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md](docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md). This historical release note is superseded by the current production deployment and recovery verification recorded in the 13 December 2026 section above.

The CI workflow supports push, pull-request and manual `workflow_dispatch` runs. Dependency verification is now deterministic: it tests the committed lockfile rather than regenerating or silently repairing it. The final CI runs above verify the exact committed lockfile and current stacked implementation.

---

## Roadmap

Not yet done (details and rationale in [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md)):

- Login rate limiting and lockout; production SMS OTP provider integration
- Month-end close checklist, bank-reconciliation exception workflow with approvals, and three-way-match controls in procurement
- Production deployment and monitoring of the external tenant lifecycle worker
- Complete request DTO coverage for remaining endpoints; production RLS is active, while authenticated tenant A/B API reads/writes, cross-tenant identifier denial, company switching without tenant switching and populated child-table parent-integrity acceptance remain outstanding
- React Native mobile apps, predictive analytics and AI-assisted insights, provider-certified supplier/e-GP integrations, and an API marketplace

---

## Contributing

Contributions are welcome.

1. Fork the repository
2. Create a feature branch
   ```bash
   git checkout -b feature/new-feature
   ```
3. Commit your changes
   ```bash
   git commit -m "Add new feature"
   ```
4. Push the branch
   ```bash
   git push origin feature/new-feature
   ```
5. Open a pull request

---

## License

This project is licensed under the MIT License. See the `LICENSE` file.

---

## Author

**Munyaradzi (Bloodshed) Chiondegwa**
Full-Stack Software Developer · Fintech, Governance and Business Systems Specialist · Deaf Community Advocate

Munyaradzi holds an MBA and a Bachelor of Accounting (Hons) from Zimbabwe Open University, and both a BSc in Software Development and an Associate of Applied Science in Software Development from BYU-Idaho. His work sits at the intersection of financial governance, regulatory compliance, and software engineering, building systems like ApexERP that combine accounting rigour with modern application architecture.

[![Portfolio](https://img.shields.io/badge/Portfolio-Visit-00C7B7?style=flat-square&logo=netlify&logoColor=white)](https://munyaradzichiondegwa.netlify.app/)
[![LinkedIn](https://img.shields.io/badge/LinkedIn-Connect-0A66C2?style=flat-square&logo=linkedin&logoColor=white)](https://www.linkedin.com/in/munyaradzi-chiondegwa/)
[![GitHub](https://img.shields.io/badge/GitHub-Follow-181717?style=flat-square&logo=github&logoColor=white)](https://github.com/munyaradzichiondegwa)
[![Email](https://img.shields.io/badge/Email-Contact-D14836?style=flat-square&logo=gmail&logoColor=white)](mailto:chiondegwabm@gmail.com)

---

<p align="center">
  <b>ApexERP: Integrate. Optimize. Scale.</b><br>
  Built with ASP.NET Core, PostgreSQL, and Next.js, for Zimbabwe, for Africa, and beyond.
</p>



**PR #53 integration (8 December 2026):** PR #53 was squash-merged into `main` as commit `c3b0eba9b71c6be257edc3cc1504bc62c213ef02`. The final PR verification run [#48092421524](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48092421524) passed: **533 backend/PostgreSQL tests, 0 failed, 0 skipped**; frontend typecheck/tests/production build and dependency audits passed; migration drift, clean install, RLS, hardening, backup/restore and both recovery-profile gate suites passed. The merge triggered the first real Neon backup workflow [#48093499291](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48093499291), which failed at backup preflight because the GitHub Actions repository secrets `NEON_DIRECT_DATABASE_URL` and `APEXERP_BACKUP_PASSPHRASE` were empty or missing. No backup artifact or isolated restore evidence was produced. The managed production deployment workflow remains separately gated; the Vercel status check is currently rate-limited for 24 hours. No paid-plan upgrade is assumed.


**Recovery verification hardening:** `scripts/restore-test.sh` now validates operator inputs before database access, requires a checksum sidecar, verifies restored ledger/audit controls and cleans up scratch databases and temporary decrypted dumps on failure. CI runs dedicated negative-input regression tests. This improves the recovery tooling but does not replace a production WAL/PITR drill or measured RPO/RTO evidence; see [docs/OPERATIONS.md](docs/OPERATIONS.md) and [docs/READINESS_TRACKER.md](docs/READINESS_TRACKER.md).


### Production acceptance evidence integrity

The production procurement gate now expects a signed schema-v2 acceptance manifest bound to an immutable production environment identifier. Every required control references a separately stored evidence file with a pinned SHA-256 digest, verification method, test-run reference and UTC validity window. The gate rejects missing or modified evidence, expired approvals, path traversal/symlink escape and manifests intended for a different production environment. CI tests the verifier using synthetic fixtures only; this does not claim external acceptance or production DR/retention certification.


### Signed acceptance evidence v2 — verification

Historical PR #53 verification above is superseded by the merged-mainline status recorded in the current release section. Synthetic fixtures validate verifier behaviour only; external provider acceptance and production recovery evidence remain separate production authorisation requirements.


### Core ERP deployment without third-party integrations

ApexERP is designed to operate as a functional core ERP while external provider integrations are introduced incrementally. PRAZ/e-GP, statutory identity, qualified signatures, performance-security issuer checks, third-party DMS, notification delivery, payment disbursement, authoritative FX, object-store retention and secure-erasure verification are independently configurable capabilities, not universal startup requirements. Their switches default to `false`; enabling one requires its provider configuration and signed acceptance evidence. See [Operations — core ERP production gate](docs/OPERATIONS.md#3b-core-erp-production-gate-and-optional-external-integrations) and the [external integration blueprint](docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md).

When a connector is deferred, ApexERP uses its documented first-party/manual interim workflow and does not claim external publication, identity verification, qualified signature, issuer confirmation, notification delivery, payment settlement, provider immutability or physical erasure. A legally/contractually dependent action remains blocked even while unrelated ERP functionality continues. Core production security and encrypted recovery evidence remain mandatory. Recovery requirements now follow the actual database profile: managed Neon requires its verified logical-backup/restore and history-window evidence; self-hosted PostgreSQL requires WAL retention and PITR.



### Core ERP and deferred-integration verification — 8 December 2026

- Optional third-party integrations remain independently deferrable; their acceptance switches default to `false`. The core ERP uses documented first-party/manual workflows, while only the transaction that requires an unavailable statutory/provider action is blocked.
- Replaced 46 obsolete EF Core check-constraint mappings with the supported table-builder API and tightened nullable handling in AP/AR settlements, procurement attestation parsing, public-sector reconciliation, DSWT reconciliation and external cashbook import.
- Pull-request workflow [#48045212605](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48045212605) passed all three jobs on head `9bb8d3b0fad62eb872e48969732c730a89353733`: **528 backend/PostgreSQL tests passed, 0 failed, 0 skipped**; frontend typecheck/tests/build and both dependency audits passed; migration drift, clean install, hardening idempotency, least-privilege RLS runtime boot, backup/restore and deferred-integration gate tests passed.
- Backend build output contained **zero C# compiler warnings** after this cleanup. CI restore testing covered 162 tables and completed its isolated restore in 2 seconds; these are CI measurements, not production RPO/RTO evidence.
- Still required before production approval: for the actual managed Neon topology, a real live-database backup and isolated restore, evidence of the configured Free history window, measured backup-age RPO and restore RTO, plus monitoring/alert validation. Self-hosted WAL/PITR evidence is not required for managed Neon. No provider acceptance or physical-erasure claim is inferred from CI.

PR #53 is merged into `main`. Production approval remains subject to core production operational evidence, not the mere absence of optional third-party integrations.


### Bank-statement CSV timestamp validation — 8 December 2026

The first-party statement importer now accepts only explicit ISO-8601 timestamps with a UTC designator or numeric offset, supports fractional seconds, rejects locale-style date strings, and normalizes accepted values to UTC before period checks and transaction fingerprinting. Regression tests cover fractional-second acceptance and locale-style rejection.

### Production deployment and recovery hardening — 8 December 2026

- Production deployment verifies the signed, environment-bound acceptance bundle before deployment. The gate now selects recovery evidence by database profile: managed Neon requires digest-pinned `neonBackupRestore` and `neonHistoryWindow` controls; self-hosted PostgreSQL requires `walRetention` and `pitrRecovery`.
- The production deploy script synchronizes release scripts, Compose files and the PostgreSQL HBA configuration to the host without overwriting its secret `.env`. A failed logical or physical pre-deployment backup is now a hard stop before the production image changes.
- Daily backups now include an encrypted, checksummed physical PostgreSQL base backup with streamed WAL alongside the existing logical dump. The WAL archive and restore commands are separately configured; off-host physical-backup retrieval is required for a source-unavailable recovery drill. The backup service starts independently of PostgreSQL so recovery tools remain available during a database outage.
- Added an isolated PITR drill that restores the physical backup, replays WAL to an explicit UTC target, validates recovered data and measures RPO/RTO. It does not replace or promote the live production database.
- The daily backup scheduler persists its UTC completion marker only after both logical and physical backups succeed; failed attempts are retried, and regression tests verify restart-safe once-per-day behaviour.
- CI on code head `834b731b46ed79638aee7f3e640759411046cc51`: push run [#48069548377](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48069548377) and PR run [#48069561844](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48069561844) passed all three jobs. Backend/PostgreSQL: **533 passed, 0 failed, 0 skipped**; backend build succeeded with no C# compiler warnings. Frontend typecheck, tests and production build passed; dependency audits found **0 vulnerabilities**. Migration drift, clean install, RLS, hardening, backup/restore and signed deployment-gate checks passed.
- The isolated CI PITR fixture passed its recovery-boundary data assertion with measured RPO **4 seconds** and RTO **3 seconds**. These are CI fixture measurements only, not production SLO evidence. The latest code head also passes the backup scheduler retry/restart regression, WAL archiver health monitoring and alert-delivery checks.
- **Historical production gate — superseded 15 December 2026:** the managed-Neon workflow has since completed an encrypted pre-migration backup, guarded schema reconciliation and post-deployment API readiness check. The separate recovery rehearsal measured backup-age RPO and end-to-end RTO, but owner-approved RPO/RTO targets and an actual Neon PITR exercise remain outstanding. See the current production status above.
- Optional PRAZ/e-GP, statutory identity, qualified-signature, DMS, notification, payment, FX, object-store retention and secure-erasure integrations remain independently disabled by default. They do not block unrelated core ERP workflows; actions that require an unavailable capability remain fail-closed.

### WAL archive monitoring — 8 December 2026

Added a fail-closed PostgreSQL WAL archiver probe for operational monitoring. It checks archive mode/configuration, last successful archive freshness, cumulative archiver failures and clock skew, and can emit a JSON health report. CI regression fixtures cover disabled archiving, missing configuration, stale/future timestamps and archive failures. This is an operational alerting control, not production PITR evidence or proof of off-site/immutable retention.


### Continuous WAL archiver monitoring — 8 December 2026

The production backup service now runs the WAL archive health probe every 60 seconds independently of the daily logical and physical backup schedule. Non-zero checks are logged as alerts; configurable freshness/failure thresholds are passed through Docker Compose. CI exercises both the health probe's failure conditions and the scheduler's monitoring/once-daily-backup behaviour. Production log forwarding and alert delivery still require environment configuration.


The scheduler persists its last attempted UTC backup day on the backup volume to prevent duplicate daily backup runs after a container restart.


## PITR report-generation CI defect correction — 8 December 2026

- CI run [#48067215692](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48067215692) exposed a report-generation defect after the isolated PostgreSQL recovery had promoted successfully: the jq report template referenced `targetEpoch` without declaring the corresponding `--argjson` input.
- Corrected `scripts/pitr-restore-test.sh` to bind the already validated `TARGET_EPOCH` into the report generator. The recovery boundary logic and RPO/RTO calculations were not weakened.
- This is a genuine CI failure and is not marked passed. The corrected script and the WAL-monitor/scheduler regressions require a fresh full workflow run on the current head.
- The production gate remains fail-closed pending independently signed target-environment PITR and WAL-retention evidence.


Production backup operations support critical alert delivery through a configured HTTPS webhook. Configure `OPS_ALERT_WEBHOOK_URL` and, where required, `OPS_ALERT_WEBHOOK_TOKEN` in the production secret store. CI verifies the request contract with a mock receiver; a live delivery receipt remains a production acceptance requirement.


### Managed Neon Free recovery profile — 15 December 2026

ApexERP's hosted topology uses Vercel for the frontend, Render Free for the API and Neon Free for PostgreSQL. The self-hosted Docker Compose WAL-archiving profile is not the backup mechanism for this managed-Neon production database.

The no-paid-plan workflow in `.github/workflows/neon-free-backup.yml` runs a daily encrypted logical backup, verifies its keyed HMAC and SHA-256 integrity, restores it into an isolated PostgreSQL/PostGIS instance, and rehearses the current migration chain, RLS policies, runtime role and API readiness on that restored copy. GitHub Actions recovery artifacts are retained for 30 days. The latest confirmed full run is [#49345847859](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49345847859).

**Current Neon Free recovery limits:**

- The production project history window is configured to **6 hours** (21,600 seconds), with a **1 GiB change-history limit**. Neon-managed instant restore/Time Travel is available within that window, subject to the plan limit.
- Automated snapshot schedules are not available on the Free plan. One manual snapshot is available, but storage is billed at **US$0.09 per GB-month**; no manual snapshot was created.
- The daily encrypted logical backup remains the independent recovery path. Its nominal backup-age exposure can approach 24 hours immediately before the next successful scheduled run.
- The 14 December production-derived isolated rehearsal measured **44 seconds RPO** (backup age at restore start), **1 second logical restore duration**, and **58 seconds end-to-end RTO** through successful RLS-enabled API readiness. These are measurements from an isolated copy, not approved production recovery objectives or a production incident drill.
- The rehearsal used the encrypted logical backup, **not** Neon PITR. Provider PITR availability is recorded separately from whether a PITR restore has actually been exercised and verified.

The evidence-merging correction in PR #119 aligns the backup and migration-rehearsal artifacts so the backup evidence carries the same end-to-end `measuredRtoSeconds` required by the managed-Neon deployment gate. Until a post-merge backup/restore/rehearsal run produces that aligned artifact, the current backup evidence is not sufficient for signed recovery acceptance.

No production RPO/RTO defaults are assumed. The service owner must approve positive integer targets that reflect business impact and the daily backup cadence. Do not create paid snapshots or upgrade Neon/Render to close this gate.


## Neon restore extension compatibility correction — 8 December 2026

The PostgreSQL 17 restore target resolved the earlier PostgreSQL 16 transaction_timeout incompatibility. The next live restore then reached pg_restore and failed because the Neon source database includes the pg_session_jwt extension, which is not shipped in the standard PostGIS container. This extension supplies JWT session functions used by PostgreSQL RLS and must not be silently omitted or replaced with permissive stubs.

The corrective workflow change uses the Debian-based PostgreSQL 17/PostGIS 3.5 image and installs the upstream-compatible pg_session_jwt 0.5.0 PostgreSQL 17 package from the signed Pigsty APT repository before restoring. The extension is portable to PostgreSQL deployments; the restore must still prove that the actual dump restores its extension objects and tenant policies. The extension install step and a new live run remain unverified until CI and the main-only Neon workflow complete.

Live evidence: [Neon workflow run #48111585978](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48111585978). Encrypted backup, checksum/HMAC sidecars and artifact upload passed. Restore failed at CREATE EXTENSION pg_session_jwt; no recovery-evidence artifact was emitted. Production recovery acceptance remains open.



### Reporting permissions and accounting-framework acceptance

Financial-statement reads use `reports.financial.read`; creating financial-statement disclosure notes requires the separate `reports.disclosures.manage` permission. Reporting framework profiles and standard references are effective-dated configuration, not accounting-rule engines or compliance certification. The [Reporting & BI completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md) records the implemented foundations and outstanding acceptance work across IFRS 18, IFRS for SMEs, US GAAP, IPSAS, Zimbabwe statutory/PAAB reporting, disclosures, budgets/forecasts, consolidation, statutory exports and report permissions.


The Reporting & BI API also exposes `GET /api/v1/reports/cash-forecast` (1–26 weeks; 13 by default), reusing the existing company-scoped cash forecast rather than duplicating calculations. The forecast opening position is derived from posted bank-control GL balances in company base currency (not by adding bank-account balances denominated in unlike currencies); outstanding AR/AP are converted using invoice exchange rates. Payroll, tax and other unscheduled cash flows are excluded and it is not a complete liquidity forecast.

The Reporting & BI workspace now includes a dedicated **Cash Forecast** tab that displays and exports the existing 13-week AR/AP-and-bank-balance forecast, including weekly inflows, outflows, net movement and projected closing cash. Its explicit exclusions remain visible in the UI and export; it must not be treated as a complete budget or liquidity forecast.

The generated accounting-policies note no longer asserts IFRS-specific revenue, inventory, IAS 16 or FX treatments for every entity. It now states the configured accounting basis, requires policy choices to follow the effective approved framework, and flags management's responsibility for completing material disclosures. This prevents a generic note from implying US GAAP or IPSAS compliance.


### PDF and Excel financial statement pack exports — 9 December 2026

The Reporting & BI workspace now offers authenticated **Full Pack PDF** and **Full Pack Excel** exports for the selected reporting period, alongside the existing tab-level CSV export. Both document endpoints rebuild the same company-scoped financial statement pack used by the reporting API and include separate worksheets/sections for financial position, profit or loss, changes in equity, cash flows, notes and reporting metadata. Excel output is a genuine Office Open XML `.xlsx` ZIP package with multiple worksheets; PDF output is a generated PDF document. Both endpoints require `reports.financial.read` and validate the requested date range. These are document-format exports of the existing schedules, not evidence that all framework-specific statutory disclosures, PAAB mappings or legal filing templates are complete.

**XLSX package integrity:** workbook generation writes namespace-qualified SpreadsheetML, content-type and relationship parts. CI regression coverage parses these XML parts and verifies worksheet relationships; malformed XML is treated as a failed export, not a successful download.


### IFRS 18 operating-expense presentation — implementation in progress (10 December 2026)

The existing five-category IFRS 18 register remains the primary classification authority. A separate backend operating-expense presentation service and API have now been added on PR #61:

- `GET/PUT /api/v1/reports/ifrs18/operating-expense-policies` lists and prepares the company-level effective-dated Nature/Function/Mixed policy; `POST /api/v1/reports/ifrs18/operating-expense-policies/approve` requires independent approval.
- `GET /api/v1/reports/ifrs18/operating-expense-mappings` lists the company-scoped allocation register.
- `PUT /api/v1/reports/ifrs18/operating-expense-mappings` creates effective-dated Nature, Function or Mixed allocation drafts, with mandatory nature classifications and function lines for Function presentation.
- `POST /api/v1/reports/ifrs18/operating-expense-mappings/approve` requires approval by a different user.
- `GET /api/v1/reports/ifrs18/operating-expense-presentation` derives presentation lines and nature disclosures from posted/reversed GL journal lines, includes nature-to-presentation-line reconciliation, and reports incomplete mappings or reconciliation differences. Only expense accounts with an approved primary Operating classification for the entire period are eligible.
- `GET /api/v1/reports/ifrs18/operating-expense-comparative-bridge` re-presents the selected comparative posted-GL population using the current period's independently approved policy and allocations, retaining original/restated lines, per-line movements and a SHA-256 source fingerprint built from the exact journal-line population and governing mappings.
- `POST /api/v1/reports/ifrs18/operating-expense-disclosure-snapshots` seals only complete, reconciled comparative disclosures. One immutable snapshot contains both the IFRS 18 profit-or-loss category bridge and the operating-expense nature/function bridge under a single SHA-256 integrity hash. Sealing requires both bridges to be complete and their subtotals, category totals and account-line totals to reconcile. `GET /api/v1/reports/ifrs18/operating-expense-disclosure-snapshots/{snapshotHash}` retrieves and verifies the saved snapshot. A PostgreSQL trigger prevents updates/deletes of snapshot records; the API verifies the SHA-256 payload on retrieval.
- `GET /api/v1/reports/ifrs18/operating-expense-disclosure-snapshots?take=25` lists the latest company-scoped snapshots after verifying each stored payload. Reporting & BI shows the saved register and can reopen a prior snapshot with its original reporting periods.
- `/api/v1/reports/comparative-statement-pack.pdf` and `.xlsx` export both full periods and the IFRS 18 comparative bridges (profit-or-loss category and operating expenses), including account/category/line movements. Where IFRS 18 B41 requires prospective treatment, the original comparative is preserved and the current-assessment analysis is labelled as disclosure only, not as a restatement. When a sealed snapshot hash is supplied, both bridges are taken from that same verified snapshot.


The operating-expense result is now included in full and comparative statement-pack responses and in the PDF/XLSX exports; each explicitly selected period is evaluated against its own effective-dated allocations. This is a backend implementation increment, **not a completed IFRS 18 workstream**. The allocation and approval workspace is available at `/reports/ifrs18-expenses`, linked from Reporting & BI; it supports basis selection, effective dates, account nature/function allocation, draft submission, independent approval and reconciliation preview. A separately governed company-level Nature/Function/Mixed policy register is now implemented with effective dates, documented rationale, independent approval, overlap prevention and audit events. The report is blocked from complete status unless the approved policy and account allocations cover the whole period and agree. The comparative statement-pack API retains the originally reported comparative expense presentation and, where permitted, recalculates it under the current period's independently approved policy and allocations, with per-line movements and a SHA-256 source fingerprint. If the main-business-activity assessment changes, the original comparative is preserved under IFRS 18 B41 and the new-assessment comparison is disclosure analysis only. The same sealed snapshot also retains the original/restated profit-or-loss category and account-line bridge; the snapshot hash covers both bridges, and PDF/XLSX comparative exports use both sealed results. Snapshot sealing is blocked unless both bridges are complete and the profit-or-loss subtotals, category totals and account-line totals reconcile. The UI displays the bridge and CSV export includes its line movements. The PostgreSQL GL regression now verifies that a posted capitalisation journal credits the operating-expense account and debits an asset account, reducing the IFRS 18 expense total and changing the source fingerprint; it then reverses that journal and verifies that the expense balance is restored without double counting. Comparative PDF/XLSX export tests verify that both formats preserve the same original/restated lines, line movements and source fingerprint, and API authorization tests keep comparative read and export permissions separate. The PostgreSQL regression exercises every `JournalSource` enum value (Manual, AR, AP, Payroll, Inventory, Assets, Bank, Procurement, Manufacturing, Accrual, Prepayment, Revenue, Impairment, Provision and FX revaluation), explicit Financing-category exclusion, capitalisation credits and reversal netting. Snapshot UPDATE, DELETE and protected-key takeover are rejected while ordinary company settings remain mutable; snapshot listing/retrieval is tested across companies in the same tenant and across separate tenants. Snapshot retrieval/listing now has both same-tenant cross-company and cross-tenant isolation regression coverage. The Reporting & BI UI now hides CSV, PDF and Excel export controls unless `reports.export` is granted; browser acceptance verifies a read-only financial-report user cannot export or seal a disclosure. Backend authorization and PDF/XLSX parity are also tested. The remaining release gate is independent accounting review and confirmation of the reporting entity's approved policy and effective-dated account allocations.

### IFRS 18 main-business-activity assessment change — prospective B41 treatment (14 December 2026)

A main-business-activity assessment change is now applied prospectively from its effective date. The comparative statement remains as originally reported; the system separately presents the effective date, prior-period affected account classifications and amounts, and current-period P&L amounts before and after the change. The current-period P&L presentation aggregates posted GL activity across approved effective-dated mapping/profile segments. The IFRS 18 Reporting Configuration screen supports drafting and independent approval of activity assessments and primary P&L mappings, including explicit mapping-to-profile links. Comparative operating-expense presentation is also preserved when the P&L assessment must be applied prospectively. Disclosure snapshot sealing requires all affected P&L segments and analysis to reconcile. Incomplete coverage or multiple unsupported assessment transitions fail closed. Account categories remain explicit, independently approved mappings; each changed account mapping must be linked to the previous/current approved activity-profile IDs for B41 attribution, otherwise the disclosure remains incomplete. The business-activity profile does not infer classifications. This is an implementation control, not IFRS 18 compliance certification; independent accounting review and entity evidence remain required. Browser-level snapshot lifecycle and role-permission acceptance tests are implemented and passed in CI run #48581194033; the browser workflow verifies both PDF and Excel exports carry the same sealed snapshot hash; users without `reports.export` cannot see CSV/PDF/Excel export controls, and users without `reports.disclosures.manage` cannot see the snapshot-sealing action. The workstream is therefore still in progress and is not certified IFRS 18 compliance. The API result must not be treated as a certified IFRS 18 statement or note until those gates pass. See [docs/IFRS18_OPERATING_EXPENSE_PRESENTATION_DESIGN.md](docs/IFRS18_OPERATING_EXPENSE_PRESENTATION_DESIGN.md) and the [Reporting & BI completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md).

Engineering verification: the full GitHub Actions build, backend PostgreSQL integration suite, frontend checks and migration/recovery acceptance workflow run on this enterprise engineering branch as well as the primary supported branches.


### Group reporting FX notes and dividend attribution — 18 December 2026

The group statement-pack work now translates note amounts from their source records instead of applying one blanket rate to aggregated schedules. Open AR/AP invoice balances are translated in their invoice denomination at the reporting-date closing rate. Share-capital and segment journal movements use their posting-date rates. Intra-group transaction disclosures use transaction-date rates. FIFO inventory uses remaining cost-layer receipt dates; AVCO inventory reconstructs a rolling weighted-average historical translation rate from dated receipts and issues, and is accepted only when the reconstructed quantity/value reconciles to the inventory register. PPE historical-cost balances use acquisition-date rates; revalued balances use the latest fair-value measurement-date rate, with subsequent depreciation translated at its posting dates and the derived functional carrying value checked against the fixed-asset register. Effective-rate evidence, including source references and inverse-quote use, is returned with translated note amounts. Missing rates, unsupported valuation bases, incomplete movement histories and unreconciled source schedules remain explicit exceptions; source functional-currency schedules are retained.

Dividend declarations now carry a recipient classification: parent owners, non-controlling interests, or a named intra-group company. Existing declarations default to unclassified and can be classified through the authenticated equity API. Group attribution requires a matching posted declaration journal dated on the declaration date. NCI-only distributions are translated at declaration-date rates and reallocate the pro-rata parent/NCI share of the subsidiary distribution without changing total group equity. An intra-group distribution is treated as eliminated only when the recipient is within the consolidation group and a matched, journal-linked intercompany transaction agrees on recipient, date, amount and currency; otherwise it remains a review exception. API acceptance covers missing/out-of-tenant recipient rejection, dated share-capital translation, owner/NCI attribution and unmatched intra-group dividend exceptions.

These changes extend the existing group pack and do not certify statutory notes or any accounting framework. Full group note approval, complete qualitative/framework disclosures, external accounting review, and exact-head CI are still required. PR #141 remains draft/open/unmerged; no production deployment is implied.


### Group consolidation and consolidated statement pack — implementation candidate (18 December 2026)

The Group workspace now has an integrated consolidated reporting path covering the statement of financial position, profit or loss, direct-method cash flow, changes in equity and entity-level notes. It includes effective-date FX translation and rate provenance for supported cash and note source records; intercompany cash settlement matching; parent-owner and non-controlling-interest profit/CTA attribution; dividend recipient classification; matched intra-group dividend elimination; cross-statement reconciliation; and PDF/XLSX export endpoints with a report fingerprint. Unmatched settlements, missing/future-only rates, unsupported source histories, unclassified dividends and unreconciled movements remain visible exceptions; the pack must remain DRAFT/incomplete where those conditions apply.

The group implementation extends the existing **Group Consolidation**, **General Ledger**, and **Reporting & BI** workspaces; it does not create a second ledger or post consolidation adjustments into legal-entity books. Group exports are not statutory certification. Durable group-pack snapshot sealing/list/reopen and the prepared/reviewed/approved/published issuance workflow are implemented with frozen membership, hash verification, separate permissions and four-stage maker-checker controls. Exact-head PostgreSQL/API/browser verification remains pending; framework-specific group presentation/disclosures, qualitative note review and independent accounting approval remain open.

**Verification status:** PR #141 exact-head run [#50247719054](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50247719054) passed migration/hardening and frontend typecheck/unit/build/dependency checks, but failed one backend assertion (732/733) and one browser assertion (21/22). The NCI expected value and PDF/XLSX browser URL-array assertions have been corrected on the branch; a new exact-head run is required before acceptance or merge. PR #141 remains draft/open/unmerged. See the [Reporting & BI completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md), [readiness tracker](docs/READINESS_TRACKER.md), and [enterprise module engineering status](docs/ENTERPRISE_MODULE_ENGINEERING_STATUS.md).



Group statement-pack issuance now has a separate immutable snapshot workflow: the preparer can seal the exact five-statement payload together with its frozen member-company scope, list and reopen the saved snapshot by SHA-256, and export PDF/XLSX from that saved payload rather than recalculating against changed ledger data. Snapshot creation is an evidence-preservation step, not an approval or publication state; draft limitations remain visible and independent approval/framework review is still required. The new workflow remains subject to exact-head PostgreSQL, API, frontend and browser acceptance before merge.

The sealing operation uses the same tenant-scoped group-tree transaction lock as hierarchy changes, so the stored pack and frozen member-company list are captured against one consistent group structure. Sealing and snapshot exports require both group-read and `reports.export`; saved-snapshot read/list remains group-read scoped.


Company and group statement-pack outputs now expose an explicit reconciliation-derived issue status: unreconciled packs are labelled DRAFT, while reconciled packs are labelled as subject to approval. This is not a publication, statutory sign-off or framework-compliance state.


The framework requirements index is maintained in [Framework Accounting & Disclosure Matrix](docs/FRAMEWORK_ACCOUNTING_DISCLOSURE_MATRIX.md). It maps the major accounting and disclosure topics to IFRS, IFRS for SMEs, US GAAP and IPSAS authoritative references, with explicit implementation, licensing, effective-date and independent-validation boundaries. It is a controlled reference baseline, not a claim of framework compliance.


## Reporting, Group and framework-governance engineering — 18 December 2026

The Reporting & BI and Group workstream now includes immutable company/group statement snapshots, hash-verified saved exports, a maker-checker report issuance lifecycle, and group qualitative disclosure templates. Company and group issuance records use append-only, hash-chained evidence; preparer, reviewer, approver and publisher must be distinct. Approval is fail-closed until statement reconciliations, disclosure completeness and framework accounting-engine coverage are independently evidenced.

The framework policy register supports effective-dated, versioned recognition, measurement, presentation and disclosure-policy configuration for IFRS, IFRS for SMEs, US GAAP and IPSAS. Zimbabwe PAAB adoption and local-pronouncement precedence are maintained separately from the framework selector. A configured policy is not an executable accounting engine or certification; all required topic engines remain subject to implementation and independent validation. The Group screen exposes a code-based qualitative disclosure checklist for every group entity and consolidated notes.

The reporting workspace also exposes posted-GL drill-down by cost centre, segment, fund centre and grant. AR/AP reconciliation now uses inclusive period-end cutoffs and only posted invoice/receipt/payment journals and allocations. The broader historical valuation, payroll/tax and remaining subledger bridges are still under acceptance.

No IFRS, IFRS for SMEs, US GAAP, IPSAS or Zimbabwe statutory compliance certification is claimed. Independent accounting review and current production recovery/security evidence remain release gates.


### Budget performance and scenario analysis — 18 December 2026
- Added a Reporting & BI budget-performance facade over the existing approved Public Sector Budget Allocation, Grant Budget and Project budget services. The API preserves the basis of each source: public-sector fiscal-year approved allocation vs posted GL actual; grant-to-date budget vs grant-tagged posted GL actual; project-to-date budget vs approved timesheet billable value (not ledger cost).
- Added an assumption-driven management scenario API and Reporting & BI screen. It uses the trailing three calendar months of posted GL income/expense as a baseline and compounds user-supplied monthly growth assumptions for up to 24 months. It is explicitly not an approved budget, statistical forecast, full cash forecast or accounting measurement.
- Reconciliation now blocks historical inventory, fixed-asset and bank reconciliations when only current-position registers are available. Payroll reconciliation is restricted to same-company posted payroll journals and periods on or before the as-of month.
- Still required: periodised commercial/NGO budgets, approved forecast versions, dimension-level budget/actual comparisons, quantified variance explanations, seasonal/backlog/capacity/working-capital/FX assumptions and complete historical inventory/fixed-asset/bank source snapshots. Historical payroll liabilities, PAYE/NSSA, tax, projects, grants and public-sector commitment bridges need dedicated control-account acceptance.

### Reporting & BI acceptance and release boundary — 18 December 2026
- Group statement snapshots now have immutable Prepared → Reviewed → Approved → Published issuance evidence, distinct actor controls, saved-snapshot reopening and PDF/XLSX exports. Approval/publication remain blocked until accounting reconciliation, disclosure and framework-policy coverage gates pass.
- Added a [Group Report Independent Accounting Review Checklist](docs/GROUP_REPORT_INDEPENDENT_ACCOUNTING_REVIEW_CHECKLIST.md). It prepares the evidence and sign-off process; no independent accounting opinion has been issued.
- The framework matrix and effective-dated policy register cover IFRS, IFRS for SMEs, US GAAP and accrual IPSAS, including share-based payments, held-for-sale/discontinued operations, insurance contracts, EPS, interim reporting, hyperinflation, extractive activities and social benefits. Frameworks with no direct equivalent are identified explicitly. Executable recognition/measurement, presentation and disclosure engines remain incomplete and all engine-completeness flags remain false. No compliance certification is claimed.
- Management reporting now includes a budget-performance facade, assumption-driven GL scenarios and posted-GL dimension drill-down for branch, cost centre, segment, fund centre and grant. Public-sector, grant and project comparisons retain different source and period bases; grant/project figures must not be described as period-aligned GL actuals.
- Subledger reconciliation covers AP, AR, inventory, fixed assets, payroll, bank and invoice VAT/WHT tax control accounts. The tax bridge matches approved mappings and immutable invoice tax components to exact posted journal lines and exposes unlinked/manual control-account movements. Historical-source limitations remain surfaced. The PAYE/NSSA/AIDS Levy payroll-to-GL bridge is now implemented; statutory filing/payment evidence, withholding filing liabilities, project/grant, public-sector commitment and additional control-account bridges remain open.
- Read-only production Neon review found 66 applied migrations at source, no automatic snapshot schedule, one manual snapshot limit, six-hour PITR history, an unprotected production branch, no IP allowlist and public connections enabled. The daily encrypted backup workflow has now restored a production-derived copy and rehearsed the active branch through 69 migrations (Actions run [50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455)): measured backup-age RPO 59 seconds, restore-to-API-readiness RTO 79 seconds, API health HTTP 200, RLS/runtime-role/signed-context and forged-bypass checks passed. Production was not modified. PITR remains unverified, the 59-second RPO is not the daily schedule's maximum loss window, and app-connection TLS proof is outstanding. See [Neon production recovery evidence](docs/release-evidence/neon-production-recovery-2026-12-18.md). Production release still requires approved network restrictions, independent accounting sign-off and exact-head CI.

### Periodised grant budget reporting — 18 December 2026
The Reporting & BI API now includes selected-period grant budget reporting. Monthly grant budget rows are compared with posted/reversed grant-tagged GL actuals for the same company and date range. Annual grant budgets are not prorated into partial years; excluded annual budget accounts remain visible and the report flags non-comparable periods. PostgreSQL acceptance tests have been added, pending exact-head CI confirmation. This does not yet complete periodised commercial/project budgets, approved forecast versions or dimension-level budget/actual comparisons.

### Payroll statutory reconciliation — 18 December 2026
The Controls reconciliation service now includes a PAYE/NSSA/AIDS Levy bridge from posted payroll detail to the exact liability lines in posted Payroll journals. It validates company-owned Liability accounts, source currency, exchange-rate and functional-currency values, and blocks missing/duplicate posting legs and unposted payroll runs. This is a ledger bridge, not proof that statutory returns were filed or liabilities paid; filing and payment evidence remain separate controls. PostgreSQL acceptance tests have been added and await exact-head CI confirmation.


### Periodised grant budget negative-case acceptance — 18 December 2026
Added PostgreSQL coverage proving selected-period grant comparisons retain actual-only accounts as explicit variances while excluding draft journals, out-of-period postings and postings tagged to a different grant. This extends the periodised grant reporting acceptance boundary; exact-head CI is required before the new test is considered passed.

### Production Neon recovery evidence — 18 December 2026
A production-derived encrypted Neon backup and isolated restore/migration rehearsal passed in [GitHub Actions run #50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455). The restored copy matched source schema/extensions, advanced from 66 to 69 migrations, passed RLS/runtime-role and signed-context checks, rejected a forged bypass, and reached API health HTTP 200. Measured RPO sample: 59 seconds; end-to-end restore-to-API-ready RTO sample: 79 seconds. No production data or schema was changed. PITR remains unverified and production branch protection, IP allowlisting, active app TLS proof and independent signed approval remain open. Evidence: `docs/release-evidence/production-neon-security-recovery-assessment-2026-12-18.md`.


### Tax return posting-evidence control — 18 December 2026
VAT and WHT period reports now require source invoices to link to a same-company Posted journal. PostgreSQL acceptance excludes invoice rows with no journal, a draft-linked journal, out-of-period activity and other-tenant activity. This is a source eligibility control, not proof of ZIMRA filing/payment and not a substitute for the tax-control-account bridge or complete reversal/credit-note treatment.


### NGO grant budget cost-centre reporting — 18 December 2026
Grant budget lines now support an optional company-owned cost centre, and the budget-line API validates the account and cost centre against the authenticated company. The selected-period grant budget report matches budget and posted/reversed grant-tagged journal actuals by GL account and cost centre, retains unallocated and actual-only combinations, and requires complete month coverage for each account/cost-centre schedule. A PostgreSQL unique dimension-period index prevents duplicate annual/monthly budget keys, including duplicate null (unallocated) dimensions. Migration: `20261218150000_AddGrantBudgetCostCentreDimension`. This is operational dimensional budget reporting, not yet a versioned approved forecast workflow.


### Grant budget cost-centre dimension — 18 December 2026
Grant budget lines now optionally carry a company-owned cost centre, with an FK, restricted deletion, a unique grant/account/cost-centre/year/month key (including unallocated/null cost centres), and a period reporting service that separates actuals and variances by cost centre and GL account. Annual budget rows are not prorated into partial years; monthly schedules must cover the selected months; actual-only combinations remain visible and make the comparison non-comparable. Added PostgreSQL acceptance for separate cost-centre variances. Exact-head verification is required; this feature is not yet release-approved.


### Grant budget migration and reporting browser follow-up — 18 December 2026
The first post-implementation CI run compiled the backend successfully but found EF drift because the new composite grant-budget index supersedes the redundant GrantId-only FK index. The migration now drops that redundant index and restores it on rollback, and the EF snapshot no longer declares it. The same run's reporting browser test progressed past its ambiguous label selector and exposed a second locator issue: the account name is rendered in the same table cell as its account code. The assertion now matches the account-name substring within that cell. These corrections require a fresh exact-head CI run; no migration or browser pass is claimed.


### Project posted-expense GL bridge — 18 December 2026
Added a project GL bridge endpoint that compares the project budget with posted/reversed expense journal lines tagged to the project's cost centre only when that cost centre belongs to exactly one project in the company. Shared cost centres and projects without a cost centre return an explicit non-comparable allocation status; no proportional allocation is invented. Approved timesheet billable value remains a separate operational measure and is never substituted for project cost. Exact-head backend/PostgreSQL and authenticated API acceptance are pending. Commercial budget versioning, approved forecast/scenario governance and broader project/procurement/manufacturing/public-sector source-to-GL bridges remain open.


### Exact-head follow-up — grant budget and payroll fixture corrections — 18 December 2026
The previous backend run exposed a partial-year grant test that expected an annual budget account row to remain visible even though its amount is excluded from the selected partial period. The reporting service now retains that account/dimension row with zero included budget and keeps the report non-comparable; it does not prorate the annual amount. A payroll statutory mismatch test also edited a posted journal line, contrary to the ledger immutability invariant. The fixture now creates a separate balanced posted adjustment journal to produce the deliberate PAYE mismatch. These corrections, the project GL bridge and its shared/unassigned-cost-centre negative test, and the 70-ID migration inventory correction all require a fresh exact-head CI run. No pass is claimed.


### Project-linked ledger, procurement and production dimensions — 18 December 2026
ProjectId is now a first-class optional journal-line dimension. GL posting validates that a referenced project belongs to the posting company, is active on the journal date, and agrees with its configured cost centre and linked grant; journal reversals preserve the project dimension. The project budget bridge now reads directly tagged posted/reversed expense lines and uses an exclusive cost-centre fallback only for legacy untagged lines. Work orders, inventory production issue/receipt journals, purchase orders, goods-receipt journals and PO-linked AP invoices now carry the project dimension. Procurement receipt and AP expense journal lines retain that project ID. PostgreSQL acceptance has been added for direct project-tagged expense reporting, PO/GRN attribution and AP invoice attribution; exact-head CI is pending. This does not yet provide payroll-to-project allocations, work-order labour/overhead source evidence, project-specific commitment ledger presentation, project-specific WIP roll-forward or independently accepted end-to-end project cost reconciliation.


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


### Exact-head accounting bridge regression corrections — 18 December 2026
The failed backend run on head 6510e7a identified 11 failures. Corrective changes now include: payroll statutory reconciliation compares reconstructed payroll liabilities with full closing GL control-account balances so manual adjustments/reversals remain visible; impairment results return the asset's pre-test carrying amount as gross cost; the payroll dimensional test now uses an explicit tenant-owned active company; PO-linked inventory invoices are tested against their GRNI clearing line (rather than an expense line); project reversal acceptance verifies each reversed line preserves its own original dimensions; the historical tax migration fixture accounts for the later ProjectId schema addition; and framework coverage assertions match the service's explicit non-certification status. These corrections are committed on the PR branch. They are not accepted until a clean workflow completes on the exact final head. The prior 784/795 result remains failed and is not superseded by a pass.


## Accounting engine and subledger completion status — 18 December 2026

ApexERP now contains bounded executable accounting treatments for inventory, PPE, customer-contract revenue, fixed-payment lessee leases, impairment and provisions across the explicitly supported framework/topic combinations. Public-sector appropriation/commitment/AP reconciliation, procurement lifecycle exception reporting, payroll dimension posting and manufacturing WIP labour/overhead journals have also been expanded. These capabilities are not a blanket framework-compliance certification. Project payroll allocation from approved timesheets, full project WIP settlement/reconciliation, remaining procurement payment/accrual reversal cases, comprehensive public-sector appropriation-to-GL schedules, financial-instrument/ECL and tax/grant treatments, complete framework-specific presentation/disclosures, and independent accounting validation remain open. PR #141 is under exact-head verification; its latest observed backend result is 793/795 passed on an earlier commit, and the current head has not yet passed CI. Do not treat the branch as production-certified or merge-ready until backend, frontend, migration and authenticated acceptance checks pass on the same final commit.


The current follow-up also tightens subsidiary inventory note retrieval under the controlled group-reporting scope and serialises approved-timesheet payroll labour allocations by employee/payroll period to prevent concurrent over-allocation. A PostgreSQL concurrency regression is included. Exact-head workflow #50337928627 is pending on `8a8e0be69daabe95a1cbfa94f5bc7f6d932df799`; these changes are not yet verified or production-certified.


### Exact-head verification corrections — 18 December 2026
The latest review corrected two PostgreSQL acceptance defects before merge: group PPE note source schedules now read subsidiary asset categories, fixed assets, revaluations and depreciation under the explicit group-company scope, so the functional carrying amount can reconcile to the same entity's fixed-asset register; AP commitment realisation reversal now persists the compensated commitment aggregate inside the enclosing transaction before appending its trigger-validated negative ledger event. The reporting API regression asserts no PPE carrying-value reconciliation exception and retains the expected EUR 110 / USD 165 translated balance. These fixes are committed on the AP reversal branch; final backend, frontend, migration, RLS/recovery and browser checks are still pending. No merge or production release is claimed.


Final verification baseline: documentation and the group PPE/AP commitment reversal corrections are included in the current branch head. Merge remains blocked until the exact-head GitHub Actions workflow completes successfully.


### 18 December 2026 — group-note and reversal acceptance follow-up
The first full pipeline after the PPE and commitment-ordering corrections passed frontend/browser and migration/security/recovery jobs. Backend tests then confirmed that the initial group-note pack now has all required amounts translated after PPE reconciles; the previous false expectation was stale because the PPE discrepancy was the only initial translation blocker. The later unposted AR/AP and missing-rate cases continue to require incomplete translation. The AP concurrency regression now clears its original EF tracking context after the two independent reversal attempts so the acceptance assertions read committed database state rather than previously tracked Posted/Released entities. Final exact-head backend verification remains pending.

The latest acceptance-only corrections are included in the current branch head: group notes now assert successful initial translation when PPE reconciles, and the AP concurrency test clears stale EF tracking before verifying the committed reversal. The exact-head workflow remains the merge gate.


### 18 December 2026 — authenticated issuance acceptance correction
The latest exact-head backend run passed 794/795 tests. The remaining failure exposed a test-fixture identity problem: maker-checker tokens used role names and permission subsets that did not match the persisted role record, and several distinct preparer/reviewer/approver/publisher actor IDs were not seeded as active tenant users. The fixture now seeds each actor, uses the persisted role name and exact permission set for that role, and gives the group-reader and financial-reader scenarios their own exact-match roles/users. This preserves the production tenant-membership validator and makes the issuance/policy workflow acceptance test exercise authenticated actors rather than bypassing membership checks. Final exact-head CI remains pending.

The current final verification candidate also corrects authenticated maker-checker fixtures to use active seeded users and exact persisted role/permission claims. The full backend, frontend, browser, migration, RLS and recovery pipeline must pass on the resulting exact branch head before merge.


### 18 December 2026 — framework coverage acceptance correction
The latest full-head run passed frontend/browser and all 36 migration, RLS and recovery checks; backend passed 794/795 tests. The remaining failure was a stale exact-string assertion in the authenticated framework-policy coverage test: the service correctly reports “Policy configured — executable accounting treatment not yet linked” for the configured revenue policy. The test now asserts that current status. This does not change framework coverage or certify the revenue engine; completeness flags remain false. A fresh exact-head full pipeline is required before merge.

The latest final verification candidate includes the framework coverage assertion correction; it preserves all false framework/engine completeness flags. Full exact-head backend, frontend, migration, RLS, recovery and browser checks remain required before merge.


### 19 December 2026 — AP reversal procurement-certification safeguard
AP invoice reversal now checks the append-only procurement lifecycle before compensating the original GL journal. If the invoice has an active certified contract payment milestone, reversal is blocked until an independently authorised certification-withdrawal workflow exists. This prevents an invoice from being cancelled in AP/GL while its statutory procurement payment certification remains in force. The safeguard is included in the current PR #142 engineering candidate. PostgreSQL integration coverage now verifies the uncertified and certified paths. Exact-head backend, PostgreSQL, migration, frontend and browser verification is pending.


### 19 December 2026 — exact-head reporting FX acceptance correction
The full #142 pipeline reached 794/795 backend tests; frontend/browser and migration/security/recovery jobs passed. The sole failure was an obsolete assertion in the inherited Reporting & BI authenticated API test: the group-note translator identifies an intra-group disclosure by its stable schedule, source currency and effective date, while the test expected the human-readable transaction description (the service intentionally uses the transaction ID as the translated record description). The assertion now selects the CHF intra-group transaction disclosure by schedule, CHF currency and 10 January 2026 effective date, while retaining the expected translated amount and CHF rate-source evidence checks. This changes the test selector only, not accounting calculations or tenant controls. Correction commit: 6ddc69709bb772e363a1dbf04fd83730ae5d2526. A new exact-head full pipeline is required; PR #142 remains unmerged until it passes.


### 19 December 2026 — statement snapshot retrieval response parity
The exact-head backend run passed 794/795 tests and exposed a response-contract omission in the inherited full-statement snapshot retrieval endpoint: snapshot creation returned the stored `issueStatus` at the top level, while retrieval returned only the immutable report payload. The retrieval endpoint now returns the same stored issue status alongside the verified snapshot metadata and report. The stored report and hash are unchanged. Full exact-head backend, migration, frontend and browser verification is required before merge.
