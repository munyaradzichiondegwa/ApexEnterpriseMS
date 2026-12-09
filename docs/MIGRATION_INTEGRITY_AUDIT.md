# Migration integrity and tenant-filter audit

**Audit baseline:** `main` commit `bb6de3db12a4b91c48e1d3e5089df4df360926ff`  
**Scope:** EF Core migration review, PostgreSQL trigger handling, payroll currency defaults, and the JournalEntry/JournalLine query-filter relationship.

## Findings and disposition

### IPSAS 24 budget actuals FX provenance backfill

The FX provenance migration backfills `SourceAmount`, `ExchangeRateDate`, `ExchangeRateSource`, and `ExchangeRateSourceReference` on existing `PublicSectorBudgetExecutionActuals` rows. That table has an immutability trigger named `trg_budget_execution_actual_immutable`.

The migration now disables only that named trigger, performs the backfill, and re-enables the same trigger inside one PostgreSQL `DO` statement. A nested PL/pgSQL exception block makes the update atomic; if it fails, the exception propagates and the enclosing `DO` statement rolls back its trigger DDL as well. This avoids disabling unrelated user triggers and avoids leaving the immutability guard disabled when the statement is run without an outer migration transaction.

The branch CI migration job completed successfully: EF model/migration drift check passed and the complete migration chain applied to a clean PostgreSQL database. After adding the fail-closed payroll preflight, GitHub Actions run [#48271964917](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48271964917) passed all three jobs on commit `7f3e60f8725d33acc8137d0833060ca40f4fd3aa`: backend/PostgreSQL integration tests **534 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build and dependency audits passed; migration drift, clean install, hardening/RLS, runtime-role boot, CI physical backup/PITR replay and restore checks passed. The NuGet scan found no vulnerable packages across the five .NET projects. This verifies the fail-closed guard against the empty clean CI migration target; it does not establish the payroll row count or historical currency in any persistent environment. The backend CI job, including PostgreSQL integration tests, also passed. The documentation-only follow-up run [#48267174107](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48267174107) passed all three jobs. The subsequent run [#48268648241](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48268648241) also passed all three jobs after adding the read-only payroll audit to CI. The audit executed successfully in a read-only transaction against the clean CI database: `PayrollRuns.Currency` was `text NOT NULL DEFAULT 'USD'`, the table contained 0 rows, and both payroll migration IDs were recorded as applied. This is clean-install verification only; it is not evidence about staging or production payroll data. The operator generated the EF SQL script from `20261124084104_ControlsAndAutomation` through `20261202210000_AddCommitmentLedgerEntries` and inspected the payroll and FX sections. The first payroll migration adds `Currency` as `NOT NULL DEFAULT 'USD'`; PostgreSQL applies that default to existing rows. The follow-up migration alters nullability; it does not establish historical currency. The first migration now includes a fail-closed preflight that raises an exception when `PayrollRuns` already contains rows, before the column is added. This prevents a fresh application of this migration from silently classifying existing payroll as USD. The guard does not repair or validate environments where this migration ID is already recorded as applied; those environments still require read-only audit and authoritative reconciliation. The FX section disables and re-enables only `trg_budget_execution_actual_immutable` around the provenance update. No production or existing local database migration was applied as part of this source change.

### Payroll currency default and follow-up migration

`20261127220000_AddPayrollRunCurrency` adds `PayrollRuns.Currency` as non-nullable with a `USD` default. Its new preflight refuses to proceed if any payroll rows already exist, so the default is only applied automatically to an empty table. This prevents silent USD classification during a fresh migration. It is not a substitute for reconciliation in any environment where this migration ID has already been applied, or where the schema was changed outside EF migration history.

The local development database was checked read-only: `PayrollRuns` exists and contains **0 rows**. The clean CI database independently reports 0 rows and confirms the resulting column definition and migration-history entries. These are local/ephemeral clean-database observations only; neither says anything about staging or production. Each persistent environment requires its own read-only row-count, currency-bucket, column-definition, and migration-history audit before applying or approving the migration.

`20261127260000_RequirePayrollRunCurrency` appears redundant in a fresh migration sequence after the preceding migration has already created a non-null text column with the same default. Its migration ID is deliberately retained pending comparison of applied migration history and actual column definitions in every persistent environment. Do not delete or rename it based only on a fresh-database script.

### Repeatable read-only environment audit

A repeatable PostgreSQL audit is provided at [`docs/sql/audit-payroll-currency-readiness.sql`](sql/audit-payroll-currency-readiness.sql). Run it independently against every persistent target (staging, production, and any other database that may receive the migration) using an authorised read-only database role and the environment's existing secret-management mechanism.

The script:
- starts a read-only transaction and makes no schema or data changes;
- reports whether `PayrollRuns` and its `Currency` column exist, including the column's nullability and default;
- reports total payroll rows, NULL/blank currency counts, and aggregate currency buckets only;
- reports whether each of the two payroll migration IDs is recorded in `__EFMigrationsHistory`; and
- does not print payroll-line, employee, bank, or other personal records.

From the repository root in PowerShell, with `psql` already configured to connect to the intended target without placing credentials in the command line:

```powershell
psql --set=ON_ERROR_STOP=1 --file docs/sql/audit-payroll-currency-readiness.sql
```

Capture the output securely for the release record. Do not paste connection strings, passwords, or secret-bearing environment values into chat, logs, or repository files. Use [the payroll-currency release evidence record](release-evidence/payroll-currency-audit-record.md) to document the aggregate results, authoritative historical-currency reconciliation, backup/restore evidence, and named approvals separately for each persistent environment. Store completed records only in the organisation's approved restricted evidence store; do not commit populated records to this repository. If a target has existing payroll rows with a USD default but no authoritative evidence of their historical currency, stop and resolve the currency from approved source records before migration approval. Do not infer historical currency from current employee settings. The migration preflight only protects environments where this migration is still pending; it cannot reverse an earlier application.

### Duplicate migration timestamps

The audit identified multiple migrations sharing timestamp prefixes. Their complete migration IDs remain distinct. EF Core orders complete IDs, so duplicate timestamp prefixes alone do not prove a collision. Existing migration IDs are retained to avoid breaking environments that may already have recorded them.

### JournalEntry / JournalLine query filters

`JournalEntry` is company-filtered through `ApplyTenantFilter<JournalEntry>`. `JournalLine` is not independently tenant-owned; it has a required `JournalEntryId` relationship. The model now applies a fail-closed company query filter to JournalLine through its required JournalEntry navigation. This aligns child visibility with parent visibility while preserving the required financial relationship.

A PostgreSQL integration regression test has been added to verify that:
- a context with no company sees no journal lines or entries;
- company A sees only its journal lines and headers;
- company B sees only its journal lines and headers; and
- eager-loading either company's journal entries does not expose the other company's lines.

The JournalLine PostgreSQL regression test passed in the branch's backend CI job. The full migration-chain CI job also passed. The operator's local test run skipped PostgreSQL tests because `APEX_TEST_DB` was not configured; this is a local environment limitation, not a CI failure.

## Deployment controls

- Do not apply pending migrations to a persistent database until the generated SQL has been reviewed and an appropriate backup/recovery path has been verified.
- Do not infer staging or production payroll contents from the local zero-row result.
- Do not edit, delete, or rename an existing migration ID without checking all environment migration histories and schema states.
- Do not treat CI migration tests as production backup, restore, or deployment acceptance evidence.

## Current status

| Item | Status |
|---|---|
| Local PayrollRuns row count | Verified: 0 (local only) |
| Clean CI payroll audit | Passed: read-only transaction; Currency is text NOT NULL DEFAULT USD; 0 rows; both payroll migration IDs applied |
| FX trigger bypass narrowed to the named trigger | Implemented; clean PostgreSQL migration-chain CI passed |
| JournalLine company filter | Implemented; PostgreSQL integration regression passed in CI |
| Payroll migration history across environments | Outstanding |
| Complete migration-chain CI | Passed |
| Payroll currency migration preflight | Implemented; CI clean-install chain passed on `7f3e60f`; non-empty target guard not yet verified against a persistent environment |
| Latest complete CI run #48274349403 | Passed: 535 backend/PostgreSQL tests; frontend; migration/recovery checks; no vulnerable NuGet packages |
| Generated SQL operator review | Completed: payroll USD default risk confirmed; FX trigger scope reviewed |
| Persistent database migration | Not performed |


### Populated-payroll preflight regression coverage

A PostgreSQL integration regression test now creates a disposable database, migrates it to the migration immediately before `20261127220000_AddPayrollRunCurrency`, inserts a historical payroll row, and attempts the remaining migration chain. It asserts that PostgreSQL returns the explicit `P0001` preflight exception and that the `Currency` column is not left behind. The test uses only the disposable integration-test database and is not run against a persistent environment. Its corrected implementation and execution are verified by GitHub Actions run [#48274349403](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48274349403): 535 backend/PostgreSQL tests passed, with zero failures and zero skips.

GitHub Actions run [#48272789346](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48272789346) completed successfully on the preceding source head `597d28e0ea8670a97b059d5b6145fa90b11418d1`: all three jobs passed, including frontend, backend/PostgreSQL integration, clean migration install, read-only payroll audit, RLS/runtime-role boot, and CI backup/restore checks. This remains clean CI evidence only; it does not establish persistent-environment payroll history or production recovery readiness.


### Corrected populated-payroll regression and latest CI result — 9 December 2026

The regression test now uses EF Core `IMigrator.MigrateAsync` to stop at the exact pre-currency migration checkpoint. The corrected test compiled and executed against disposable PostgreSQL. GitHub Actions run [#48274349403](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48274349403), on head `ed95a58759d1c109f41a2fe4943a6c62f96806a5`, completed successfully: all three jobs passed; backend/PostgreSQL suite **535 passed, 0 failed, 0 skipped**; frontend typecheck, tests, build and dependency audits passed; migration drift, full clean install, payroll audit, RLS/runtime-role boot, CI physical backup/PITR replay, restore checks, WAL monitoring and procurement fail-closed acceptance checks passed. The populated-payroll preflight regression is included in that backend test run.

This is CI evidence only. It does not audit or alter staging/production, prove the historical currency of payroll rows in persistent databases, or replace target-specific backup/recovery and approval evidence. The migration guard protects a fresh application where the migration is still pending; environments where it was previously applied still require the read-only per-environment audit and authoritative reconciliation. Keep the PR in draft until those checks are completed.

### Persistent-environment evidence and release gate

The end-to-end procedure for per-environment payroll audit, authoritative historical-currency reconciliation, target-specific backup/WAL/PITR recovery proof, independent approvals, and GO/NO-GO is documented in [the persistent-environment release evidence gate](release-evidence/persistent-environment-release-gate.md). Use it together with the [payroll currency audit record](release-evidence/payroll-currency-audit-record.md). No staging or production evidence is implied by local or CI results. The connected GitHub repository has no database, backup-provider, or approval-system connection with which to collect those external records; the persistent-environment gate therefore remains outstanding until authorised operators record and reviewers approve the actual target evidence.


### Latest complete workflow and persistent-target limitation — 9 December 2026

GitHub Actions run [#48275616843](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48275616843) completed successfully on commit `77e38da06d675e8faece1eedbf76635276785003`: all three jobs passed; backend/PostgreSQL tests **535 passed, 0 failed, 0 skipped**; frontend typecheck/tests/build passed; migration drift, clean install, hardening/RLS, runtime-role boot, and CI backup/PITR checks passed. The later workflow #48275414864 was cancelled as superseded; it is not a failed test run. The comprehensive persistent-target procedure is now in [persistent-environment-release-gate.md](release-evidence/persistent-environment-release-gate.md). The connected tools expose GitHub repository/CI operations but no connection to the persistent PostgreSQL targets, backup provider, or approval system. Therefore no staging/production payroll audit, source-record reconciliation, target restore, measured target RPO/RTO, or business approval was performed in this run. Those remain external evidence requirements; PR #58 remains draft.

### Current PR head CI verification — 9 December 2026

GitHub Actions run [#48277148920](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48277148920) completed successfully on current PR head `ab569849129a8b81ba3dd947d561df8658cb11b2`. All three jobs passed. Backend/PostgreSQL tests: **535 passed, 0 failed, 0 skipped**. Frontend typecheck, tests, build and dependency audits passed. Migration drift, clean migration installation, read-only payroll audit, hardening/RLS, least-privilege runtime-role boot, CI physical base backup/PITR replay and restore checks passed. The disposable CI physical restore measured RPO 5 seconds and RTO 1 second; these are fixture measurements, not staging/production objectives or evidence. No vulnerable NuGet packages were reported in the five .NET projects.

This successful run supersedes the previous CI run cited above for the current PR head. It does not establish persistent-target payroll currency, target backup/WAL continuity, target-specific restore/RPO/RTO, or business approvals. PR #58 remains draft until those records are completed and independently reviewed.

### Follow-up CI on documentation-updated PR head — 9 December 2026

Workflow [#48278003068](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48278003068) passed all three jobs on head `752e2033c0d88fa986f04eb8cc19c973f10bcd71`. Backend/PostgreSQL: **535 passed, 0 failed, 0 skipped**. Frontend checks/build, migration drift, clean install, payroll audit, hardening/RLS, least-privilege runtime-role boot, CI physical backup/PITR and logical restore checks passed. The CI physical recovery fixture reported RPO 4 seconds and RTO 4 seconds; logical restore validated 162 tables and took 1 second. These are disposable CI measurements only. No vulnerable NuGet packages were reported. Persistent-target evidence and approvals remain outstanding; PR #58 remains draft.


## Live Neon production audit — 9 December 2026

A read-only audit was performed against the Neon project’s default branch named `production` (database `neondb`, PostgreSQL **18.7**). A manual Neon snapshot named **ApexERP pre-release audit checkpoint 2026-12-09** was successfully created before any schema changes. No production schema or business data was modified.

### Verified target state

| Check | Observed result |
|---|---|
| Recorded EF migrations | **4**; latest recorded ID `20261124084104_ControlsAndAutomation` |
| Current repository migration set | More than 50 migration files exist after that recorded ID; production history is therefore not aligned with the current branch history and requires a controlled drift investigation |
| `Companies` | 4 rows; `TenantId` column absent |
| `CustomerOrganisations` | Table absent |
| `PayrollRuns` | 0 rows; `Currency` column absent |
| `JournalEntries` / `JournalLines` | 0 rows in each table |
| PostgreSQL RLS | Disabled on `Companies`, `Employees`, `JournalEntries`, `JournalLines`, and `PayrollRuns`; no public-schema RLS policies returned |
| Existing database guards | Journal entry/line guard triggers and their functions are present |
| Neon automated snapshot schedule | No schedule configured; schedule creation is not enabled for this project/plan |
| Neon branch protection | Not available on the current plan; the protection request was rejected by Neon |

### Release consequence — NO-GO

This is a material production readiness finding, not a documentation-only issue. The live database does not yet have the tenant foundation required by the repository’s RLS enablement script. The four existing companies have no tenant assignment column, and no authoritative organisation-to-company mapping was available in the database audit. It would be unsafe to invent a one-company-per-tenant or shared-tenant mapping. The RLS script explicitly requires the tenant identity migration and approved legacy tenant backfill first; enabling it now would be premature.

The migration-history table is also behind the repository migration sequence while the live schema already contains numerous application tables. This is a schema/history drift condition. Do not run the complete EF migration chain or insert synthetic migration-history rows on production until every existing table/column/constraint is reconciled against the exact migration baseline and a reviewed, idempotent repair plan is tested on an isolated clone.

The payroll-currency preflight would not be blocked by existing payroll rows (the audited count is zero), but the missing column and migration-history drift mean this is not approval to apply that migration independently. Preserve the fail-closed migration guard.

### Actions and limits

- Created a manual pre-change Neon snapshot; it is a checkpoint, not a demonstrated restore or WAL/PITR drill.
- Attempted to enable Neon branch protection; the current plan does not support it.
- Attempted to configure daily snapshots; Neon reports that automatic backup schedule creation is not enabled for this project.
- No production migrations, RLS scripts, data updates, password changes, or deployment triggers were run.
- GitHub Actions workflow [#48279808154](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48279808154) passed all three jobs on `c420d0ed993c7c63abc718792a520934eb684023`; backend/PostgreSQL tests **535 passed, 0 failed, 0 skipped**. Frontend and migration jobs passed. These are disposable CI results, not production recovery or tenant-isolation evidence.

### Required closure work

1. Obtain an authoritative tenant assignment for each of the four legacy companies, approved by the application/business owner; preserve evidence and prepare a backfill with rollback.
2. Reconcile every recorded migration ID and the live schema against the exact production baseline. Resolve drift on an isolated Neon clone before applying any schema change to production.
3. Apply and verify the tenant foundation, backfill, company/tenant integrity constraints, and RLS policies only after independent review. Verify using the least-privilege runtime role and positive/negative cross-tenant tests.
4. Configure a supported backup/WAL/PITR service or plan, then perform an isolated restore with measured target RPO/RTO and an independent witness.
5. Verify Render service configuration and deployment health in the confirmed workspace; verify Vercel deployment separately. The Vercel connector is not installed in this ChatGPT session, and the Render workspace must be explicitly confirmed before inspecting or changing its resources.
6. Keep PR #58 draft and release decision NO-GO until the above evidence and independent approvals are recorded.


## Consolidated production reconciliation and tenant-isolation update — 9 December 2026

Production Neon currently records 7 EF migration IDs while the source branch contains 59 migration files (52 IDs absent from history). No applied ID is missing from source. A targeted source-to-catalog comparison of the first 30 pending migrations found 73 expected tables/columns absent. This is not a complete comparison of every pending migration's constraints, indexes, raw SQL, or data operations. The AP/AR compatibility hotfix columns exist without an EF history row, and the existing GL account requires Finance classification before the monetary-account migration default is applied. PayrollRuns is empty but has no Currency column. Do not replay the 52 pending IDs or synthesize history rows.

The updated RLS script has been rehearsed on a fresh isolated Neon branch. It enabled and forced RLS on all 131 public tables, with explicit policies on 130 and default-deny migration-history access on the remaining table. Nineteen child tables inherit parent scope; three global catalogues are read-only. A NOLOGIN/NOBYPASSRLS test role passed tenant-specific Companies/CustomerOrganisations visibility and no-context fail-closed tests. Production RLS remains disabled because the production application role `apex_app` is absent and the current Neon owner has BYPASSRLS. See [the tenant-isolation rehearsal](release-evidence/tenant-isolation-rehearsal-2026-12-09.md).

A manual snapshot was restored to an isolated branch, but no persistent-target WAL/PITR exercise, independent witness, or measured production RPO/RTO was completed. Production release remains NO-GO. The updated RLS script requires a fresh PR CI run; the prior passing run predates that change.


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


## Targeted production compatibility patch — 9 December 2026

A separate production-runtime investigation found additional absent model columns causing module API failures. The exact additive DDL was rehearsed on an isolated Neon branch and applied to the production branch. Objects added: `JournalLines.TaxCodeId`; `ArInvoices.FundCentreId` plus its index/restrictive FK; `ArInvoiceLines.CostCentreId` and `ApInvoiceLines.CostCentreId` plus indexes/restrictive FKs; `TaxCodes.EffectiveTo`; four vendor eligibility columns; `Departments.IsActive`; `PayrollRuns.Currency`; and nullable `PurchaseOrders.Currency` with its immutable-currency validation trigger.

Preflight confirmed zero existing rows in PayrollRuns, Vendors, ArInvoices, ArInvoiceLines, ApInvoiceLines, Departments, JournalLines and PurchaseOrders. The payroll currency default therefore did not reclassify existing payroll; purchase-order currency was left nullable with no default because historical contract denomination must not be inferred. Postflight confirmed all listed columns/defaults/nullability, the three restrictive FKs, and the purchase-order trigger. No business records or credentials were changed.

**Migration history was deliberately not advanced for these operations.** Production still has an unreconciled migration backlog, so the compatibility DDL must be incorporated into the operation-level schema/history reconciliation before any future automated EF migration run. Do not blindly replay the corresponding source migrations against production: some operations in those migration files may already have been applied manually, and other operations in the same migration may still be absent. The production audit records the complete list and the precise evidence. This targeted repair does not close the broader schema drift or release gate.
