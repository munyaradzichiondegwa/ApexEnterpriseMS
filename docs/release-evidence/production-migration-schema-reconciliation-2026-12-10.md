# Production Migration and Schema Reconciliation — 2026-12-10

## Scope and safety

This is a read-only assessment of the production Neon database and the current `main` EF Core migration directory after merge commit `95baeb3ab38a36ed29d082262145b66d66520246`.

No production schema, data, migration-history, role, password, or RLS settings were changed during this assessment. RLS activation remains intentionally deferred until schema and policy parity are established.

## Deployment verification

- Render service: `ApexEnterpriseMS`
- Deployed commit: `95baeb3ab38a36ed29d082262145b66d66520246`
- Render deploy: `dep-dcddhje7bikc73c3ahd0`
- Render deploy status: `live` / succeeded
- Health path: `/health/ready`
- Render application logs record repeated HTTP 200 responses from `/health/ready`, as well as HTTP 200 responses from dashboard, income statement, balance sheet, general ledger, AR invoices, AR customers, and AR ageing endpoints.

The PostgreSQL URI normalisation fix is therefore deployed and the service is serving requests successfully.

## Database observations

Read-only catalog queries against the production Neon branch reported:

- 60 EF Core migration source files in the repository.
- 10 rows in `__EFMigrationsHistory`.
- 50 repository migration IDs are not recorded in the production migration history.
- 132 public base tables, including `__EFMigrationsHistory`.
- 0 public tables with RLS enabled; 0 with FORCE ROW LEVEL SECURITY.
- 0 public RLS policies.
- 6 non-internal public triggers, 5 public routines, and 0 public views.
- 4 Customer Organisations.
- 4 Companies with non-null TenantId; 0 Companies without TenantId.

The 50 missing migration-history entries must not be interpreted as 50 unapplied migrations. A targeted comparison confirms mixed drift: some changes from unrecorded migrations are already present, while other expected objects are absent.

### Confirmed mixed-drift examples

| Migration effect | Production observation | Assessment |
|---|---|---|
| `PayrollRuns.Currency` | Present, NOT NULL, default USD | Effect present although migration ID is absent. Verify provenance and historical values before any history repair. |
| `TaxCodes.EffectiveTo` | Present, nullable timestamptz | Effect present although migration ID is absent. |
| Vendor eligibility columns | `IsBlacklisted`, `BlacklistedReason`, `TaxClearanceValidTo`, `RegistrationValidTo` present | Effects present although migration ID is absent. |
| `PurchaseOrders.Currency` | Present | Effect present although migration ID is absent. |
| `WorkflowApprovals.CompanyId` | Absent | Expected migration effect is absent. |
| `ExchangeRates.RateSource`, `SourceReference` | Absent | Expected provenance columns are absent. |
| `TenantLifecycleJobs.DispatchAttempts` | Absent | Expected dispatch-attempt column is absent. |
| Public-sector budget version/reconciliation tables | Absent | The sampled IPSAS 24 budget comparison migration has not materialised its expected tables. |
| Public-sector cash-period attestation table | Absent | The sampled attestation migration has not materialised its expected table. |
| Public-sector bank statement import table | Absent | Expected table absent. |
| Zimbabwe DSWT withholding register table | Absent | Expected table absent. |
| Commitment ledger entries table | Absent | Expected table absent. |
| IFRS 18 expense disclosure snapshot table | Absent | Expected table absent. |

## Critical interpretation

The current state is neither a clean database at the repository migration head nor a simple database missing every migration after a particular point. Some migration effects exist without corresponding history entries, while other effects are absent. This is consistent with schema changes having been applied through a mixture of migration execution and other deployment/manual paths, but the exact provenance is not established by catalog inspection alone.

Do not:

1. Insert all missing IDs into `__EFMigrationsHistory`.
2. Run the full migration chain against production.
3. Enable RLS or FORCE RLS on production.
4. Drop, recreate, or rename production objects to make them resemble the model snapshot.
5. Infer payroll currency or other business data from defaults.

## Required reconciliation procedure

1. Freeze production DDL and migration execution while the assessment is in progress.
2. Export the complete production schema definition (tables, columns, types, defaults, constraints, indexes, foreign keys, triggers, functions, views, grants, policies, and ownership) without exporting secrets or business row data.
3. Generate the exact SQL scripts for each missing migration from the current repository at the reviewed commit.
4. Compare each migration's Up operations against the live schema, recording each operation as:
   - already present and equivalent;
   - present but divergent;
   - absent and safe to apply;
   - blocked pending data/business-owner decision;
   - superseded by a later migration or model change.
5. Inspect row-level preconditions for every data migration using read-only aggregate queries. Do not print personal or financial row values.
6. Build an idempotent reconciliation migration/script only for verified differences, with explicit preconditions, transaction boundaries, rollback limits, and postconditions.
7. Restore a production-like isolated Neon branch and test both:
   - clean installation from the repository's migration chain;
   - reconciliation from a schema clone of production.
8. Verify EF model/migration snapshot parity, application startup, API workflows, tenant-scoped access, least-privilege role behaviour, backup/restore, and rollback.
9. Only after independent review and evidence sign-off, schedule a controlled production change window.
10. Enable RLS in a separate, gated change only after every tenant-owned table has an audited policy, all child tables inherit the correct parent scope, runtime roles cannot bypass policies, and cross-tenant negative tests pass.

## Immediate next technical work

- Obtain a complete schema-only snapshot and preserve it as an immutable review artifact.
- Build an automated migration-operation inventory from all 60 migration source files.
- Map every operation to live catalog state, including same-timestamp migrations with distinct IDs.
- Investigate why several later effects are present while their migration IDs are absent.
- Resolve missing objects and any data-dependent blockers on an isolated branch before generating production SQL.

## Current decision

**Production service: live and health checks passing.**

**Production migration/schema parity: not established.**

**Production RLS: intentionally not enabled.**

**Production database writes for this workstream: none.**
