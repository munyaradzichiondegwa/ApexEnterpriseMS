# Persistent-environment release evidence gate

**Purpose:** define the auditable evidence required before the payroll-currency migrations or a production release can be approved for any persistent ApexERP environment.

**Status:** this procedure is implemented in the repository; it does not certify any target. Complete one evidence record per environment and retain it in the organisation's restricted evidence store.

## 1. Scope and non-negotiable controls

Apply this gate separately to staging, production, disaster-recovery targets, and every other persistent database that may receive the migrations. CI databases, local developer databases, previews, and test restores are not persistent-target evidence.

- Use an approved change record and a non-secret environment alias. Never put hostnames, connection strings, credentials, tokens, encryption keys, employee data, payroll amounts, or row-level extracts in this repository or chat.
- Run the payroll audit using an authorised read-only database role and the environment's existing secret manager / PostgreSQL service configuration.
- Do not apply, repair, fake, or manually insert migration-history entries during evidence collection.
- Do not infer historical payroll currency from the migration default, current employee/company settings, exchange rates, or a neighbouring payroll period.
- Never restore over the live target. Restore to an isolated recovery environment.
- Missing, inconsistent, or unverified evidence is NO-GO.

## 2. Payroll schema and migration-history audit

Run the read-only audit independently against each persistent target. From the repository root, with `psql` already configured for the intended target through approved secret management:

```powershell
psql --set=ON_ERROR_STOP=1 --file docs/sql/audit-payroll-currency-readiness.sql
```

The script opens a read-only transaction and reports database identity, PostgreSQL version, read-only state, `PayrollRuns.Currency` definition/default, aggregate row/null/blank counts, currency buckets, and whether both payroll migration IDs are recorded.

Capture the unedited aggregate output in the restricted evidence store. Record only a non-secret database alias in the evidence form. Independently verify the target selected by the connection profile before execution; do not rely on a developer's default connection profile.

### Required interpretation

| Observed state | Required disposition |
|---|---|
| Migration pending and `PayrollRuns` has rows | **NO-GO.** The new preflight should stop the migration. Reconcile historical currency from approved source evidence and obtain a separately reviewed remediation plan. |
| Migration pending and `PayrollRuns` is empty | Preflight may permit migration, but target-specific backup/recovery evidence, SQL review, and approvals are still required. |
| Migration recorded as applied and rows exist | Do not assume the USD default represents historical fact. Reconcile every historical payroll run to authoritative records, including migration application date and prior schema/data changes. |
| Currency column, migration history, and actual schema disagree | **NO-GO.** Preserve evidence and investigate drift. Do not edit migration history or rerun migrations to make the audit appear clean. |
| Null, blank, or unsupported currency values exist | **NO-GO** until each affected run is resolved from authoritative evidence and approved remediation is tested. |
| No payroll rows exist | Record the zero-row result for this target only. It proves nothing about another environment. |

## 3. Authoritative historical-currency reconciliation

The Finance/Payroll owner must establish the original transaction currency for each existing payroll run from source records created or approved at the time of that payroll. Use controlled records such as:

1. Approved payroll register / payroll-run report showing the run's currency.
2. Signed or approved payroll batch and payslip register for that same run.
3. Posted payroll journal and ledger support, including source batch reference and currency, as corroborating accounting evidence.
4. Statutory submissions or bank settlement evidence only as corroboration where they explicitly identify the payroll transaction currency.

For each run, reconcile a stable payroll-run identifier (or restricted cross-reference), period, authoritative currency, source-document reference, recorded database currency, and outcome. Use the [historical payroll currency reconciliation CSV template](historical-payroll-currency-reconciliation-template.csv) in the restricted evidence store; its headers deliberately exclude employee identities and payroll amounts. Keep employee names, identifiers, payslips, account numbers, gross/net amounts, and other personal or financial details out of repository records.

**Evidence rules**
- A source must refer to the same payroll run and period; a current employee or company currency setting is not historical proof.
- A USD default created by a migration is not evidence that the original run was USD.
- Do not infer transaction currency from an exchange rate or converted ledger amount.
- Conflicts between payroll register, approved batch, payslips, and posted journal must be logged and resolved by the Finance/Payroll owner.
- Unresolved runs remain NO-GO. Do not silently coerce them to USD or another currency.
- Reconciliation must be prepared by one authorised person and independently reviewed by a Finance/Payroll approver who did not prepare it.
- If correction is required, create a separately reviewed, environment-specific remediation plan with backup, transaction-safe script, before/after aggregate validation, audit trail, rollback strategy, and approvals. Do not modify historical migration IDs to conceal the issue.

