# Neon and Render production readiness audit — 9 December 2026

**Environment:** ApexERP Neon production branch `production`, database `neondb`; Render workspace `My Workspace`, service `ApexEnterpriseMS`.
**Method:** read-only Neon catalog/aggregate/migration queries; manual pre-change snapshot; read-only Render service, deployment, environment-variable-name, event and application-log inspection.
**Decision:** **NO-GO — do not apply migrations, enable RLS, merge PR #58 for release, or deploy tenant changes yet.**

## Neon evidence — initial pre-remediation baseline (historical; superseded by the post-change evidence below)

- PostgreSQL 18.7.
- EF migration history contains 4 records; latest `20261124084104_ControlsAndAutomation`.
- Current repository branch contains more than 50 migration files beyond that recorded history. The live schema already contains many module tables, so treat this as schema/history drift, not a clean database awaiting a migration replay.
- `Companies` contains 4 active rows; `TenantId` is absent.
- `CustomerOrganisations` does not exist.
- `PayrollRuns` contains 0 rows and has no `Currency` column.
- `JournalEntries` and `JournalLines` each contain 0 rows.
- RLS is disabled on `Companies`, `Employees`, `JournalEntries`, `JournalLines`, and `PayrollRuns`; no public-schema RLS policies returned.
- Existing journal guard triggers/functions are present.
- Manual pre-change snapshot created: `ApexERP pre-release audit checkpoint 2026-12-09`.
- Neon rejected protected-branch configuration and automatic snapshot scheduling on the current plan. The manual snapshot is not proof of a restore, WAL/PITR, or measured RPO/RTO.

## Existing company and login inventory

The four active company records each have one active Administrator user. Company names and identifiers are retained in the owner's operational view and intentionally omitted from this public repository document. One company has a self-referencing `ParentCompanyId`; the other three have no recorded parent. That metadata does not prove whether the four companies are four separate customers or legal entities within one customer organisation.

The login code in `AuthService.LoginAsync` looks up the existing user by normalized email and verifies the stored password hash. Token issuance then requires the user's company to resolve to an active `CustomerOrganisations` record through `Companies.TenantId`. Thus existing email/password credentials can be retained; the missing prerequisite is the company-to-tenant relationship and tenant record. Preserve existing user IDs, emails, password hashes, CompanyId, RoleId, MFA settings, lockout state and refresh-token history. Do not recreate users or reset credentials.

## Render evidence — initial pre-remediation baseline (historical; superseded by the post-deploy evidence below)

