# Migration integrity and tenant-filter audit

**Audit baseline:** `main` commit `bb6de3db12a4b91c48e1d3e5089df4df360926ff`  
**Scope:** EF Core migration review, PostgreSQL trigger handling, payroll currency defaults, and the JournalEntry/JournalLine query-filter relationship.

## Findings and disposition

### IPSAS 24 budget actuals FX provenance backfill

The FX provenance migration backfills `SourceAmount`, `ExchangeRateDate`, `ExchangeRateSource`, and `ExchangeRateSourceReference` on existing `PublicSectorBudgetExecutionActuals` rows. That table has an immutability trigger named `trg_budget_execution_actual_immutable`.

The migration now disables only that named trigger, performs the backfill, and re-enables the same trigger inside one PostgreSQL `DO` statement. A nested PL/pgSQL exception block makes the update atomic; if it fails, the exception propagates and the enclosing `DO` statement rolls back its trigger DDL as well. This avoids disabling unrelated user triggers and avoids leaving the immutability guard disabled when the statement is run without an outer migration transaction.

The branch CI migration job completed successfully: EF model/migration drift check passed and the complete migration chain applied to a clean PostgreSQL database. The backend CI job, including PostgreSQL integration tests, also passed. The documentation-only follow-up run [#48267174107](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48267174107) passed all three jobs. The subsequent run [#48268648241](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48268648241) also passed all three jobs after adding the read-only payroll audit to CI. The audit executed successfully in a read-only transaction against the clean CI database: `PayrollRuns.Currency` was `text NOT NULL DEFAULT 'USD'`, the table contained 0 rows, and both payroll migration IDs were recorded as applied. This is clean-install verification only; it is not evidence about staging or production payroll data. The operator generated the EF SQL script from `20261124084104_ControlsAndAutomation` through `20261202210000_AddCommitmentLedgerEntries` and inspected the payroll and FX sections. The script confirms that the first payroll migration adds `Currency` as `NOT NULL DEFAULT 'USD'`, and the follow-up executes `UPDATE "PayrollRuns" SET "Currency" = 'USD' WHERE "Currency" IS NULL` before enforcing `NOT NULL`. This is not approved for blind application to populated databases. The FX section disables and re-enables only `trg_budget_execution_actual_immutable` around the provenance update. No production or existing local database migration was applied as part of this source change.

### Payroll currency default and follow-up migration

`20261127220000_AddPayrollRunCurrency` adds `PayrollRuns.Currency` as non-nullable with a `USD` default. On a database containing historical payroll rows, PostgreSQL assigns that default to existing rows. This is a business-data assumption and must not be treated as proof that historical payroll was denominated in USD.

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

Capture the output securely for the release record. Do not paste connection strings, passwords, or secret-bearing environment values into chat, logs, or repository files. Use [the payroll-currency release evidence record](release-evidence/payroll-currency-audit-record.md) to document the aggregate results, authoritative historical-currency reconciliation, backup/restore evidence, and named approvals separately for each persistent environment. Store completed records only in the organisation's approved restricted evidence store; do not commit populated records to this repository. If a target has existing payroll rows with a USD default but no authoritative evidence of their historical currency, stop and resolve the currency from approved source records before migration approval. Do not infer historical currency from current employee settings.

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
| Generated SQL operator review | Completed: payroll USD default/backfill risk confirmed; FX trigger scope reviewed |
| Persistent database migration | Not performed |
