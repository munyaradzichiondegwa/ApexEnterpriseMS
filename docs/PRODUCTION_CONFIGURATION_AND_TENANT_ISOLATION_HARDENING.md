# Production configuration, migration integrity and tenant-isolation hardening

**Branch:** `fix/production-config-and-tenant-isolation-20261210`  
**Scope:** source-code safeguards and automated regression coverage.  
**Production mutation:** none performed by this change set.

## 1. Database connection-string safety

The API now normalises standard `postgres://` and `postgresql://` URIs into Npgsql keyword/value strings before the value reaches `NpgsqlConnectionStringBuilder`. Npgsql does not accept a PostgreSQL URI as its connection-string format; passing one directly can raise a parser exception while constructing the data source.

The normalizer:
- decodes percent-encoded username, password and database path components;
- maps supported URI options such as `sslmode`, `channel_binding`, `application_name` and `connect_timeout`;
- requires TLS for production URI connections (defaulting to `Require` if no mode is supplied and rejecting downgrade modes);
- rejects unsupported or duplicate URI options with a sanitized error; and
- never includes the original URI or credential in its exception messages.

Regression tests verify that the existing password survives normalization, that production TLS is enforced, and that malformed/unsupported URI values are not echoed. Existing Npgsql keyword/value strings continue to work.

**Operational boundary:** this source change does not change Render environment variables, the database credential, or any password. It allows the current URI-form secret to be consumed without asking the operator to disclose or replace it. Do not paste a live connection string into tickets, logs or this repository.

## 2. Approved legacy tenant provisioning migration parity

The repository now includes migration `20261127130000_BackfillApprovedLegacyTenantProvisioning`, restoring the source migration corresponding to the approved four-company tenant assignment already recorded in the 9 December 2026 release evidence.

The platform owner confirmed that the four existing legal companies are four separate customer organisations:

| Legal company | Customer organisation |
|---|---|
| NevTech Technology | NevTech Technology |
| RMZ | RMZ |
| Smith Holdings | Smith Holdings |
| Starnet | Starnet |

The migration is intentionally narrow and fail-closed:
- It accepts a clean installation where none of the four legacy company IDs exists.
- It rejects a partial set or a company that already has a tenant assignment.
- It assigns each approved company to its own tenant; it does not infer tenant identity from `ParentCompanyId`, email domains or company names.
- It provisions the standard trial subscription and onboarding state needed by the platform.
- It is intentionally irreversible through EF `Down`; a separately reviewed restore/recovery plan is required for reversal.

The integration suite verifies the four distinct assignments, subscription/onboarding records, preservation of the NevTech parent-company link, preservation of the Smith Holdings stored company name, and preservation of existing password hashes. A partial legacy company set must fail without leaving partial tenant rows or assignments. A login regression verifies the tenant/company claims while retaining the original password hash.

The evidence record is [legacy-tenant-assignment-2026-12-09.md](release-evidence/legacy-tenant-assignment-2026-12-09.md).

## 3. EF and PostgreSQL child-row isolation

`JournalLine` has no direct `CompanyId`; it belongs to a required `JournalEntry`. The EF model now filters lines through their owning journal entry, protecting direct `JournalLines` queries as well as navigation loading.

The RLS hardening script also adds parent-inherited policies for 19 child tables without a direct company key. A child row is visible or writable only when its referenced parent row is visible under the parent's own company/tenant policy. The list includes journal lines, invoice lines, payment allocations, payroll lines, goods-receipt lines, purchase-order lines, workflow approvals and other dependent records.

The three platform reference catalogues (`DeploymentProfiles`, `JurisdictionProfiles`, and `SubscriptionPlans`) receive SELECT-only RLS policies. The EF migration-history table is enabled and forced under RLS with no application-role policy, keeping it inaccessible to the runtime role.

The PostgreSQL regression seeds journal headers and lines in separate tenants and verifies direct table reads under a non-owner, `NOBYPASSRLS` role. Missing context and another tenant's context must return no journal rows.

## 4. Migration safety

Two migration hazards are addressed:

- `20261127220000_AddPayrollRunCurrency` now checks whether `PayrollRuns` already contains rows before adding a non-null USD-defaulted currency column. A populated table causes a clear exception, preventing historical payroll from being silently labelled USD. The PostgreSQL test proves the failed migration leaves no Currency column behind.
- `20261128220000_AddIpsas24CashFxProvenance` disables only the specifically named immutability trigger required for the one-time provenance backfill. Trigger disable, update and re-enable are contained in one atomic PostgreSQL `DO` statement. An error rolls back the statement rather than leaving all user triggers disabled.

## 5. Release boundary

This branch does not:
- modify Neon or Render production schemas or data;
- change any existing user password, application credential or secret;
- enable RLS in production;
- reconcile the remaining production migration-history/schema drift;
- change the Render connection string;
- claim that a successful disposable CI backup/PITR fixture is production recovery acceptance.

Production RLS activation remains gated on complete schema/history reconciliation, a dedicated runtime role without `BYPASSRLS`, positive and negative tests with that exact role, and target-specific recovery evidence. The source normalizer consumes the existing PostgreSQL URI without rotating or replacing the password. The Render service's key-only environment audit also found a misspelled `ASPNETCORE_ENVIRONMEN` key and no correctly spelled `ASPNETCORE_ENVIRONMENT` key; correct that setting through the approved Render configuration process when the application deployment is ready.

## 6. Verification

This branch must pass the complete GitHub Actions matrix on its own head:
- backend build and unit/PostgreSQL integration tests;
- frontend typecheck, tests, production build and dependency audits;
- EF model/migration drift, clean database migration chain, RLS hardening idempotency, least-privilege runtime-role boot, backup/restore and CI PITR checks.

Passing CI is evidence for the source and disposable test fixtures only. It is not approval to apply outstanding migrations or enable production RLS.
