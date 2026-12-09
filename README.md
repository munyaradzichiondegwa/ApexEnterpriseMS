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

ApexERP runs real, working business logic across all 16 core ERP modules, not UI mockups. It uses a hybrid **ASP.NET Core 8 Web API + Next.js 15.5.28** architecture backed by **PostgreSQL 16**.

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

To explore the API, run the stack locally (see [Getting Started](#getting-started)) and open Swagger at `http://localhost:8080/swagger`.

---

## Features

### Financial Management and General Ledger
- Chart of accounts, cost centres, and accounting periods
- Shared double-entry posting engine (`GlPostingService`) used by every module. It validates debit/credit balance, enforces open-period rules, auto-numbers entries, maintains running balances, and supports reversal
- Inter-company mirroring: auto-creates a mirror AP invoice in a linked group company, with periodic netting and settlement
- Multi-entity consolidation: aggregates subsidiary trial balances, eliminates inter-company balances, and calculates non-controlling interest

### Accounts Receivable and Payable
- Customer and supplier invoicing with per-line VAT codes
- Receipting and payments with multi-invoice allocation
- Withholding tax calculation on non-compliant suppliers
- AR and AP ageing analysis (current / 30 / 60 / 90+)
- Fund-centre and grant tagging with real-time budget enforcement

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
- Employee and department management
- ZIMRA PAYE from database-stored tax bands, NSSA (3% employee / 3% employer), and AIDS Levy (3% of PAYE)
- Gross-to-net payroll runs with GL posting and payslip retrieval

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
- New screens: Accounting Automation, Payables Controls, Receivables Controls, Reconciliation, Period Close, Audit Workspace, Governance and Approvals, Integrations and Jobs, Account Security, and an executive dashboard on the Dashboard page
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

ApexERP has a ledger-derived foundation for the five primary financial statements and supporting schedules. Reports are computed from posted ledger data rather than static templates. The current implementation is not yet a complete standard-by-standard IFRS/US GAAP/IPSAS reporting engine; see the [Reporting & BI and accounting-framework completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md) for the verified baseline, gaps, framework strategy and acceptance criteria.

1. **Statement of Financial Position** (Balance Sheet)
2. **Statement of Profit or Loss and Other Comprehensive Income**, including a real OCI section (asset revaluation surplus and foreign operation translation reserve)
3. **Statement of Changes in Equity**, reconciling opening balance, profit transfer, OCI movement, dividends, and share capital movements to the Balance Sheet
4. **Statement of Cash Flows** (indirect method), with working-capital movements derived from `GlAccount.CashFlowCategory` tagging rather than hardcoded account codes
5. **Notes to the Financial Statements**: current schedules include accounting policies, PPE movements, inventory, AR/AP ageing, share capital, related parties, optional segment data and manually prepared disclosures. The applicable framework determines which notes are required; segment reporting is not assumed to apply to every entity.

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

The `AuditHardeningPhase1And2` migration adds the exception queue and the unique and check constraints that protect the ledger. It is documented in [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md). **Before applying any migration to a database that already holds data**, review its preconditions and prepare any required data backfill. The tenant-foundation migration deliberately leaves `Companies.TenantId` nullable and does not assign existing companies to tenants.

The current migration/tenant-filter review and its environment-specific preconditions are tracked in [docs/MIGRATION_INTEGRITY_AUDIT.md](docs/MIGRATION_INTEGRITY_AUDIT.md). The pending payroll-currency migration now fails closed if `PayrollRuns` already contains rows, rather than silently defaulting historical payroll to USD. This guard does not reverse or validate a migration already applied in an environment. Before approving any persistent target, run the [read-only payroll currency audit](docs/sql/audit-payroll-currency-readiness.sql), reconcile historical currency from authoritative records, and record environment-specific recovery and approvals; do not infer historical payroll currency from current employee settings. Also review the FX provenance backfill's immutability-trigger handling.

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
- **Sensitive actions have their own keys**, including `gl.accounts.manage`, `gl.journals.create`, `gl.journals.approve`, `gl.journals.post`, `gl.journals.reverse`, `accounting.period.close`, `accounting.period.reopen`, `reports.financial.read`, `ar.invoices.post`, `ap.invoices.post`, `ap.payments.create`, `payroll.runs.post`, `payroll.config.manage`, `fixed-assets.depreciate`, `fixed-assets.dispose`, `fixed-assets.revalue`, `equity.dividends.manage`, `group.structure.manage`, `group.consolidation.read`, `group.netting.execute`, `exceptions.manage`, `workflow.decide`, `admin.users.manage`, `admin.roles.manage` and `admin.company.manage`. `GET /api/v1/admin/permissions` returns the full list.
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


### Persistent-environment release evidence

The payroll currency migration and production release require per-environment read-only database audits, authoritative historical payroll-currency reconciliation, target-specific backup/WAL/PITR restore evidence with measured RPO/RTO, and independent Finance/Payroll, DBA, application, security, and change-authority approvals. Follow the [persistent-environment release evidence gate](docs/release-evidence/persistent-environment-release-gate.md) and complete the [payroll currency audit record](docs/release-evidence/payroll-currency-audit-record.md) separately for every persistent target. CI and local database results do not substitute for staging or production evidence. Do not commit completed sensitive evidence records to this repository.



### Live Neon production audit — 9 December 2026

**Latest production migration-history recheck:** 131 public tables; 7 EF history records versus 59 migration source files on PR #58; 52 migration IDs are absent from history; no history IDs are orphaned from source; RLS is disabled on all 131 public tables. This is schema/history drift, not a safe-to-replay migration queue. No production DDL/DML was performed. See the [detailed read-only migration-history and RLS recheck](docs/release-evidence/neon-render-production-readiness-audit-2026-12-09.md#production-migration-history-and-rls-recheck--9-december-2026).

**Neon recovery configuration recheck:** project metadata reports six hours of history retention, no automatic snapshot schedule, and one manual snapshot. The snapshot was restored to an isolated branch successfully; no production branch swap was performed. Independent-witness recovery evidence and measured production RPO/RTO remain outstanding. See the [recovery configuration evidence](docs/release-evidence/neon-render-production-readiness-audit-2026-12-09.md#neon-managed-recovery-configuration-recheck--9-december-2026).


A read-only audit of the connected Neon production branch found material schema and security gaps: the database has only four recorded EF migrations (latest `20261124084104_ControlsAndAutomation`), four legacy companies without a `TenantId` column, no `CustomerOrganisations` table, no PostgreSQL RLS policies, and no RLS enabled on key business tables. `PayrollRuns` is empty but has no `Currency` column. The live schema already contains many application tables, so the migration-history mismatch must be reconciled before applying migrations. A manual pre-change Neon snapshot was created; automated snapshot scheduling and branch protection are unavailable on the current plan. **Production release remains NO-GO.** See [the live Neon production audit](docs/release-evidence/neon-production-readiness-audit-2026-12-09.md) and [persistent-environment release gate](docs/release-evidence/persistent-environment-release-gate.md).

## Development Status

The core is functionally complete across all 16 modules, and the financial core has been hardened against a source-level audit. See [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md) for details.

The GitHub Actions workflow (`.github/workflows/build.yml`) builds and tests the backend and frontend for pull requests, pushes to `main`, and the procurement governance branch. `scripts/smoke-test.sh` exercises the posting lifecycle and access control end to end.

The authoritative schema is always the committed EF Core migrations. `scripts/export-schema.sh` writes them out as one idempotent SQL script (`backend/database/schema.generated.sql`) for DBAs and audits. The older hand-written `schema.sql` was removed because it drifted.



### Procurement implementation and release status — PR #53

The procurement work was consolidated and **merged into `main` through PR #53** on 8 December 2026 (squash merge `c3b0eba9b71c6be257edc3cc1504bc62c213ef02`). It includes the Section 69 file-governance workflow (confidentiality permissions, authority-referenced retention schedules, legal holds, integrity-checked evidence storage and controlled disposal), procurement method/document catalogue and tender gates, vendor portal and bid controls, structured evaluation-report attestation, committee amendment/recusal controls, and procurement-to-AP settlement safeguards. Merge and CI success do not themselves authorise production deployment.

The production deployment gate is fail-closed. CI self-tests prove that a complete signed fixture is accepted and that missing provider credentials, disabled RLS and manifest tampering are rejected. This proves gate behaviour only; it is not external acceptance or a production deployment test.

**Latest verification:** GitHub Actions runs [#48033623450](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48033623450) (pull request) and [#48033614250](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48033614250) (push) both completed successfully on implementation head `fb4b0c14e1962b5bf382108d2563080a0b115766`. Backend/PostgreSQL tests: **528 passed, 0 failed, 0 skipped**. Frontend typecheck, tests, production build, deterministic `npm ci`, lockfile-integrity check and both npm audits passed. Migration drift, clean install, hardening idempotency, least-privilege RLS runtime boot, backup/restore, signed deployment-gate self-tests and RLS rollback also passed. The accompanying README/readiness reconciliation is documentation-only; it changes no implementation or lockfile files.

**Frontend dependency remediation: completed and verified.** The generated `frontend/package-lock.json` was committed in `d662354b9b26024ea37b70bb0de4fe1b921ce89b`. CI now uses the committed lockfile directly with `npm ci`, verifies that installation leaves it unchanged, and does not mutate dependencies or regenerate the lockfile during verification. The final production and full-tree npm audits both report **zero vulnerabilities**; the resolved dependency tree has no reported problems.

**External acceptance still outstanding:** PRAZ/e-GP, statutory identity/delegation, qualified signatures and revocation, independent performance-security issuer confirmation, third-party DMS, final notification delivery, payment disbursement, authoritative FX, production object-store immutability/version expiry, off-site WAL/PITR and secure-erasure evidence. These require real provider specifications, trust material, credentials and target-environment tests. Internal adapters, manual workarounds and CI fixtures do not close these gates.

The authoritative detailed status is [docs/READINESS_TRACKER.md](docs/READINESS_TRACKER.md), with the integration placement and acceptance plan in [docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md](docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md). The release decision remains **MERGE NOT APPROVED; PRODUCTION DEPLOYMENT BLOCKED**.

The CI workflow supports push, pull-request and manual `workflow_dispatch` runs. Dependency verification is now deterministic: it tests the committed lockfile rather than regenerating or silently repairing it. The final CI runs above verify the exact committed lockfile and current stacked implementation.

---

## Roadmap

Not yet done (details and rationale in [docs/AUDIT_REMEDIATION.md](docs/AUDIT_REMEDIATION.md)):

- Login rate limiting and lockout; production SMS OTP provider integration
- Month-end close checklist, bank-reconciliation exception workflow with approvals, and three-way-match controls in procurement
- Production deployment and monitoring of the external tenant lifecycle worker
- Complete request DTO coverage for remaining endpoints; production RLS and least-privilege runtime-role provisioning are implemented and CI-verified, with target-environment activation/acceptance still required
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
- **Production remains gated correctly:** the actual managed-Neon environment must complete a real backup and isolated restore, provide evidence of its 1–6 hour Free history setting, produce measured RPO/RTO evidence and obtain independent sign-off in the signed production bundle. The managed-host deployment workflow uses Render and Vercel deployment hooks and post-deployment health checks. CI evidence is never substituted for live recovery evidence.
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


### Managed Neon Free database recovery — 8 December 2026

ApexERP's current hosted topology uses Vercel for the frontend, Render for the API and Neon for PostgreSQL. The self-hosted Docker Compose WAL-archiving profile is not the database backup mechanism for this managed Neon deployment.

A no-paid-plan backup path is implemented in `.github/workflows/neon-free-backup.yml`:

- Runs daily at 02:15 UTC and can also be started manually.
- Uses a direct, unpooled Neon connection for `pg_dump`; pooled endpoints are rejected.
- Encrypts the custom-format PostgreSQL archive with AES-256-CBC/PBKDF2 and uploads the encrypted archive plus SHA-256 sidecar as a GitHub Actions artifact for 30 days.
- Downloads, checksum-verifies, decrypts and restores the archive into an isolated PostGIS/PostgreSQL service before the workflow passes.
- CI tests direct-host validation, encryption/decryption, SHA-256 checksum validation and keyed HMAC tamper detection.

Required GitHub Actions secrets are `NEON_DIRECT_DATABASE_URL` and `APEXERP_BACKUP_PASSPHRASE`. The existing database credential may be reused as authorised; no password change or rotation is part of this implementation. Keep the connection URI and passphrase only in GitHub Actions secrets or the deployment secret store, never in repository files, commits, logs or documentation. Set the Neon project history window to the Free-plan maximum available (6 hours); the currently reported 0-hour setting disables Neon instant restore/Time Travel.

This is a Free-plan logical-backup and isolated-restore strategy, **not** self-managed WAL archiving or true PITR. The daily backup interval means the independent-backup recovery point can be up to approximately 24 hours old if the scheduled run succeeds; actual RPO must be measured from a real run. GitHub artifact retention is 30 days and subject to the repository's available artifact-storage quota. Do not represent CI fixtures as production recovery evidence.

The backup job creates a keyed HMAC sidecar and the restore job verifies it before decryption. The recovery workflow emits a machine-readable artifact with the real run URL, artifact digest, backup timestamp, restore timestamps, measured backup-age RPO, restore RTO and restored table count. The managed-Neon gate verifies those measurements and checks backup freshness at deployment; it does not impose self-hosted WAL/PITR settings. PR #53 is now merged. The first live backup attempt [#48093499291](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48093499291) initially failed because the repository secrets were not configured. After configuration, the encrypted backup and artifact upload passed. The isolated restore then exposed a PostgreSQL major-version mismatch: the dump includes the PostgreSQL 17 `transaction_timeout` setting, while the restore service was PostgreSQL 16. A corrective change is being prepared to align the isolated PostGIS restore service to PostgreSQL 17; recovery readiness remains open until a subsequent full backup-and-restore run passes. The separate managed-host workflow still requires a signed independent acceptance bundle, approved RPO/RTO, Neon Free history-window evidence, production Environment reviewer protection, Render/Vercel deploy hooks and health checks. Vercel's current deployment status is rate-limited for 24 hours; do not upgrade to a paid plan. No paid Neon plan or paid backup service is required by this design.


## Neon restore extension compatibility correction — 8 December 2026

The PostgreSQL 17 restore target resolved the earlier PostgreSQL 16 transaction_timeout incompatibility. The next live restore then reached pg_restore and failed because the Neon source database includes the pg_session_jwt extension, which is not shipped in the standard PostGIS container. This extension supplies JWT session functions used by PostgreSQL RLS and must not be silently omitted or replaced with permissive stubs.

The corrective workflow change uses the Debian-based PostgreSQL 17/PostGIS 3.5 image and installs the upstream-compatible pg_session_jwt 0.5.0 PostgreSQL 17 package from the signed Pigsty APT repository before restoring. The extension is portable to PostgreSQL deployments; the restore must still prove that the actual dump restores its extension objects and tenant policies. The extension install step and a new live run remain unverified until CI and the main-only Neon workflow complete.

Live evidence: [Neon workflow run #48111585978](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48111585978). Encrypted backup, checksum/HMAC sidecars and artifact upload passed. Restore failed at CREATE EXTENSION pg_session_jwt; no recovery-evidence artifact was emitted. Production recovery acceptance remains open.


## Payroll migration integrity — PR #58 verification, 9 December 2026

The payroll-currency migration now fails closed before adding a USD-defaulted column when `PayrollRuns` already contains rows. A disposable-PostgreSQL regression test verifies the explicit exception and transactional rollback. The corrected GitHub Actions run [#48274349403](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48274349403) passed all three jobs on commit `ed95a58759d1c109f41a2fe4943a6c62f96806a5`: backend/PostgreSQL **535 passed, 0 failed, 0 skipped**; frontend checks/build/dependency audits; migration drift and clean install; RLS/runtime-role boot; and CI backup/PITR/restore checks.

This does not establish persistent-environment payroll currency or production recovery readiness. Before applying migrations or merging PR #58, audit each persistent target using [`docs/sql/audit-payroll-currency-readiness.sql`](docs/sql/audit-payroll-currency-readiness.sql), reconcile historical currency from authoritative records, and record environment-specific recovery evidence and approvals in the restricted release evidence store. Do not infer historical currency from current employee settings. No persistent database was changed by this PR.

For the operational evidence pack, use the [historical payroll currency reconciliation template](docs/release-evidence/historical-payroll-currency-reconciliation-template.csv) and [persistent-target recovery drill record](docs/release-evidence/persistent-target-recovery-drill-record.md). Completed records belong in the restricted evidence store, not this repository.

## Latest PR #58 verification — 9 December 2026

The current PR head `ab569849129a8b81ba3dd947d561df8658cb11b2` passed GitHub Actions run [#48277148920](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48277148920): all three jobs succeeded; backend/PostgreSQL **535 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build and dependency audits passed; migration drift, full clean install, payroll audit, hardening/RLS, least-privilege runtime-role boot, CI physical backup/PITR replay and restore checks passed. The CI physical restore measured RPO 5 seconds and RTO 1 second in its disposable fixture only. No vulnerable NuGet packages were reported across the five .NET projects.

These results are not persistent-target evidence. The run did not audit staging/production payroll rows, reconcile historical payroll currencies to source records, restore a persistent target, or obtain independent business approvals. PR #58 remains draft pending the per-environment evidence gate and review.

## Documentation-refresh CI confirmation — 9 December 2026

After the CI evidence update, workflow [#48278003068](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48278003068) passed all three jobs on PR head `752e2033c0d88fa986f04eb8cc19c973f10bcd71`. Backend/PostgreSQL tests: **535 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build and dependency audits passed; migration drift, clean install, payroll audit, hardening/RLS and least-privilege runtime-role checks passed. CI physical PITR fixture measured RPO 4 seconds and RTO 4 seconds; logical restore covered 162 tables with a 1-second fixture restore. All recovery figures are disposable CI measurements only, not production evidence. No vulnerable NuGet packages were reported.


### Render production inspection — 9 December 2026

Render reports the ApexERP Docker service as live on `main`, but its application logs show recurring PostgreSQL `42P01` failures because `CustomerOrganisations` is absent from the production schema. The authentication flow requires an active company tenant assignment and tenant record before issuing a login token. Existing credentials can be preserved; the approved remediation is to add customer-organisation records and company tenant assignments without changing user IDs, email addresses, password hashes, MFA, or roles. The four company-to-tenant relationships still require owner confirmation. See [the Neon and Render production audit](docs/release-evidence/neon-render-production-readiness-audit-2026-12-09.md).


## Legacy customer tenant assignment — 9 December 2026

The four existing production companies have now been explicitly confirmed as four separate customer organisations: NevTech Technology, RMZ, Smith Holdings, and Starnet. The migration assigns one active tenant to each company by immutable company ID. The existing self-referencing NevTech parent-company value is not treated as shared-tenant evidence. Company names, parent links, user records, roles, password hashes, MFA state, lockout state, and refresh-token history are not rewritten by the tenant assignment.

The tenant foundation migration is fail-closed for legacy data: it provisions the four approved tenants only when all four known legacy companies are present; a partial set or any pre-existing tenant assignment aborts the migration transaction. A clean database with none of these legacy company IDs is unaffected. The PostgreSQL integration suite now rehearses the migration from the immediately preceding migration and asserts four distinct active tenants and unchanged company identity metadata. The controlled mapping and rehearsal evidence are recorded in [legacy-tenant-assignment-2026-12-09.md](docs/release-evidence/legacy-tenant-assignment-2026-12-09.md).

The migration has been rehearsed on an isolated Neon branch cloned from production. The rehearsal verified the foreign-key relationships, four distinct tenant IDs, and exact matching account-state fingerprints before and after; no password, login ID, role, MFA, lockout, or password-change data changed. This rehearsal is not a production migration or a login acceptance test. Production remains unchanged pending CI and the approved release sequence.


## Production tenant provisioning — 9 December 2026

The approved schema and provisioning migrations have now been applied to the Neon production branch after successful isolated-branch rehearsal and CI verification. The three applied migrations are:

- `20261126165020_AddCustomerOrganisationTenantFoundation` — nullable `Companies.TenantId`, `CustomerOrganisations`, FK and indexes.
- `20261127120000_AddEnterprisePlatformFoundation` — enterprise tenant, membership, subscription, onboarding, branch, jurisdiction, and operational schema plus standard platform reference data.
- `20261127130000_BackfillApprovedLegacyTenantProvisioning` — explicit one-company/one-tenant mapping for the four owner-confirmed legacy companies, default primary-company memberships, standard 30-day TRIAL entitlements, and onboarding records.

Production verification on 9 December 2026 confirmed four companies, four active customer organisations, four active memberships, four active trial subscriptions, four onboarding records, and one active TRIAL plan. Each tenant has five seats and one company under the existing standard trial policy. All four company-to-tenant foreign keys resolve. The exact aggregate account-state fingerprint (covering user IDs, login identifiers, password-hash fingerprints, company/role assignments, active state, MFA enabled state, failed-login counters, lockout timestamps, and password-change timestamps) matched the pre-migration production fingerprint. No passwords, login IDs, roles, MFA settings, lockout values, or refresh-token records were changed.

Production RLS remains disabled and was not changed by these migrations. The remaining migration backlog is not applied; production schema/history drift must be reconciled before applying later migrations. The existing manual snapshot was restored successfully to an isolated Neon branch before this change, but that does not establish continuous WAL/PITR or measured production RPO/RTO.

### CI evidence

Workflow [#48296127699](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48296127699) passed all three jobs. Backend/PostgreSQL integration tests: **538 passed, 0 failed, 0 skipped**. Frontend type-check, tests, and build passed. Migration drift, clean install, payroll audit, hardening, least-privilege runtime-role boot, backup/PITR fixture, restore round-trip, and release-script checks passed. CI is disposable-environment evidence, not proof of production restore objectives or live end-user sign-in.

### Render health check plan

A Render Blueprint file now declares the existing `ApexEnterpriseMS` service's health-check path as `/health/ready`, which is already implemented by the API and returns database readiness. Render planning identified one update to the existing service's health-check path and no new services or environment-variable changes. The plan is awaiting explicit approval; it has not been applied. The existing service continues to deploy from `main`, and this PR remains draft.


## Render health-check approval and post-deploy verification — 9 December 2026

The Render Blueprint sync was approved and applied to the existing `ApexEnterpriseMS` service. The health-check path is now `/health/ready`; the service remains on the existing `main` deployment branch and existing environment configuration. Render deployment `dep-dcck7qtbedkc73egqc20` completed with status `live` at 12:05:34Z on 9 December 2026. Startup logs show the API started successfully. Readiness initially returned transient 503 responses while database readiness was being established, then returned repeated 200 responses. The service's post-deploy log query showed no subsequent `CustomerOrganisations` missing-relation errors, no `ScheduledJobRunner` errors, and no application error-level events in the inspected window. This is runtime health evidence, not a completed authenticated end-user login test.

Two non-blocking runtime warnings were observed: The default ASP.NET Core Data Protection key ring is ephemeral on Render Free; the PR #58 source audit found no active application consumer requiring durable keys. The deployed `main` commit also emits EF Core's required-navigation/global-filter warning for `JournalEntry` / `JournalLine`; PR #58 contains the matching fail-closed `JournalLine` filter, which is not deployed until the branch is merged and deployed. The framework warning may remain, but durable key storage is not an identified dependency for the audited feature set. No secrets or environment-variable values were read or changed.


## Production invoice-schema compatibility repair

Post-deploy Render log inspection exposed a second schema mismatch: the deployed application queried `ApInvoices.VatInputAccountId` and `WhtPayableAccountId`, and `ArInvoices.VatOutputAccountId`, which were absent from the production schema. The corresponding additive migration is `20261128120000_PersistArApTaxPostingAccounts`; it adds these three nullable UUID columns and does not backfill or rewrite invoice data. The exact three-column change was rehearsed on a temporary Neon branch created from production, verified there, then applied to the production branch. Postflight confirms all three columns exist and remain nullable. This was deliberately applied as an additive compatibility hotfix without inserting an out-of-order EF migration-history row: the production EF history still requires reconciliation before the later migration backlog can be applied in sequence.

The preflight rehearsal confirmed `ApInvoices` and `ArInvoices` exist and both currently contain zero rows. The hotfix did not change invoice rows. Render logs show the last observed `VatInputAccountId` missing-column exception at 12:07:02Z, before the patch; later readiness probes continued returning HTTP 200. No later matching missing-column event was returned by the post-patch log query. Earlier application errors in that window were attributable to this missing-column exception. Do not interpret the readiness endpoint alone as proof of every business workflow or authenticated user login.

### Remaining runtime hardening

- **Data Protection (Free-tier audit, 9 December 2026):** PR #58 source audit found no application registrations or references for `IDataProtector`, `IDataProtectionProvider`, `AddDataProtection`, cookie-authentication middleware, session, antiforgery, or TempData. `AuthController` manages the refresh-token cookie directly (HttpOnly, Secure outside Development, SameSite Strict by default) and requires `X-Requested-With: apexerp` for refresh/logout; this does not use ASP.NET Core Data Protection. MFA seed protection uses the separate AES-256-GCM `SecretProtector`. The default framework key ring remains ephemeral on Render Free, but no active application consumer requiring durable keys was identified. Re-audit before introducing any Data Protection consumer. Do not add paid infrastructure, persist unencrypted keys, reuse the JWT signing secret as a Data Protection key, or disable security protections.
- The deployed `main` build still logs EF Core's required-navigation/global-filter warning for `JournalEntry` and `JournalLine`. PR #58 contains the matching fail-closed `JournalLine` filter; it has not reached the deployed service because the PR is still draft and Render remains on `main`.
- Superseded by CI run [#48301342960](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48301342960), which passed all three jobs on the current PR head.

## Render Free-tier Data Protection strategy

ApexERP remains on Render Free; the Blueprint has no persistent disk. The PR #58 source audit found no application-level Data Protection consumer (`IDataProtector`, `IDataProtectionProvider`, `AddDataProtection`, cookie-authentication middleware, session, antiforgery or TempData). The refresh-token cookie is managed directly by `AuthController`, and MFA seed encryption uses the separate AES-256-GCM `SecretProtector`. The framework key ring remains ephemeral and its warning may appear, but durable key storage is not an identified dependency for the audited feature set. Re-audit before adding any Data Protection consumer. Do not disable security protections or persist unencrypted keys.


## Production migration, tenant-isolation and recovery evidence — 9 December 2026

Current release status: **NO-GO**. The four legacy companies have four distinct tenant assignments. The expanded RLS hardening script now covers all 131 public tables and passed an isolated Neon branch rehearsal with a non-owner, NOBYPASSRLS test role; production RLS is not enabled because the production runtime role is not provisioned and migration/schema reconciliation remains incomplete.

- [Production migration and recovery audit](docs/release-evidence/neon-render-production-readiness-audit-2026-12-09.md)
- [Tenant-isolation rehearsal](docs/release-evidence/tenant-isolation-rehearsal-2026-12-09.md)
- [Persistent-environment release gate](docs/release-evidence/persistent-environment-release-gate.md)
- [Migration integrity audit](docs/MIGRATION_INTEGRITY_AUDIT.md)

The production database has 7 recorded EF migrations against 59 source migration files; 52 source IDs are absent from history. A targeted comparison found 73 missing expected table/column objects in the first 30 pending migrations. This is not a complete schema reconciliation. A manual snapshot restore to an isolated branch succeeded, but production WAL/PITR continuity and measured RPO/RTO remain unproven. Do not replay pending migrations, enable production RLS, or release until the remaining gates are satisfied.


## Production runtime-schema compatibility repair — 9 December 2026, 13:53Z

Render application logs identified two additional live schema errors: SQLSTATE 42P01 for missing `ProcurementLifecycleEvents`, and SQLSTATE 42703 for missing `Companies.ZimbabweTaxpayerTin`. Both exact source migrations were inspected and rehearsed on a fresh Neon branch cloned from production before production application:

- `20261128320000_AddZimbabweTaxpayerTin`: added nullable `Companies.ZimbabweTaxpayerTin text`; no company data was rewritten.
- `20261202170000_ProcurementLifecycleEvents`: created the append-only lifecycle event table with the TenderNotices FK, sequence/identity checks, two unique indexes, lookup index, and UPDATE/DELETE rejection trigger/function.

The two exact migration IDs and ProductVersion 8.0.10 were recorded in `__EFMigrationsHistory` only after the corresponding complete DDL succeeded in the production clone and then production. Production postflight confirmed the nullable TIN column, event table, four indexes including the primary key, and one append-only trigger. The table was new and empty; existing company and tender data were not rewritten.

After the production DDL, Render log searches from 13:53Z onward returned no recurrence of either missing-object signature and no application error-level events in the inspected interval. This is targeted log evidence, not full authenticated user/workflow acceptance. No Render deployment, environment variable, application-user password, or existing secret was changed.

These two compatibility repairs do **not** complete the 52-source-migration reconciliation. The production EF history remains incomplete, the payroll currency migration remains pending, the GL monetary-account classification still requires Finance review, and the full operation-level schema comparison remains outstanding. Do not treat the two targeted migration-history rows as a general permission to insert more history rows or replay the remaining migration chain.


## Migration-ID inventory correction — 9 December 2026

A source-file count is not the same as an EF migration-ID count. The 59 migration source files contain **60 distinct EF `[Migration]` IDs** because `20261128320000_AddZimbabweTaxpayerTin.cs` contains two migration classes, including `20261128330000_AddZimbabweDswtFilingWorkflow`. The production history now contains **9** IDs: the original seven plus the two exact compatibility migrations applied in this run. Therefore **51 source migration IDs remain unrecorded**. Earlier references to 52 pending IDs were based on file count and are superseded by this corrected class-level inventory.

The 73 missing expected table/column objects remain the result of a targeted probe of the first 30 pending migration files, not an exhaustive comparison of all 51 pending migration IDs, constraints, indexes, raw SQL and data transformations. The full schema/history reconciliation remains open.


## Recovery acceptance recheck — 9 December 2026

The existing manual snapshot `ApexERP pre-release audit checkpoint 2026-12-09` was restored to the isolated branch `apexerp-snapshot-restore-drill-20261209`. Read-only checks on that restored branch confirmed four Companies, four distinct tenant assignments, four CustomerOrganisations rows, and five EF history rows. This is useful snapshot-to-branch recovery evidence for that earlier checkpoint; it is not the current post-repair production state (production now has nine EF history rows and two later compatibility repairs).

A new post-repair snapshot was requested after the two targeted production repairs, but Neon rejected it with `snapshots limit exceeded`. The existing snapshot was preserved; it was not deleted or replaced. The current plan therefore prevents a fresh current-state snapshot checkpoint in this run.

**Recovery acceptance remains NOT ACCEPTED.** The earlier snapshot restore does not prove current-state recovery, continuous WAL/PITR continuity, target RPO/RTO, application-level recovery, independent witness, or alert delivery. The project still has six-hour history retention and no automatic snapshot schedule. Do not use the CI fixture's RPO/RTO as production measurements. A supported backup/snapshot capacity and independently witnessed current-target recovery drill are still required.


## Dashboard reporting schema compatibility repair — 9 December 2026

Render application logs showed PostgreSQL SQLSTATE 42703 for `GlAccounts.IsMonetary` while the dashboard's balance-sheet and income-statement requests loaded GL account entities. The production database contained one GL account; its account currency was USD and its owning company's functional currency was also USD. It had a zero current balance, and the company had no journal lines. The source migration `20261127190000_AddMonetaryAccountClassification` defines this property as a non-null boolean with default `false`, which correctly leaves this existing same-functional-currency account outside the foreign-currency IAS 21 revaluation classification.

The exact additive migration operation was applied to Neon production in a transaction: add `GlAccounts.IsMonetary boolean NOT NULL DEFAULT false`, then record the actual migration ID with EF product version `8.0.10`. Postflight confirms the column is present, non-null, defaults to false, and the exact migration ID is recorded. No GL account, journal, company, tenant, user, password, token, or other business data was updated. This is a targeted compatibility repair, not completion of the outstanding production migration backlog.

The dashboard endpoint response has not yet been independently verified using an authenticated browser session. The earlier Render log entries for `GlAccounts.IsMonetary` pre-date the postflight check and are not evidence of a post-repair failure. Recheck the balance-sheet and income-statement endpoints after a fresh authenticated dashboard load. Separate missing-column errors for `FundCentreId` and `TaxCodeId` remain under investigation and must not be represented as fixed by this repair.


## Production module API compatibility and transient-failure remediation — 9 December 2026

### Production schema compatibility patch

The live Render application logs showed PostgreSQL SQLSTATE 42703 failures while the affected module pages loaded their initial data. The affected source-model properties were missing from the production schema. Before applying the repair, a read-only production preflight confirmed zero rows in `PayrollRuns`, `Vendors`, `ArInvoices`, `ArInvoiceLines`, `ApInvoiceLines`, `Departments`, `JournalLines`, and `PurchaseOrders`. The additive DDL was first rehearsed on a temporary Neon branch cloned from production. Post-rehearsal checks confirmed the column defaults/nullability, foreign keys and indexes, and the Purchase Order currency guard.

The rehearsed additive schema patch was then applied to Neon production. It adds:

- `JournalLines.TaxCodeId` (nullable UUID).
- `ArInvoices.FundCentreId` (nullable UUID, index and restrictive FK to `FundCentres`).
- `ArInvoiceLines.CostCentreId` and `ApInvoiceLines.CostCentreId` (nullable UUIDs, indexes and restrictive FKs to `CostCentres`).
- `TaxCodes.EffectiveTo` (nullable timestamp).
- Vendor eligibility fields: `IsBlacklisted NOT NULL DEFAULT false`, `BlacklistedReason`, `TaxClearanceValidTo`, and `RegistrationValidTo`.
- `Departments.IsActive NOT NULL DEFAULT true`.
- `PayrollRuns.Currency NOT NULL DEFAULT 'USD'`; the preflight confirmed there were no existing payroll runs to classify.
- `PurchaseOrders.Currency varchar(3) NULL`, preserving the rule that historical purchase-order denomination must not be inferred from current vendor master data. The matching database trigger validates uppercase three-letter currency codes and prevents changing a currency once recorded.

The Purchase Order currency column is intentionally nullable and has no default. No existing purchase-order records existed at the time of the preflight. No financial, payroll, vendor, invoice, journal, department, tenant, company, user, password, token, or credential data was rewritten. These were targeted additive compatibility repairs only. **No EF migration-history rows were inserted for this batch**, because the production migration backlog remains out of sequence and must be reconciled operation-by-operation before migration history can safely be advanced. The manual DDL must be reconciled with its source migrations before a future automated migration run; production automatic migrations remain prohibited.

### API reliability changes in this PR

- The API now emits a structured warning for each rate-limit rejection and, when the limiter provides it, returns the exact `Retry-After` response header. This identifies whether the Grants/Exceptions 429s are caused by the API limiter without exposing user data or weakening the configured 1,200-request authenticated-user limit.
- The browser API client retries only idempotent GET requests after 429/503 responses. It honours `Retry-After` for 429, uses bounded backoff for transient 503 warm-up failures, and never automatically replays POST/PUT mutations.
- The executive dashboard now displays the actual API error instead of conflating a 403 permission denial with a 500/database failure.

### Availability limitation and verification status

Neon reports the production compute endpoint's scale-to-zero timeout as 0 seconds. An attempt to change the timeout to 300 seconds was rejected by the current account with HTTP 412 (suspend-interval modification is not permitted); no compute setting, plan, or billing configuration was changed. The bounded GET retry mitigates cold-start 503s, but the account restriction means the first request after suspension can still encounter a transient delay. Continuous warm availability requires a Neon account/plan setting that permits a non-zero suspend interval.

The live schema patch is applied and its catalog objects were verified on the rehearsal branch. Authenticated end-to-end module-page verification and the new PR code's CI results are still pending. Do not claim the 429 root cause is proven until the new rate-limit rejection log is observed after the updated API is deployed. PR #58 remains draft. Production RLS, complete migration-history/schema reconciliation, and target-specific recovery acceptance remain release blockers; this patch does not waive those gates.