The restricted evidence store retains the detailed run-to-source reconciliation. The repository record contains only aggregate counts, exception counts, non-sensitive evidence references, reviewer roles, and decision timestamps.

## 4. Target-specific backup and recovery proof

A successful CI backup/PITR fixture is not production recovery evidence. For each persistent target, the DBA/operations owner must evidence:

- A backup of the named target completed before any schema/data change, with UTC completion time, backup type, immutable artifact reference, SHA-256 checksum, encryption status, and off-site/independent-copy receipt.
- WAL archiving enabled and healthy for the target; covered WAL range and latest successfully archived WAL segment evidenced. Investigate and resolve archive gaps.
- Encryption-key availability and authorised recovery access verified without copying keys or secrets into the evidence.
- Backup restored to an isolated recovery environment, not over the source. Record recovery target alias, restore start/end times, selected PITR target timestamp, database integrity checks, schema/migration checks, and application readiness checks.
- Actual RPO and RTO measured against approved service objectives:
  - **Measured RPO:** elapsed time between the recovery point and incident/failure simulation point (or the approved equivalent used in the drill).
  - **Measured RTO:** elapsed time from declared recovery start to verified service restoration.
- Representative application-level verification and documented data-integrity comparison. A script exit code alone is insufficient.
- An independent witness reviews the evidence and confirms the restore did not affect the live target.

Keep backup files, encrypted archives, encryption keys, and connection details out of Git. If no target-specific restore has been performed, mark recovery evidence **NOT TESTED** and release decision **NO-GO**.

## 5. Independent approvals and release decision

Record named people (not just teams), roles, UTC approval timestamps, and controlled change/evidence references for:

| Approval | Required responsibility |
|---|---|
| Finance / Payroll owner | Confirms authoritative historical currency reconciliation and resolves exceptions. |
| DBA / database operator | Confirms schema/history audit, reviewed SQL, backup integrity, WAL continuity, and isolated restore. |
| Application owner | Confirms compatibility, migration sequencing, health checks, and rollback plan. |
| Security / risk owner | Confirms access controls, evidence handling, encryption/key custody, and separation of duties. |
| Change authority / release manager | Records final GO/NO-GO after checking all evidence and approvals. |

No person should approve their own reconciliation or independently attest their own recovery drill. Approvals must be recorded in the organisation's authorised change/release system; a blank template or GitHub comment is not an approval.

## 6. Per-environment evidence supplement

Create one copy per persistent environment in the restricted evidence store. Use the [persistent-target recovery drill record](persistent-target-recovery-drill-record.md) to capture backup, WAL, isolated restore, integrity, RPO/RTO, witness, and approval evidence. Use the companion [payroll currency audit record](payroll-currency-audit-record.md) for SQL results and reconciliation summary, and attach this supplement:

| Field | Evidence / value |
|---|---|
| Environment alias and type | |
| Change / release reference | |
| Audit script commit and UTC execution time | |
| Read-only payroll audit evidence reference | |
| Total payroll rows / currency buckets / null or blank count | |
| Both payroll migration IDs and actual schema state reconciled | |
| Historical reconciliation evidence reference | |
| Total runs reconciled / unresolved / exceptions | |
| Finance/Payroll independent review reference | |
| Backup artifact reference, UTC time, SHA-256, off-site receipt | |
| WAL archive continuity evidence reference | |
| Isolated restore report reference and PITR target | |
| Measured RPO / approved RPO objective | |
| Measured RTO / approved RTO objective | |
| Database integrity and application verification reference | |
| DBA / operator and independent witness | |
| Application owner approval reference and UTC timestamp | |
| Security / risk approval reference and UTC timestamp | |
| Finance / Payroll approval reference and UTC timestamp | |
| Change authority approval reference and UTC timestamp | |
| Final decision, decision owner, and UTC timestamp | |

**GO** is permitted only when every applicable field is evidenced, all historical payroll currencies are supported by authoritative source records, all exceptions are resolved, target-specific recovery meets approved objectives, and all independent approvals are recorded. Otherwise the decision is **NO-GO**.

## 7. What CI proves—and does not prove

