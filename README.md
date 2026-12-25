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

### Finance and accounting

| Area | Capabilities |
|---|---|
| **General ledger** | Chart of accounts, cost centres and segments, journal approval workflow, reversals, FX rates and revaluation, period close and locking, fiscal year close |
| **Receivables** | Customers, invoices, receipts, ageing, statements, credit notes, credit overrides, expected credit loss runs |
| **Payables** | Suppliers, invoices, payments, payment runs, bank detail change verification, three-way matching, withholding schedules |
| **Cash and bank** | Bank accounts, statement import, matching and reconciliation certification, petty cash, cash forecasting |
| **Fixed assets** | Categories, register, depreciation, component relationships, revaluation, impairment, physical verification and source-linked acquisition/disposal controls with lifecycle reconciliation |
| **Accounting schedules** | Accruals, prepayments, revenue contracts and inventory valuation |

### Operations and people

| Area | Capabilities |
|---|---|
| **Inventory** | Warehouse-specific balances and transfers, FIFO and weighted-average costing, sales reservations and controlled fulfilment, movement-to-valuation diagnostics, physical counts and lot/serial/expiry traceability; quarantine, FEFO enforcement and exception alerts remain open |
| **Supply chain** | Vendors, purchase orders, approval, goods receipt, supplier qualification/performance evidence and procurement lifecycle reconciliation; supplier-return/GRN reversal coverage continues to mature |
| **Manufacturing** | Bills of materials, frozen standard costing, production warehouses, work orders, persisted routings, work-centre operations, serialized finite-capacity reservations and rescheduling, operation execution, independent in-process/final inspection, controlled scrap/rework dispositions, standard-versus-actual variance journals and WIP/source-journal reconciliation; repeated inspection rounds and deeper physical rework execution remain bounded acceptance gaps |
| **CRM and sales** | Leads and sales orders that convert into invoices |
| **Projects** | Tasks, predecessor dependencies, timesheet budget controls, labour allocation, budgets, grant/cost-centre attribution and ledger linkage; resource planning, milestone billing and full closeout remain open |
| **HR and payroll** | Employee lifecycle, departments, leave, payroll runs with independent review, payslips, statutory returns and payment evidence |

### NGO and public sector

| Area | Capabilities |
|---|---|
| **Grants and donors** | Budgets, budget against actual, indirect cost recovery, sub-awards, beneficiaries, distributions, donor reports and close-out |
| **Public sector finance** | Fund centres, budget allocations and versions, commitments, variance explanations, budget statements and IPSAS 24 cashbook reconciliation |
| **Procurement** | Method catalogue, procurement calendars, prequalification, tenders, vendor portal, bid opening, evaluation committees, awards, standstill and file retention |

### Reporting and group

- Statement of financial position, profit or loss and other comprehensive income, changes in equity, cash flows and notes, drawn from ledger data.
- Comparative statements, dimension drill-down, budget performance, management dashboards and scenario analysis.
- IFRS 18 classification, operating expense presentation and management performance measures.
- Effective-dated framework profiles and accounting policies for IFRS, IFRS for SMEs, US GAAP and IPSAS.
- Intercompany mirroring and netting, consolidation with currency translation, and group statement packs.
- Sealed report snapshots with prepare, review, approve and publish steps.
- PDF and Excel statement packs.

### Zimbabwe compliance

- PAYE, NSSA and AIDS Levy payroll calculations.
- VAT and withholding tax reporting.
- Electronic Commerce Operators' Tax and Digital Services Withholding Tax registers and filing records.
- ZIMRA FDMS invoice signing with a submission queue and retry.

### Governance and administration

- Segregation of duties rules, delegations, approval matrices, materiality and policy register.
- Control monitoring, exception handling, reconciliation sign-off and evidence attachments.
- Scheduled jobs for accrual reversal, prepayment amortisation, revenue recognition, control checks, nightly reconciliation, integration retries and procurement publication deadlines.
- Organisation management: companies, branches, members, invitations and subscription plans.
- Platform administration: tenants, plans, support access, service levels and lifecycle jobs.
- Signed inbound webhooks and an integration message queue.

## Recent engineering and acceptance updates

The following increments are merged into `main` as of 25 December 2026:

- **Inventory, procurement, manufacturing, fixed assets and projects:** merged engineering now includes warehouse-level balances and transfers, sales-order stock reservations and fulfilment, physical-count and lot/serial/expiry traceability, persisted manufacturing routings and work-centre operations, serialized finite-capacity scheduling, operation-level quality inspection, controlled scrap/rework approval and posting, standard-versus-actual production variance journals, project task dependencies and timesheet budget safeguards, supplier delivery/qualification measures, fixed-asset component relationships, impairment and physical-verification controls. Remaining gaps are tracked below; these capabilities are not a claim that every module is production-certified.
- **CRM and sales:** lead progression is auditable; draft/confirmed sales-order cancellation is reason-coded and coordinated with stock reservations and fulfilment. Fulfilled or invoiced orders must use the controlled return/credit-note path.
- **Customer returns and receivables:** PostgreSQL acceptance covers source-linked returns, inspection, inventory/COGS reversal and AR credit-note posting with invoice-line linkage, VAT reversal, AR control and balance reconciliation. Additional quarantine/rework/scrap, partial-return and concurrency coverage remains outstanding.
- **Fixed-asset source integrity:** PostgreSQL acceptance verifies company-scoped acquisition-journal linkage and acquisition-to-disposal lifecycle evidence, including balanced disposal postings, duplicate-disposal rejection and reconciliation. Fixed-asset registration now also captures normalized physical tags/barcodes/RFID values and enforces company-scoped case-insensitive uniqueness.
- **Navigation:** AP and AR control workspaces are surfaced within their owning modules; Cash & Bank owns bank reconciliation and cash controls; cross-module sub-ledger reconciliation and accounting process workspaces are linked from their owning modules. Compatibility routes and server-side permissions remain in place. Dashboard destinations are permission-aware; hiding a link is not an authorization boundary.

