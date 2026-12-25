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
- [Scope and limitations](#scope-and-limitations)
- [Documentation](#documentation)

## Overview

ApexERP's operational modules post to a shared double-entry ledger, so finance, payroll, inventory, procurement, manufacturing, projects, grants and public sector budgets feed one set of books. Each company's data is isolated, and related companies can be consolidated into a group.

| Organisation | Typical use |
|---|---|
| **Businesses** | Accounting, receivables, payables, inventory, manufacturing, payroll, CRM, fixed assets and group reporting |
| **NGOs** | Grants and donors, restricted funds, indirect cost recovery, sub-awards, beneficiaries and donor reporting |
| **Public sector** | Fund hierarchy, appropriations, commitments, budget reporting, procurement and asset verification |

## Features

**Status convention:** capability descriptions below are based on the current `main` branch. "Implemented" means code and repository acceptance coverage exist; it does not imply independent statutory certification or live-production acceptance. Provider-dependent integrations and bounded gaps are called out separately.

### Finance and accounting

| Area | Current implementation |
|---|---|
| **General ledger** | Configurable chart of accounts, cost centres and financial dimensions; controlled journal preparation, approval, posting and reversal; trial balance and ledger integrity checks; effective-dated FX rates, revaluation, period close and fiscal-year close workflows. |
| **Receivables** | Customer master, invoices, receipts, ageing and statements; sales-order conversion; source-linked customer returns and AR credit notes with inventory/COGS, VAT and AR-control reconciliation; credit limits/overrides and expected-credit-loss workflows. |
| **Payables** | Supplier invoices, payments and payment runs; PO/GRN/AP three-way matching and discrepancy controls; supplier bank-detail verification; withholding schedules; supplier-return credit notes linked to exact return, GRN, PO and AP invoice lines; VAT/WHT, AP-control, settlement application and reversal controls. PO-linked AP activity requires an explicit, evidenced AP-supplier-to-procurement-vendor crosswalk. |
| **Cash and bank** | Bank accounts, statement import and source validation, matching, reconciliation and independent certification; petty cash and cash forecasting. The forecast includes a trailing posted-ledger baseline and scenario assumptions; it is not an approved budget or a complete statistical cash forecast. |
| **Fixed assets** | Asset register, optional physical tag/barcode/RFID, parent/component relationships, acquisition-journal source linkage, depreciation, revaluation, impairment, component cost allocation, physical verification, disposal and lifecycle/control-account reconciliation. |
| **Accounting schedules** | Accruals, prepayments, IFRS 15 revenue-contract schedules, inventory valuation controls and source-to-ledger reconciliation. |

### Operations and people

| Area | Current implementation |
|---|---|
| **Inventory** | Warehouse-specific balances and transfers; FIFO and weighted-average costing; sales reservations and controlled fulfilment; independent physical counts with variance posting; lot/serial/expiry traceability; FEFO issue selection for expiry-tracked stock; lot quarantine, quarantine history and expiry alerts; stock, movement, layer and valuation reconciliation. Legacy/unallocated movement evidence and exceptional tracked-stock adjustments still require controlled reconciliation. |
| **Supply chain** | Vendor and purchase-order lifecycle, approval, goods receipt, GRNI/PPV, three-way match and procurement lifecycle reconciliation; supplier qualification/performance measures; source-linked partial supplier returns and full-GRN reversals; FIFO layer reversal and AVCO price-variance journals; AP credit-note bridge for invoiced returns. Supplier quality scoring is withheld where accepted/rejected inspection evidence is incomplete. |
| **Manufacturing** | Bills of materials and production work orders; production-warehouse issue/receipt; persisted work-centre routing operations; finite-capacity scheduling and rescheduling; operation start/completion; operation and final inspections; controlled scrap and rework preparation, independent approval and posting; standard-versus-actual production variance records/journals and WIP reconciliation. |
| **CRM and sales** | Auditable lead progression, sales quotations/orders, effective-dated order-to-invoice conversion, inventory reservation and fulfilment, cancellation controls and source-linked customer return/credit-note workflow. |
| **Projects** | Project budgets and tasks with predecessor dependencies; timesheet submission/approval and labour allocation; resource plans with measured actuals reconciled to approved timesheets, stock issues or goods receipts; milestone approval and AR billing; source-linked project-cost journals and reversals; controlled closeout evidence and reconciliation. |
| **HR and payroll** | Employee and department lifecycle, leave, payroll preparation/review/posting, payslips, effective-dated statutory packs, PAYE/NSSA/AIDS Levy calculations and statutory-liability reconciliation. Authority-specific filing layouts and direct transmission remain dependent on current provider acceptance. |

### NGO and public sector

| Area | Current implementation |
|---|---|
| **Grants and donors** | Grant master and restricted-budget controls, GL-account-level budgets, budget-versus-actual and periodised reporting, indirect-cost recovery, sub-award tracking, beneficiary/distribution records and donor financial reporting/closeout. |
| **Public sector finance** | Fund-centre hierarchy, appropriations and budget versions, commitments and append-only commitment-ledger events for creation, realisation, release and reversal; budget execution and variance reporting; cash-source registers/reconciliation and IPSAS 24-related reporting controls. |
| **Procurement** | Procurement-method catalogue and calendars, prequalification, tender/bid evaluation, awards, standstill, vendor portal, contract/procurement lifecycle controls, Section 69 evidence-file register, retention, legal hold and controlled disposal. External PRAZ/e-GP publication is not implied. |

### Reporting and group

- Ledger-derived trial balance, statement of financial position, profit or loss/OCI, changes in equity and cash-flow statements, with notes and reconciliation checks.
- Comparative reporting, dimension drill-down, operational/subledger reconciliation, budget performance, management dashboards and scenario analysis.
- IFRS 18 presentation controls, including operating-expense analysis, management performance measures, main-business-activity assessments and transition/disclosure evidence.
- Effective-dated reporting-framework profiles and policy registers for IFRS, IFRS for SMEs, US GAAP and IPSAS; selected executable accounting treatments, advanced engines and source schedules are implemented and tested.
- Intercompany transaction mirroring, elimination/netting, functional-currency translation and group financial statement packs, including controlled group snapshots.
- Prepared/reviewed/approved/published report-issuance workflow, sealed statement snapshots and PDF/Excel exports.

**Framework boundary:** these engines and profiles cover selected topics and controlled workflows. They are not complete implementations of every recognition, measurement, presentation, tax, transition or disclosure requirement in any framework. The accounting matrix and independent validation remain necessary before statutory reliance.

### Zimbabwe compliance

- Effective-dated payroll statutory calculations and reconciliation for PAYE, NSSA and AIDS Levy.
- VAT and withholding-tax registers/reports and AP/AR tax-component reconciliation.
- Electronic Commerce Operators' Tax and Digital Services Withholding Tax registers, calculations and filing records.
- FDMS fiscal-device signing and submission/retry queue capability. A working local queue or configured signing key does not prove a live ZIMRA connection or successful authority acceptance.

### Governance and administration

- Role/permission controls, segregation-of-duties rules, delegations, approval matrices, materiality and policy registers.
- Control monitoring, exception queues, reconciliations, independent sign-off and evidence attachments.
- Scheduled processing for accrual reversal, prepayment amortisation, revenue recognition, control checks, reconciliation, integration retries and procurement deadlines.
- Tenant/company/branch/member/invitation and subscription-plan administration.
- Separate platform-administration control plane and tenant lifecycle workflows.
- Signed inbound webhooks, integration message queue and controlled retry/dead-letter handling.

## Recent engineering and acceptance updates

The following capabilities are present on `main` as of 25 December 2026. The linked tests are repository acceptance evidence; they are not a statement that every workflow has been independently certified or accepted in production.

- **Inventory:** warehouse transfer and valuation controls; physical counts and traceability; FEFO issue selection; quarantine and expiry monitoring; reservation/fulfilment controls. PostgreSQL coverage includes count posting, lot/serial identity, expiry, quarantine, movement/layer reconciliation and warehouse boundaries. Browser acceptance now exercises the physical-count workflow.
- **Supply chain and AP:** supplier returns are linked to exact GRN lines and source inventory movements; full-GRN reversal and partial returns are supported; FIFO source layers and AVCO price differences are accounted for. Invoiced returns can create and post source-linked AP credit notes with VAT/WHT, AP-control and settlement effects. Credit applications and reversals are covered, including concurrency and source-chain validation.
- **Manufacturing:** persisted work-centre operations, capacity reservations/rescheduling, operation execution and inspection, scrap/rework dispositions, variance posting and WIP reconciliation are implemented. PostgreSQL workflow/execution tests cover these controls; browser acceptance exercises work-centre creation and routing-capacity reservation.
- **Projects:** resource plans, measured actuals, milestone billing, project-cost journals, task dependencies and closeout controls are implemented. Resource actuals are submitted as measured quantities/costs and reconciled to timesheet, inventory-issue or goods-receipt evidence rather than copied from planned values.
- **Fixed assets:** acquisition and disposal journal linkage, component allocations, impairment, physical verification and lifecycle/control-account reconciliation are covered by PostgreSQL tests. Registration now captures normalized asset tags and rejects case-insensitive duplicates within a company.
- **CRM/customer returns:** sales-order reservation, fulfilment, cancellation and invoice conversion are controlled; customer returns use source-linked inventory/COGS reversal and AR credit-note posting.
- **Reporting and group:** financial-statement snapshots, exports, reconciliation-derived status, framework profiles and selected IFRS 18/advanced accounting controls are implemented. Group reporting includes intercompany and currency-translation acceptance.
- **Navigation and permissions:** module workspaces are consolidated under their owning modules; dashboard and navigation destinations are permission-aware. Hiding a link is not an authorization boundary; API authorization remains authoritative.

### Current acceptance boundaries

ApexERP is an actively developed ERP platform. A merged feature or passing CI workflow is not, by itself, evidence of statutory certification, complete module readiness, successful production deployment, or approval to post live financial data. Review [the readiness tracker](docs/READINESS_TRACKER.md), [the reporting/framework audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md) and the relevant module acceptance tests before production use.

- **Inventory:** reconcile legacy/unallocated movement history and any tracked-stock adjustments that lack exact source evidence. Physical counts, lot/serial/expiry, FEFO, quarantine and expiry-alert workflows exist; this does not remove the need for company-specific stocktake and valuation sign-off.
- **Supply chain:** supplier qualification quality measures depend on complete receipt-inspection evidence. Review AVCO return price-variance treatment, supplier crosswalk evidence and exceptional three-way-match discrepancies against each company's approved accounting policy.
- **Manufacturing:** configure and validate real work-centre calendars, capacity, standard costs and quality criteria. Code-level inspection, scrap/rework and variance workflows do not constitute factory process validation or proof that every production scenario is supported.
- **Projects:** closeout is evidence-driven; unresolved timesheets, resource plans, unbilled milestones, missing source cost journals or unreconciled project costs must be resolved before closure.
- **Accounting frameworks:** configured profiles and selected executable treatments are not certification. Framework transition, recognition/measurement, tax, presentation and disclosure coverage requires qualified independent accounting validation.
- **External services:** ZIMRA FDMS, PRAZ/e-GP, banking, payment and mobile-money connections require provider credentials, approvals, contract tests and acceptance. A local workflow, signing capability or queue does not establish a live provider connection.
- **Production operations:** tenant/RLS, backup recovery, monitoring, deployment gates, provider-side auto-deployment controls and customer-specific year-end-close procedures must be verified against the live environment. CI and isolated recovery rehearsals are not substitutes for production evidence.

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

## Scope and limitations

- **Accounting frameworks:** framework profiles, rule engines, source schedules and IFRS 18 controls implement selected treatments and disclosures only. They do not establish complete IFRS, IFRS for SMEs, US GAAP or IPSAS compliance. Obtain qualified independent accounting validation for each entity and reporting period.
- **Tax and statutory content:** seed PAYE bands are illustrative. Use approved, effective-dated jurisdiction packs and verify rates, thresholds, filing layouts and statutory treatment against current authority publications before live use.
- **External services:** ZIMRA FDMS, PRAZ/e-GP, banking, payment, mobile-money, authoritative FX and external identity/document services require provider registration, credentials, adapter readiness and independent acceptance. A local signing, queue or export workflow is not proof of provider connectivity or authority acceptance.
- **Production readiness:** module maturity varies. Review the [readiness tracker](docs/READINESS_TRACKER.md), [reporting/framework completion audit](docs/REPORTING_BI_FRAMEWORK_COMPLETION_AUDIT.md) and [operations guide](docs/OPERATIONS.md). Confirm tenant isolation, deployment controls, backup/recovery, monitoring and customer-specific close procedures against the live environment before production use.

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