CI uses disposable PostgreSQL containers and synthetic data. It verifies code/build/test behaviour, clean migration application, the payroll audit on a clean database, the populated-payroll fail-closed regression, and backup/PITR script behaviour in a CI fixture. It does not connect to staging or production, prove historical payroll currencies, verify target-specific backup/WAL continuity, measure production RPO/RTO, or create business approvals.

**Current release posture:** persistent-environment evidence is not available through the connected repository workflow. Keep PR #58 in draft and do not apply the payroll migration or authorise production release until the completed per-environment evidence record has been reviewed and approved.

### Latest CI fixture result — 9 December 2026

Current PR head CI run [#48277148920](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48277148920) passed all three jobs. Its disposable PostgreSQL physical-backup/PITR fixture reported a measured RPO of 5 seconds and RTO of 1 second; its logical backup/restore fixture also passed. These values describe only the ephemeral CI test environment. They must not be copied into any staging or production evidence record, used as approved service objectives, or represented as persistent-target recovery proof. The same run passed 535 backend/PostgreSQL tests with zero failures or skips, frontend checks/build, migration drift and clean install, payroll audit, hardening/RLS and runtime-role boot. The persistent-target gate remains unchanged: each real environment still requires its own read-only audit, authoritative historical reconciliation, isolated restore, measured RPO/RTO, independent witness and approvals.

### Follow-up CI fixture result — 9 December 2026

Workflow [#48278003068](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48278003068) passed all three jobs. The disposable CI physical PITR fixture reported RPO 4 seconds and RTO 4 seconds; the logical restore fixture validated 162 tables with a 1-second restore. These are test-fixture measurements only and must not be copied into staging/production evidence or treated as approved service objectives. Persistent-target audits, authoritative payroll currency reconciliation, target-specific isolated recovery and independent approvals remain required.


## Live Neon production audit — 9 December 2026

The connected Neon integration is now available and a read-only audit of the production branch has been completed. The detailed findings and evidence are recorded in [neon-production-readiness-audit-2026-12-09.md](neon-production-readiness-audit-2026-12-09.md). Key findings: only four EF migration IDs are recorded (latest `20261124084104_ControlsAndAutomation`); four Companies rows exist but `Companies.TenantId` and `CustomerOrganisations` are absent; `PayrollRuns` is empty but has no `Currency` column; no public RLS policies exist and RLS is disabled on key business tables. Existing schema objects make this a schema/history drift investigation, not a clean-install target.

A manual pre-change Neon snapshot was created. Neon does not permit protected branches or automatic snapshot scheduling on the current project plan. The snapshot has not been restored, and it is not WAL/PITR evidence. No migrations or RLS scripts were applied. Because no authoritative mapping for the four legacy companies to customer organisations was available, tenant backfill and RLS activation remain blocked. **Production release remains NO-GO.** Do not run the full migration chain or insert migration-history rows until a complete diff and isolated rehearsal have been reviewed.

GitHub Actions [#48279808154](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48279808154) passed all three jobs on head `c420d0ed993c7c63abc718792a520934eb684023`; backend/PostgreSQL tests were 535 passed, 0 failed, 0 skipped. This is disposable CI evidence only.


## Render production service inspection — 9 December 2026

The user confirmed inspection of Render workspace **My Workspace**. The ApexERP service `ApexEnterpriseMS` is configured as a Docker web service from `munyaradzichiondegwa/ApexEnterpriseMS`, root directory `backend`, branch `main`, automatic deploy on commit, Oregon region, Free plan, one instance, and public Render subdomain `https://apexenterprisems.onrender.com`. Its latest deploy is **live** on commit `c3b0eba9b71c6be257edc3cc1504bc62c213ef02` (merged PR #53); deployment/build succeeded on 8 December 2026. No custom health-check path is configured. Environment-variable names were inspected without reading values; no secret values were accessed or changed.

### Runtime defect found

Render application logs repeatedly show PostgreSQL SQLSTATE `42P01`: relation `CustomerOrganisations` does not exist, raised by `ApexERP.API.Jobs.ScheduledJobRunner` at `ScheduledJobRunner.cs:line 35`. The error recurs on scheduled job ticks. Render reports the service as live, but this background scheduled-job path is failing against the production schema. The Neon audit independently confirms that `CustomerOrganisations` and `Companies.TenantId` are absent.

The current authentication implementation verifies the existing email/password first, then issues a JWT only after resolving an active `Companies.TenantId` and active `CustomerOrganisations` row. If either is absent, token issuance throws “The customer's tenant is missing or inactive.” Existing credentials do not need to change, but authoritative tenant records and company assignments must exist before those accounts can complete login. Preserve each existing `Users.Id`, `Email`, `PasswordHash`, `CompanyId`, `RoleId`, MFA fields, lockout state and refresh-token history. Only add the approved customer-organisation records and company-to-tenant assignments; do not reset passwords or recreate users.

### Legacy company inventory (restricted operational evidence)

The live database contains four active company records. Each currently has one active user with the Administrator role. Company names and identifiers are deliberately not copied into this repository's public documentation. One company has a self-referencing `ParentCompanyId`; the other three have no parent-company relationship recorded. This does not establish whether these are four independent customer organisations or legal entities under one shared customer organisation.

### Release decision

Do not deploy PR #58 or apply the tenant migration/RLS until the authoritative company-to-customer-organisation mapping is confirmed and schema-history drift is reconciled. The current Render deployment is live but has a verified runtime database-schema error. No Render configuration, environment variables, credentials, database records, or deployment state were changed during this inspection.

Vercel plugin discovery found the Vercel connector available but **not installed/connected** in this session, so its deployment could not be inspected.


## Legacy customer tenant assignment — 9 December 2026

The four existing production companies have now been explicitly confirmed as four separate customer organisations: NevTech Technology, RMZ, Smith Holdings, and Starnet. The migration assigns one active tenant to each company by immutable company ID. The existing self-referencing NevTech parent-company value is not treated as shared-tenant evidence. Company names, parent links, user records, roles, password hashes, MFA state, lockout state, and refresh-token history are not rewritten by the tenant assignment.

The tenant foundation migration is fail-closed for legacy data: it provisions the four approved tenants only when all four known legacy companies are present; a partial set or any pre-existing tenant assignment aborts the migration transaction. A clean database with none of these legacy company IDs is unaffected. The PostgreSQL integration suite now rehearses the migration from the immediately preceding migration and asserts four distinct active tenants and unchanged company identity metadata. The controlled mapping and rehearsal evidence are recorded in [legacy-tenant-assignment-2026-12-09.md](legacy-tenant-assignment-2026-12-09.md).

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

Two non-blocking runtime warnings were observed: The default ASP.NET Core Data Protection key ring is ephemeral on Render Free; however, the PR #58 source audit found no active application consumer requiring durable Data Protection keys; and the deployed `main` commit emits EF Core's required-navigation/global-filter warning for `JournalEntry` / `JournalLine`. The current PR branch already contains the matching fail-closed `JournalLine` query filter to address that EF warning, but it is not yet deployed because Render remains on `main`. Durable Data Protection key-ring storage remains a separate hardening item; do not disable data protection or persist keys unencrypted. No secrets or environment-variable values were read or changed.


## Production invoice-schema compatibility repair

Post-deploy Render log inspection exposed a second schema mismatch: the deployed application queried `ApInvoices.VatInputAccountId` and `WhtPayableAccountId`, and `ArInvoices.VatOutputAccountId`, which were absent from the production schema. The corresponding additive migration is `20261128120000_PersistArApTaxPostingAccounts`; it adds these three nullable UUID columns and does not backfill or rewrite invoice data. The exact three-column change was rehearsed on a temporary Neon branch created from production, verified there, then applied to the production branch. Postflight confirms all three columns exist and remain nullable. This was deliberately applied as an additive compatibility hotfix without inserting an out-of-order EF migration-history row: the production EF history still requires reconciliation before the later migration backlog can be applied in sequence.

The preflight rehearsal confirmed `ApInvoices` and `ArInvoices` exist and both currently contain zero rows. The hotfix did not change invoice rows. Render logs show the last observed `VatInputAccountId` missing-column exception at 12:07:02Z, before the patch; later readiness probes continued returning HTTP 200. No later matching missing-column event was returned by the post-patch log query. Earlier application errors in that window were attributable to this missing-column exception. Do not interpret the readiness endpoint alone as proof of every business workflow or authenticated user login.

### Remaining runtime hardening

- **Data Protection (Free-tier audit, 9 December 2026):** PR #58 source audit found no Data Protection API registrations/consumers, cookie-authentication middleware, session, antiforgery, or TempData. `AuthController` manages the refresh-token cookie directly; it does not invoke Data Protection. MFA seed protection uses `SecretProtector` AES-256-GCM. The default framework key ring remains ephemeral on Render Free, but no active application consumer requiring durable keys was identified. This is not a guarantee for future features: repeat the audit before introducing any Data Protection consumer. Do not add a paid plan/disk, persist unencrypted keys, reuse the JWT signing secret as a Data Protection key, or disable protections.
- The deployed `main` build still logs EF Core's required-navigation/global-filter warning for `JournalEntry` and `JournalLine`. PR #58 contains the matching fail-closed `JournalLine` filter; it has not reached the deployed service because the PR is still draft and Render remains on `main`.
- Superseded by CI run [#48301342960](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48301342960), which passed all three jobs on the current PR head.

## Render Free-tier Data Protection strategy

ApexERP remains on the existing Render Free web-service plan. The Blueprint retains `plan: free` and declares no persistent disk. No billing profile, paid compute plan, disk, or service secret is required or changed.

The PR #58 source audit checked the API and application security code for `IDataProtector`, `IDataProtectionProvider`, `AddDataProtection`, cookie authentication, session, antiforgery and TempData. No application-level Data Protection consumer was found. The refresh-token cookie in `AuthController` is appended/read directly with `HttpOnly`, `Secure` outside Development, and `SameSite=Strict` by default; refresh/logout require the `X-Requested-With: apexerp` header. Tokens are handled by the existing signed refresh-token service. MFA seeds use the separate AES-256-GCM `SecretProtector`. These mechanisms do not depend on the ASP.NET Core Data Protection key ring.

Render Free's filesystem is ephemeral, so the default ASP.NET Core key ring may be lost on replacement and its framework warning may remain. On the audited code, no durable Data Protection consumer was identified; therefore a persistent key store is not currently a release dependency. This conclusion is limited to the audited branch and features. Re-audit before enabling cookie authentication middleware, antiforgery, session, TempData, or protected persistent payloads. Do not persist unencrypted key material in PostgreSQL, reuse the JWT signing secret as a Data Protection key, or disable security protections to suppress a warning.

CI run [#48301342960](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48301342960) passed all three jobs on commit `a2966b379b002590e818d3ae9cd4b6748098ef55` (frontend, backend/PostgreSQL, and migration/recovery fixtures). CI fixture recovery timings are not production RPO/RTO evidence.

## Consolidated verification update — 9 December 2026

### Tenant identity and RLS

Production confirms four approved companies mapped one-to-one to four active customer organisations. The expanded RLS implementation is rehearsed on an isolated Neon branch, not production. It covers all 131 public base tables: 130 have explicit policies, while `__EFMigrationsHistory` is forced under RLS with no application policy (default deny). Nineteen child tables inherit parent-row scope; three global reference catalogues are read-only. A NOLOGIN/NOBYPASSRLS test role passed positive tenant 1 / tenant 2 visibility checks and the no-context fail-closed check.

Evidence: [tenant-isolation rehearsal](tenant-isolation-rehearsal-2026-12-09.md).

Production RLS remains disabled because the `apex_app` role is absent, the current Neon owner has `BYPASSRLS`, and the full migration/schema reconciliation is not complete. Do not use the owner role as the application runtime identity or enable production RLS before that role and transaction-local context stamping are verified.

### Migration reconciliation

Production has 7 recorded migration IDs against 59 source migration files (52 IDs absent from history). A targeted comparison of the first 30 pending migrations identified 73 missing expected table/column objects. The three AP/AR tax-posting columns are present from an additive compatibility repair, but that migration ID is not recorded. The migration-to-catalog comparison is not yet exhaustive across all pending operations, constraints, indexes, raw SQL and data transformations. The existing GL account monetary classification needs Finance sign-off; payroll currency is still absent (zero PayrollRuns rows).

Do not run the remaining migration chain, insert synthetic history rows, or infer a migration as applied solely because a table exists. A complete operation-level comparison and isolated replay/repair rehearsal remain required.

### Recovery acceptance

The manual Neon snapshot was restored to an isolated branch that reached ready. This does not establish latest-state recovery, WAL/PITR continuity, measured production RPO/RTO, independent witness, or alert delivery. Neon reports six-hour history retention and no automatic snapshot schedule. Persistent recovery acceptance remains **NOT ACCEPTED**.

### Release decision

PR #58 remains draft. Workflow #48315138952 passed all three jobs before the latest RLS script update; the new head's CI result is pending. Production release remains **NO-GO** until exhaustive migration reconciliation, non-owner runtime-role verification, production RLS rollout tests, measured persistent recovery, authenticated user acceptance, and independent approvals are complete.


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