- Service `ApexEnterpriseMS` is a Docker web service from `munyaradzichiondegwa/ApexEnterpriseMS`, root `backend`, branch `main`, auto-deploy on commit, Oregon region, Free plan, one instance.
- Render service URL: `https://apexenterprisems.onrender.com`; no custom health-check path configured.
- Latest deploy is live on commit `c3b0eba9b71c6be257edc3cc1504bc62c213ef02` (merged PR #53); build/deploy event succeeded 8 December 2026.
- Application logs repeatedly show PostgreSQL SQLSTATE `42P01`, relation `CustomerOrganisations` does not exist, from `ApexERP.API.Jobs.ScheduledJobRunner` line 35. The scheduled-job tick fails repeatedly even though Render reports the service as live.
- Environment-variable names were inspected only; values and secrets were not read or changed.
- No Render configuration, environment variables, credentials, deployment, or service state was changed.

## Vercel connector status

Vercel plugin discovery reports the connector available but not installed/connected in this session. No Vercel deployment inspection or change was performed.

## CI evidence

GitHub Actions [#48279808154](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48279808154) passed all three jobs on commit `c420d0ed993c7c63abc718792a520934eb684023`; backend/PostgreSQL tests: 535 passed, 0 failed, 0 skipped. Frontend checks/build and migration clean-install/hardening checks passed. These are disposable CI results, not proof of production migration, RLS or recovery state.

## Current closure sequence

1. Reconcile the 59 source migrations against the live 131-table production catalog and seven recorded EF history rows. Rehearse the exact safe repair on an isolated clone; do not replay the 52 history-absent migrations blindly or synthesize history rows.
2. Complete a target-specific Neon recovery exercise with independent witness, measured RPO/RTO, restore validation and monitoring/alert evidence. Current project metadata reports a 21,600-second (six-hour) history-retention window, one manual snapshot, and no automatic snapshot schedule. The snapshot was restored successfully to an isolated branch, but this does not establish measured production RPO/RTO.
3. Keep RLS disabled until every tenant-scoped table has verified policy coverage and tenant backfill, and the non-owner runtime role passes positive/negative cross-tenant tests. The latest read-only catalog query found RLS disabled on all 131 public tables.
4. Complete a safe authenticated end-user login/refresh workflow test without changing existing credentials. The readiness endpoint is not a substitute.
5. Inspect Vercel deployment state when the connector is available; it is not part of the Neon/Render checks completed here.
6. Keep PR #58 draft and production release NO-GO until migration reconciliation, target recovery evidence, security validation and independent approvals are complete.

## Change control

The initial baseline audit itself made no production schema, business-data, credential or secret changes; it created only the named manual snapshot. Subsequent explicitly approved operations provisioned the four customer-organisation mappings and applied the three-column AP/AR compatibility hotfix. Those operations are documented in the later sections below. No existing password, login identifier, role, MFA, lockout or refresh-token record was changed.


## Render health-check approval and post-deploy verification — 9 December 2026

The Render Blueprint sync was approved and applied to the existing `ApexEnterpriseMS` service. The health-check path is now `/health/ready`; the service remains on the existing `main` deployment branch and existing environment configuration. Render deployment `dep-dcck7qtbedkc73egqc20` completed with status `live` at 12:05:34Z on 9 December 2026. Startup logs show the API started successfully. Readiness initially returned transient 503 responses while database readiness was being established, then returned repeated 200 responses. The service's post-deploy log query showed no subsequent `CustomerOrganisations` missing-relation errors, no `ScheduledJobRunner` errors, and no application error-level events in the inspected window. This is runtime health evidence, not a completed authenticated end-user login test.

Two non-blocking runtime warnings were observed: The default ASP.NET Core Data Protection key ring is ephemeral on Render Free; however, the PR #58 source audit found no active application consumer requiring durable Data Protection keys; and the deployed `main` commit emits EF Core's required-navigation/global-filter warning for `JournalEntry` / `JournalLine`. The current PR branch already contains the matching fail-closed `JournalLine` query filter to address that EF warning, but it is not yet deployed because Render remains on `main`. The framework warning may remain because the default key ring is ephemeral, but no active application consumer requiring durable keys was identified in the audited PR branch. Do not disable Data Protection or persist keys unencrypted. No secrets or environment-variable values were read or changed.


## Production invoice-schema compatibility repair

Post-deploy Render log inspection exposed a second schema mismatch: the deployed application queried `ApInvoices.VatInputAccountId` and `WhtPayableAccountId`, and `ArInvoices.VatOutputAccountId`, which were absent from the production schema. The corresponding additive migration is `20261128120000_PersistArApTaxPostingAccounts`; it adds these three nullable UUID columns and does not backfill or rewrite invoice data. The exact three-column change was rehearsed on a temporary Neon branch created from production, verified there, then applied to the production branch. Postflight confirms all three columns exist and remain nullable. This was deliberately applied as an additive compatibility hotfix without inserting an out-of-order EF migration-history row: the production EF history still requires reconciliation before the later migration backlog can be applied in sequence.

The preflight rehearsal confirmed `ApInvoices` and `ArInvoices` exist and both currently contain zero rows. The hotfix did not change invoice rows. Render logs show the last observed `VatInputAccountId` missing-column exception at 12:07:02Z, before the patch; later readiness probes continued returning HTTP 200. No later matching missing-column event was returned by the post-patch log query. Earlier application errors in that window were attributable to this missing-column exception. Do not interpret the readiness endpoint alone as proof of every business workflow or authenticated user login.

### Remaining runtime hardening

- **Data Protection (Free-tier audit, 9 December 2026):** PR #58 source audit found no application registrations or references for `IDataProtector`, `IDataProtectionProvider`, `AddDataProtection`, cookie-authentication middleware, session, antiforgery, or TempData. `AuthController` manages the refresh-token cookie directly (HttpOnly, Secure outside Development, SameSite Strict by default) and requires `X-Requested-With: apexerp` for refresh/logout; this does not use ASP.NET Core Data Protection. MFA seed protection uses the separate AES-256-GCM `SecretProtector`. The default framework key ring remains ephemeral on Render Free, but no active application consumer requiring durable keys was identified. Re-audit before introducing any Data Protection consumer. Do not add paid infrastructure, persist unencrypted keys, reuse the JWT signing secret as a Data Protection key, or disable security protections.
- The deployed `main` build still logs EF Core's required-navigation/global-filter warning for `JournalEntry` and `JournalLine`. PR #58 contains the matching fail-closed `JournalLine` filter; it has not reached the deployed service because the PR is still draft and Render remains on `main`.
- Superseded by CI run [#48301342960](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48301342960), which passed all three jobs on the current PR head.

## Render Free-tier Data Protection strategy

ApexERP remains on the existing Render Free web-service plan. The Blueprint retains `plan: free` and declares no persistent disk. No billing profile, paid compute plan, disk, or service secret is required or changed.

The PR #58 source audit checked the API and application security code for `IDataProtector`, `IDataProtectionProvider`, `AddDataProtection`, cookie authentication, session, antiforgery and TempData. No application-level Data Protection consumer was found. The refresh-token cookie in `AuthController` is appended/read directly with `HttpOnly`, `Secure` outside Development, and `SameSite=Strict` by default; refresh/logout require the `X-Requested-With: apexerp` header. Tokens are handled by the existing signed refresh-token service. MFA seeds use the separate AES-256-GCM `SecretProtector`. These mechanisms do not depend on the ASP.NET Core Data Protection key ring.

Render Free's filesystem is ephemeral, so the default ASP.NET Core key ring may be lost on replacement and its framework warning may remain. On the audited code, no durable Data Protection consumer was identified; therefore a persistent key store is not currently a release dependency. Re-audit before enabling cookie authentication middleware, antiforgery, session, TempData, or protected persistent payloads. Do not persist unencrypted key material in PostgreSQL, reuse the JWT signing secret as a Data Protection key, or disable security protections to suppress a warning.

## Production migration-history and RLS recheck — 9 December 2026

A new read-only catalog query was run against the Neon production branch after the tenant provisioning and invoice-schema compatibility changes. It made no schema or data changes.

| Check | Observed result |
|---|---:|
| Public-schema base tables | 131 |
| EF Core migration-history records | 7 |
| EF migration source files in PR #58 | 59 |
| Source migrations absent from production history | 52 |
| Applied history IDs absent from source | 0 |
| Public tables with RLS enabled | 0 |
| Public tables with FORCE ROW LEVEL SECURITY | 0 |
| Critical tables present (Companies, CustomerOrganisations, Employees, JournalEntries, JournalLines, PayrollRuns) | 6 of 6 |

The seven recorded migrations are 20260709065443_InitialCreate, 20261024120000_AuditHardeningPhase1And2, 20261105120000_AppendOnlyDatabaseGuards, 20261124084104_ControlsAndAutomation, 20261126165020_AddCustomerOrganisationTenantFoundation, 20261127120000_AddEnterprisePlatformFoundation, and 20261127130000_BackfillApprovedLegacyTenantProvisioning. The 52 unrecorded source migrations are **not** asserted to be wholly unapplied at the schema-object level: production already contains 131 public tables and the additive AP/AR tax-column repair was intentionally not given an out-of-order EF history entry. This is precisely why the history cannot be repaired by blindly inserting migration IDs or replaying all pending migrations.

**Release consequence:** migration-history/schema reconciliation remains a hard blocker. The next safe step is a reviewed, read-only comparison of each migration's expected operations against the live catalog, followed by a rehearsed, idempotent reconciliation plan on an isolated production clone. Only operations proven absent and safe may be proposed for application; no history rows may be synthesized merely to make EF report a clean state. RLS remains disabled on all 131 public tables; do not enable it until tenant backfill, policy coverage, non-owner runtime-role behavior, and positive/negative cross-tenant tests are proven on the target. This recheck did not alter production.


## Neon managed recovery configuration recheck — 9 December 2026

Read-only project metadata reports a configured history-retention window of 21,600 seconds (six hours). The production branch has no automatic snapshot schedule. The snapshot inventory contains one manual snapshot, `ApexERP pre-release audit checkpoint 2026-12-09`, created at 10:25:08Z. Neon metadata confirms it was restored into the isolated branch `apexerp-snapshot-restore-drill-20261209`, which reached `ready` with restore status `restored`. This confirms a snapshot restore to an isolated branch, not a measured production RPO/RTO, an independent witness, or a tested alerting path. No production branch swap or destructive restore was performed.


### Targeted migration-to-catalog comparison

A read-only source-to-catalog probe examined the expected schema operations from the first 30 migration files absent from the production history. It identified **73 expected tables/columns absent** from the live catalog across the inspected operations. Examples include `Commitments.RealisedAmount`, `Departments.IsActive`, `GlAccounts.IsMonetary`, `PayrollRuns.Currency`, `WorkflowApprovals.CompanyId`, IPSAS 24 budget/reconciliation/source-register tables and fields, modified-cash-recognition tables, bank-statement import tables, tax-allocation tables, and Zimbabwe DSWT register fields. This is a targeted sample, not a complete diff of all 52 migrations.

The three AP/AR tax-posting columns (`ApInvoices.VatInputAccountId`, `ApInvoices.WhtPayableAccountId`, `ArInvoices.VatOutputAccountId`) are present because the separately rehearsed compatibility hotfix was applied, but the corresponding migration ID remains absent from EF history. That is an explicit schema/history divergence that must be reconciled before replaying that migration. The first ten pending migrations also showed `GlAccounts` has one existing row while `IsMonetary` is absent; the migration's default `false` must not be accepted as a semantic account classification without Finance review. `PayrollRuns` currently has zero rows, so its migration preflight would pass, but that does not authorize out-of-order application.

These results confirm that the live database is neither a clean baseline nor safely reconstructable from the EF history alone. No DDL/DML, migration-history inserts, RLS changes, or production data updates were made by this probe.


## Consolidated release verification — 9 December 2026, 13:47Z onward

### Confirmed production state

A fresh read-only check against Neon branch `production` (`br-broad-butterfly-adcwvczy`, database `neondb`) confirms:

- Four Companies rows are assigned to four distinct active CustomerOrganisations; each tenant has exactly one company.
- Seven EF migration IDs are recorded; 52 of the 59 source migration IDs are absent from EF history. No recorded ID is absent from the source set.
- The AP/AR tax-posting compatibility columns are present but their migration ID is not recorded. This is a deliberate schema/history divergence, not proof that the complete migration is applied.
- `PayrollRuns` has zero rows and no `Currency` column.
- 131 public base tables; production RLS remains disabled on all 131, with no public policies.
- Production role inventory did not contain `apex_app`; the connected role is `neondb_owner`, which has `BYPASSRLS`.

The earlier targeted source-to-catalog probe covered operations from the first 30 pending migrations and found 73 expected table/column objects absent. It was not a full 52-migration schema diff. Therefore migration reconciliation is **not complete** and no pending migration should be replayed as a batch. The existing GL account row also needs Finance-approved monetary classification before the default in `AddMonetaryAccountClassification` can be applied.

### Tenant-isolation rehearsal

The updated `backend/database/hardening/002_row_level_security.sql` adds inherited parent-scope policies for 19 child tables, read-only policies for three global reference catalogues, and default-deny RLS on EF migration history. A fresh isolated branch cloned from production passed the expanded policy rehearsal:

- 131/131 public tables had RLS enabled and forced.
- 130 tables had explicit policies; `__EFMigrationsHistory` was intentionally policy-less/default-deny.
- A NOLOGIN, NOSUPERUSER, NOBYPASSRLS test role saw only the NevTech company/tenant under tenant 1, only RMZ under tenant 2, and zero company/tenant rows with no context.
- Direct child reads returned zero rows; the live child tables used for those checks were empty. Positive child-row isolation still requires seeded synthetic parent/child records in the integration test suite.
- Re-running the added child/global policy block completed successfully.

Full details: [tenant-isolation rehearsal](tenant-isolation-rehearsal-2026-12-09.md).

**Production RLS remains disabled.** The production application role is not yet provisioned, the current database owner bypasses RLS, and schema/history reconciliation remains incomplete. Do not activate production policies until the application connection is switched to a non-owner, NOBYPASSRLS role and authenticated request context stamping is verified.

### Recovery and release decision

Neon confirms the manual pre-release snapshot was restored to an isolated branch and that branch reached `ready`. This is snapshot-to-branch restore evidence only. It is not a current-point restore, continuous WAL/PITR proof, measured production RPO/RTO, independent witness, or alerting test. The project has six-hour history retention and no automatic snapshot schedule.

The latest PR #58 workflow [#48315138952](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48315138952) completed successfully on head `f35acdba1902c7590078ddb0929b055bdbda9b81` before the RLS-script update. The updated RLS script now triggers a new workflow on the changed PR head; that new run must pass before the code change is accepted. Earlier passing CI workflows use disposable PostgreSQL and recovery fixtures only.

**Release decision: NO-GO.** Migration reconciliation, production RLS activation, production runtime-role verification, measured persistent-target recovery, independent approvals, and end-user authentication acceptance remain open. No production migration, RLS activation, password change, or secret rotation was performed in this cycle.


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