### Current acceptance boundaries

ApexERP is an actively developed ERP platform. A merged feature or passing CI workflow is not, by itself, evidence of statutory certification, complete module readiness, successful production deployment, or approval to post live financial data. Review [the readiness tracker](docs/READINESS_TRACKER.md) for outstanding engineering, tenant-isolation, browser, deployment and operational controls. In particular:

- Inventory physical counts and full lot/serial/expiry traceability; manufacturing routings, finite-capacity scheduling and complete quality/scrap/rework variance accounting; procurement GRN reversal and remaining supplier-return/AP exception coverage; and project resource planning, milestone billing and closeout are not represented as complete.
- Accounting-framework support is not certification. Framework configuration, transition, disclosures and individual accounting treatments require qualified independent accounting validation before statutory reliance.
- External ZIMRA, PRAZ/e-GP, banking and payment integrations require provider-specific credentials, approvals and acceptance. A local workflow or queue does not establish a live provider connection.
- Production tenant/RLS, backup recovery, monitoring, deployment-gate and customer-specific year-end-close controls must be verified against the live environment; CI and isolated recovery rehearsals are not substitutes.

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

Set these as environment variables. `.env.example` lists the variables used by Docker Compose.

| Variable | Purpose |
|---|---|
| `Jwt__Secret` | Token signing key, at least 32 characters. Always required. |
| `ConnectionStrings__Default` | PostgreSQL connection. Always required. |
| `Frontend__Origin` | Allowed web origins, comma-separated. Required outside development. |
| `Security__RowLevelSecurity__Enabled` | Turns on PostgreSQL row-level security. Off by default. |
| `APEX_RLS_CONTEXT_HMAC_KEY` | Signs the database security context. At least 32 bytes. Required with row-level security. |
| `Controls__JournalApproval__AllowSelfApproval` | Allows self-approval of journals. Off by default outside development. |
| `Jobs__Enabled` | Turns scheduled jobs on or off. On by default. |
| `Swagger__Enabled` | Exposes Swagger outside development. |
| `FDMS_DEVICE_KEY_PEM` | Fiscal device private key. Without it, invoices are not fiscalised. |
| `PLATFORM_JWT_PUBLIC_KEY_PEM` | Public key for platform administrator tokens (Docker Compose name). |
| `SMTP_HOST` and related | Email delivery for invitations (Docker Compose names). |
| `NEXT_PUBLIC_API_URL` | API address for the web app. Set before building. |

## Security and multi-tenancy

- Role-based permissions, denied by default.
- 15-minute access tokens and rotating 7-day refresh tokens held in an HttpOnly cookie.
- TOTP two-factor authentication, account lockout and rate limiting.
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

- Apply migrations as a separate step with a schema owner. The API will not migrate automatically outside development.
- Run the API as a non-owner database role when row-level security is on.
- Set real secrets, web origins and `NEXT_PUBLIC_API_URL` before building.
- `docker-compose.prod.yml` needs further environment-specific setup and is not a one-command deployment.

See the [operations guide](docs/OPERATIONS.md) for upgrades, row-level security, backups and recovery.

## Scope and limitations

- **Accounting frameworks:** ApexERP supports financial reporting but is not certified as compliant with any accounting framework or statute. Accounting treatments cover selected topics only. Have a qualified accountant review reports before relying on them.
- **Tax rates:** the PAYE bands in `seed.sql` are illustrative. Confirm all rates against current ZIMRA publications before live use.
- **External services:** ZIMRA, PRAZ/e-GP, bank, payment and mobile money connections need provider registration, credentials and in some cases further development.
- **Readiness:** module maturity varies. Review the [readiness tracker](docs/READINESS_TRACKER.md) before production use.

## Documentation

- [Operations](docs/OPERATIONS.md)
- [Readiness tracker](docs/READINESS_TRACKER.md)
- [Module ownership and navigation](docs/ERP_MODULE_OWNERSHIP_AND_NAVIGATION.md)
- [Tenant isolation and organisation hierarchy](docs/TENANT_ISOLATION_AND_ORG_HIERARCHY.md)
- [Accounting and disclosure matrix](docs/FRAMEWORK_ACCOUNTING_DISCLOSURE_MATRIX.md)
- [Procurement integration blueprint](docs/PROCUREMENT_EXTERNAL_INTEGRATION_BLUEPRINT.md)

## Contributing

Fork the repository, create a feature branch, commit your changes and open a pull request.

## License

Released under the MIT License.

## Author

**Munyaradzi (Bloodshed) Chiondegwa**, Full-Stack Software Developer and Fintech, Governance and Business Systems Specialist.

[Portfolio](https://munyaradzichiondegwa.netlify.app/) | [LinkedIn](https://www.linkedin.com/in/munyaradzi-chiondegwa/) | [GitHub](https://github.com/munyaradzichiondegwa) | [Email](mailto:chiondegwabm@gmail.com)
