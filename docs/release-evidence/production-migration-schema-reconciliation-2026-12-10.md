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

- 63 EF Core migration source files in the repository, containing **64 distinct migration IDs** (one source file defines two migration classes).
- 10 rows in `__EFMigrationsHistory`.
- **54 of the 64 migration IDs** are not recorded in the production migration history.
- 132 public tables, including `__EFMigrationsHistory`; 1,857 columns; 1,310 constraints; and 240 indexes.
- 0 public tables with RLS enabled; 0 with FORCE ROW LEVEL SECURITY; 0 public RLS policies.
- 6 non-internal public triggers, 5 public routines, and 0 public views.
- All 132 public tables are owned by `neondb_owner`.
- The `apex_app` runtime role is not superuser, does not have `BYPASSRLS`, and does not own the tables; however, it has 528 table privilege grants: SELECT, INSERT, UPDATE, and DELETE on every one of the 132 public tables, including four grants on `__EFMigrationsHistory`.
- 4 Customer Organisations.
- 4 Companies with non-null TenantId; 0 Companies without TenantId.

The 53 missing migration-history entries must not be interpreted as 52 unapplied migrations. A targeted comparison confirms mixed drift: some changes from unrecorded migrations are already present, while other expected objects are absent.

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


## Immutable schema evidence and source inventory

- Full schema-only catalog snapshot: [`production-schema-snapshot-2026-12-10.json`](production-schema-snapshot-2026-12-10.json). It contains relation ownership and RLS flags, all public column definitions/defaults, constraints, indexes, non-internal triggers, routine signatures, policies, and table grants. It contains no business-row exports or credential values.
- Migration operation inventory: [`migration-operation-inventory-2026-12-11.json`](migration-operation-inventory-2026-12-11.json). It enumerates all 64 migration IDs, source file paths and SHAs, Up-operation counts, and referenced identifiers. Same-timestamp migrations are retained as separate IDs; specifically, there are two at `20261128120000`, two at `20261128340000`, and three at `20261128350000`.

## Aggregate data preconditions (read-only)

The following checks returned aggregate results only; no business row values were retrieved:

| Precondition | Result | Meaning |
|---|---:|---|
| Duplicate AccountingPeriods company/year/period groups | 0 | No duplicate groups block the corresponding unique index. |
| Duplicate JournalEntries reversal references | 0 | No duplicate groups block the reversal unique index. |
| Duplicate IntercompanyTransactions source invoice references | 0 | No duplicate groups block the source-invoice unique index. |
| Invalid JournalLines amounts or exchange rates | 0 | No sampled hardening violations block the two check constraints. |
| PayrollRuns rows / missing currency rows | 0 / 0 | No current payroll rows need historical currency remediation; the column itself is already present with NOT NULL and default USD. This does not establish the provenance or correctness of that default for future payroll. |
| Companies / assigned TenantId / distinct TenantId | 4 / 4 / 4 | The four companies remain assigned to four distinct tenants. |

The `Commitments.RealisedAmount` column is absent in production. The corresponding migration adds a non-null amount with a zero default and a range constraint. It is not classified safe to apply until existing commitments and historical realisation evidence have been reconciled; a default must not be mistaken for evidence that no commitment has been realised.

## Runtime database privilege and tenant-isolation finding

The current production catalog has no database-enforced row-level tenant isolation. In addition, `apex_app` has full table-level CRUD grants across all 132 public tables, including the EF migration-history table. Although the role is not a superuser and does not bypass RLS, these grants make the absence of RLS material: application-level filters are the only tenant boundary at the database layer. Do not enable RLS as a blanket operation. First inventory every tenant-owned table, define parent-inherited policies for child tables, explicitly separate global/platform catalogues, reduce runtime grants, and prove cross-tenant denial with negative tests.


### Expanded operation-level comparisons

The following exact catalog checks were run after the initial sample:

| Migration effect | Production schema | Classification |
|---|---|---|
| `Departments.IsActive` | Present | Effect already present; migration ID absent. Provenance remains unknown. |
| `GlAccounts.IsMonetary` | Present | Effect present; its migration ID is recorded. |
| `PayrollRuns.Currency` | Present, NOT NULL, default `USD` | Effects of the add/require-currency migrations are present, but both migration IDs are absent. No payroll rows currently exist. |
| `TaxCodes.EffectiveTo` | Present | Effect already present; migration ID absent. |
| Vendor eligibility columns | All four present | Effect already present; migration ID absent. |
| AR/AP tax posting account columns | Present | Effect already present; `PersistArApTaxPostingAccounts` ID absent. |
| `PurchaseOrders.Currency` | Present | Effect already present; migration ID absent. |
| `Commitments.RealisedAmount` and its check constraint | Absent | Migration effect absent. Production `Commitments` currently has zero rows. |
| `WorkflowApprovals.CompanyId` | Absent | Migration effect absent. Both `WorkflowApprovals` and `WorkflowRequests` currently have zero rows. |
| `WorkflowRequests.Amount` / `FundCentreId` | Both absent | Migration effects absent; `WorkflowRequests` and `FundCentres` currently have zero rows. |
| `ExchangeRates.RateSource` / `SourceReference` | Both absent | Migration effects absent; `ExchangeRates` currently has zero rows. |
| `TenantLifecycleJobs.DispatchAttempts` | Absent | Migration effect absent; `TenantLifecycleJobs` currently has zero rows. |
| IFRS 18 snapshot guard function / trigger | Both absent | Migration effect absent on production. |
| ECOT revenue table and renamed index | Table and both old/new index names absent | The index-rename migration cannot be applied until its prerequisite ECOT table/index exists. |

The zero-row findings are aggregate counts only. They support safe rehearsal of the specified default/backfill operations on an isolated clone; they do not grant authority to write to production or to mark migration IDs as applied.







### IPSAS 24 expected-source register attestation rehearsal

The `20261128130000_AddIpsas24SourceRegisterAttestation` effect was rehearsed after the budget-version and expected-source foundations.

Verified:
- Attestation table, positive expected-source-count check, budget-version FK, and both supporting indexes.
- Append-only attestation trigger and controlled Draft → PendingCertification → Certified/Rejected transition.
- Register-freeze trigger on expected-source inserts after a matching company/budget-version register has been certified.
- Rollback-only lifecycle test successfully created and advanced a source and attestation, confirmed a certified register blocks a subsequent source insert, and confirmed an attestation cannot be deleted.
- All test budget-version, expected-source and attestation fixtures were absent after rollback.

This verifies the register certification freeze as well as the attestation lifecycle on the rehearsal clone. It does not yet test the complete cash-source reconciliation lifecycle against real application services or tenant RLS, which remains a separate gate.

### IPSAS 24 record-level reconciliation rehearsal

The `20261128120000_AddIpsas24RecordReconciliation` effect was rehearsed after the expected-source, submission and budget-execution-actual foundations:

- Added all six `RecordLevel*` columns to cash-source submissions, with `RecordLevelStatus` defaulting to `NotStarted`.
- Created `PublicSectorCashSourceReconciliationLines` with source-amount and allocation/exclusion consistency checks, restrictive FKs to cash-source submissions and budget execution actuals, and the four source/actual/exclusion indexes.
- Replaced the cash-source submission guard with the migration's record-level-aware transition logic.
- Created the append-only reconciliation-line guard, which requires the parent submission to be in `Reviewed` status and record-level status `NotStarted`.

Catalog checks confirmed all six added columns, five table constraints and five indexes (including the primary-key index). A rollback-only insert attempt against a non-reviewed/nonexistent parent was rejected by the append-only parent-state guard, as required. A separate amount-check behavioural test could not reach the check constraint because the parent-state trigger correctly rejected the fixture first; the check definition itself was verified in the catalog. No rows were written.

The next rehearsal step is to build a valid reviewed parent fixture and exercise record-level submission/review transitions, append-only line insertion, uniqueness, and allocation/exclusion consistency. Do not interpret the current parent-gate test as full end-to-end reconciliation acceptance.

### IPSAS 24 execution-actuals rehearsal

The `20261128040000_AddIpsas24BudgetExecutionActuals` effect was rehearsed after the budget-version and budget-version-line foundations were present on the clone.

Verified:
- All source migration columns and four restrictive foreign keys are present.
- Amount and exchange-rate positivity checks are present.
- Source uniqueness and four supporting indexes are present.
- The immutable actual-evidence trigger and function are installed.
- Rollback-only tests confirmed that non-draft insertion is rejected by the trigger and negative amounts are rejected by the check constraint.
- No test rows remained after rollback.

The subsequent `20261202110000_LinkIpsas24CashbookReversals` migration is intentionally not rehearsed yet: it adds a FK to `ExternalCashbookImportedTransactions`, which must first be created and verified by the external cashbook import migration. The execution-actuals foundation is therefore distinct from the later cashbook reversal linkage.

### IPSAS 24 expected-source register and submission rehearsal

Following the budget-version foundation, the rehearsal branch also received the source effects for `20261128090000_AddIpsas24ExpectedCashSources` and `20261128100000_AddIpsas24CashSourceSubmissions`.

Verified:
- Expected cash-source register has its budget-version FK, effective-period check, company/version/source uniqueness, and budget-version index.
- Cash-source submissions have both expected-source and budget-version restrictive FKs, period/count/currency checks, unique company/source submission, and supporting indexes.
- Both append-only workflow triggers and their PL/pgSQL functions exist.
- Rollback-only workflow tests successfully inserted valid draft fixtures, then confirmed that source identity edits, invalid draft-to-approved transitions, submission control-total edits, and submission deletion are rejected.
- Post-test aggregate counts for all temporary budget-version, expected-source and submission fixtures were zero.

This extends the rehearsal dependency chain: budget versions → expected cash-source register → cash-source submissions. Record-level reconciliation, source-register attestation, variance explanations, and cash-period attestation remain separate dependent effects and still require exact operation-by-operation review. No production changes were made.

### IPSAS 24 budget foundation rehearsal

On the isolated production-clone rehearsal branch, the source effects for `20261128020000_AddPublicSectorBudgetAllocations` and `20261128030000_AddIpsas24BudgetComparison` were rehearsed in dependency order.

Created and catalog-verified:

- `PublicSectorBudgetAllocations`, including CostCentre, FundCentre and GL Account foreign keys, amount check, dimension-specific partial unique indexes, and supporting indexes.
- `PublicSectorBudgetVersions`, including period and positive version-sequence checks and company/year/kind/version uniqueness.
- `PublicSectorBudgetReconciliations`, including the non-zero statement reconciliation check and unique description key.
- `PublicSectorBudgetVersionLines`, including budget-version cascade, FundCentre/GL Account/CostCentre restrictive FKs, non-negative amount check, unique line number and supporting indexes.

All 16 DDL statements completed on the rehearsal branch. Catalog inspection confirmed the expected constraints and indexes for all four tables. Rollback-only behavioural checks confirmed that invalid budget periods, zero allocation amounts and negative budget-line amounts are rejected. Post-test aggregate counts for all four tables remained zero.

This proves the foundation DDL and selected constraints work against the production clone; it does not prove full application-level IPSAS workflows or tenant isolation. The budget execution actuals, expected cash-source register, submissions, reconciliation, attestation and reversal-link migrations remain separate dependent steps. In particular, the reversal-link migration must wait for the external cashbook transaction table.

### Additional isolated rehearsal: Zimbabwe DSWT withholding register

On `apexerp-migration-parity-rehearsal-20261210` only, the `20261128280000_AddZimbabweDswtWithholdingRegister` schema effect was rehearsed from its migration source:

- Created `ZimbabweDswtWithholdingRecords` with the source migration's full column set and types.
- Verified the primary key, both check constraints, unique company/payment-reference index, and company/tax-period/status index.
- Executed rollback-only behavioural checks: a zero withholding rate was rejected by the amount constraint; a duplicate company/payment reference was rejected by the unique index.
- Confirmed the test rows were absent after rollback.

The migration itself has no FK to `ApPayments`; `ApPaymentId` is nullable and remains a reference identifier rather than a database-enforced relationship in this migration. Do not silently add an FK during reconciliation; that would be a separate schema change requiring model and domain review.

The rehearsal branch still contains no production migration-history insertions. DSWT is classified as a source-schema effect absent in production and safe to rehearse structurally; its production application remains gated by the full dependency and tenant-policy review.

### Isolated production-clone rehearsal

A fresh Neon child branch was created from the production branch at the current audit point:

- Branch: `apexerp-migration-parity-rehearsal-20261210`
- Branch ID: `br-lingering-water-adoiupss`
- Parent: production branch `br-broad-butterfly-adcwvczy`

On that child branch only, the following six missing migration effects were rehearsed using the repository definitions:

1. Commitment realisation amount and range check.
2. Workflow approval company scope, including parent-company backfill, NOT NULL enforcement, index, and FK.
3. Workflow request amount and fund-centre fields, index, and FK.
4. Exchange-rate provenance columns.
5. Tenant lifecycle dispatch-attempt counter.
6. IFRS 18 expense-disclosure snapshot immutability function and trigger.

All 14 DDL/DML statements in the first five effects completed, and catalog verification confirmed the expected columns, defaults, nullability, check constraint, and foreign keys. The IFRS 18 guard function and trigger were created and verified. A rollback-only trigger test confirmed that attempted update and delete operations against a protected snapshot key raise the expected check violation; the temporary test row was rolled back and the post-test count was zero.

No migration-history rows were inserted on the rehearsal branch. No production DDL, DML, migration history, role grants, passwords, or RLS settings were changed. The rehearsal branch is intentionally retained for the next comparison pass; it is not a production deployment.


## Reconciliation classification status

The complete migration-ID and operation inventory is now committed, and the production catalog snapshot is preserved. Targeted object comparisons establish both present-without-history effects and absent effects, but they do not yet establish equivalence for every operation. No migration is authorised for production application or history repair at this stage. The next audit pass must compare each operation's exact definition (including defaults, nullability, indexes, FK actions, check expressions, and raw SQL) against the snapshot, then run aggregate row preconditions for each proposed change on an isolated production clone.



### Definition-level checks for present effects

For the following migration effects, production column type, nullability, default, and (where applicable) guard objects were compared with the repository migration definitions:

- `Departments.IsActive`: boolean, NOT NULL, default `true`; present although its migration ID is unrecorded.
- `PayrollRuns.Currency`: text, NOT NULL, default `USD`; present. Both add-currency and require-currency migration IDs are unrecorded, and there are currently no payroll-run rows.
- `TaxCodes.EffectiveTo`: nullable timestamptz; present although its migration ID is unrecorded.
- Vendor eligibility fields: `IsBlacklisted` boolean NOT NULL default `false`; reason and validity-end fields nullable; present although the migration ID is unrecorded.
- AR/AP tax posting fields: all three account IDs are nullable UUIDs; present although the migration ID is unrecorded.
- `PurchaseOrders.Currency`: nullable `varchar(3)`; present. The corresponding `fn_guard_purchase_order_currency` function and `TR_PurchaseOrders_CurrencyImmutable` trigger are also present, matching the migration's complete effect despite its ID being unrecorded.
- `GlAccounts.IsMonetary`: boolean NOT NULL default `false`; present and its migration ID is recorded.

These are **effect-present/history-unrecorded** cases, not permission to insert migration-history rows. The audit has not yet established who applied each effect or whether every related model/snapshot detail is equivalent.

### Broader public-sector and statutory object presence

A catalog existence pass across the public-sector, Zimbabwe statutory, and lifecycle migrations found these expected objects absent from production:

- IPSAS 24: `PublicSectorBudgetAllocations`, `PublicSectorBudgetVersions`, `PublicSectorBudgetReconciliations`, `PublicSectorBudgetVersionLines`, `PublicSectorBudgetExecutionActuals`, `PublicSectorCashPeriodAttestations`, `PublicSectorExpectedCashSources`, `PublicSectorCashSourceSubmissions`, `PublicSectorCashSourceReconciliationLines`, `PublicSectorExpectedCashSourceRegisterAttestations`, `PublicSectorBudgetVarianceExplanations`, and the modified-cash recognition policy, mapping, and ledger-event tables.
- Bank statement ingestion: `BankStatementImportBatches` and `BankStatementImportedTransactions`.
- Zimbabwe DSWT: `ZimbabweDswtWithholdingRecords` and `ZimbabweDswtFilings`.
- External cashbook ingestion: `ExternalCashbookImportBatches`, `ExternalCashbookImportedTransactions`, and `ExternalCashbookTransferPairs`.
- Zimbabwe electronic commerce tax: `ZimbabweElectronicCommerceOperators`, `ZimbabweElectronicCommerceRevenueRecords`, and `ZimbabweElectronicCommerceFilings`.
- Other: `PublicSectorGoodsReceiptAcceptances` and `CommitmentLedgerEntries`.

`ProcurementLifecycleEvents` is present and its migration ID is recorded. The absence of the upstream IPSAS budget-version and execution-actual tables blocks dependent migrations such as budget execution, cash-period attestation, cashbook reversals, and related reconciliation/index changes. The absence of the ECOT revenue table blocks its index-rename migration. The bank-provider authentication and external-cashbook transfer migrations likewise depend on their missing source tables.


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
- Build an automated migration-operation inventory from all 63 migration source files.
- Map every operation to live catalog state, including same-timestamp migrations with distinct IDs.
- Investigate why several later effects are present while their migration IDs are absent.
- Resolve missing objects and any data-dependent blockers on an isolated branch before generating production SQL.

## Current decision

**Production service: live and health checks passing.**

**Production migration/schema parity: not established.**

**Production RLS: intentionally not enabled.**

**Production database writes for this workstream: none.**


### Additional isolated rehearsal: bank statement and external cashbook ingestion

The migration effects below were rehearsed on the isolated Neon child branch `br-lingering-water-adoiupss`, using the current `main` migration source definitions. No production DDL, DML, migration-history, grants, credentials, or RLS settings were changed.

**Bank statement ingestion — `20261128270000_AddIpsas24BankStatementImports`**

- Created `BankStatementImportBatches` and `BankStatementImportedTransactions` with the migration's columns, check constraints, restrictive foreign keys to bank accounts/bank transactions, unique statement and transaction identity indexes, fingerprint uniqueness, one-to-one matched-bank-transaction index, and supporting indexes.
- A rollback-only behavioural test created a temporary bank-account parent and valid import batch/transaction, then confirmed rejection of a zero-value transaction, a duplicate transaction fingerprint, and an invalid statement period.
- The temporary bank account, batch, and transaction were rolled back. This validates selected schema constraints and indexes; it does not validate parser behaviour, file storage, authentication workflow, completeness certification, or live bank matching through application services.

**External cashbook ingestion — `20261128330000_AddIpsas24ExternalCashbookImports`**

- Created `ExternalCashbookImportBatches` and `ExternalCashbookImportedTransactions` with the migration's initial columns, checks, restrictive FKs to batch/bank transaction/AR receipt/AP payment, unique source identity and fingerprint indexes, unique matching indexes, and supporting indexes.
- Installed the migration's immutable-source trigger functions and triggers for batch envelopes and imported transaction rows.
- A rollback-only behavioural test inserted a valid draft batch and transaction, then confirmed that source-envelope edits, source-row edits, and deletion of either the batch or transaction are rejected by the triggers.
- The test intentionally raised a final rollback marker after all assertions. Post-test counts for both tables were zero.

**Post-rehearsal verification**

- Clone counts: 0 temporary bank accounts, 0 bank import batches, 0 bank imported transactions, 0 external cashbook batches, and 0 external cashbook transactions.
- Production recheck: `__EFMigrationsHistory` remains at 10 rows; public RLS policies remain 0; all four newly rehearsed bank/external-cashbook tables remain absent from production.
- No migration IDs were inserted into either database's migration history.

**Known limits and dependencies**

- The bank-statement migration's structural and selected constraint tests passed, but the clone had no pre-existing bank accounts or bank transactions; the test therefore used a temporary bank-account parent and did not exercise matched-bank-transaction linkage.
- The external-cashbook test covered the base import schema and immutable evidence triggers only. Later source-registration, provider-authentication, cashbook transfer-pair, reversal-link, and record-level reconciliation migrations remain separate dependent operations and must be reviewed/rehearsed in order. In particular, `20261202110000_LinkIpsas24CashbookReversals` must remain deferred until all external-cashbook columns and referenced source objects required by its trigger are present.
- These clone tests do not establish tenant RLS or production migration parity. The production reconciliation gate remains open.


### Additional isolated rehearsal: governed external cashbook source registration

The `20261128340000_GovernExternalCashbookSourceRegistration` effect was rehearsed on the isolated Neon clone after the expected-cash-source register and base external-cashbook import tables existed.

Applied and catalog-verified:

- Twelve external source governance columns on `PublicSectorExpectedCashSources`, including source-system/ledger/account identity, currency and balance convention, source-owner details, authority evidence, and independent review fields. `SourceOwnerAuthorityReviewStatus` has the migration default `NotRequired`.
- The migration's revised `apex_guard_expected_cash_source()` function, restricting source-owner authority review changes to the independent `PendingApproval` → `Approved` decision for an ExternalCashbook source.
- `CK_ExpectedCashSource_ExternalRegistration`, requiring complete external source identity and owner evidence, and documentary authority review before an external cash source can be approved.
- `ExpectedCashSourceId` and `SourceLedgerIdentifier` on `ExternalCashbookImportBatches`, with the migration's empty-string default for the ledger identifier.
- Both expected-source indexes, the restrictive FK to `PublicSectorExpectedCashSources`, and the approved-register immutability function/trigger.

Catalog inspection confirmed the new columns, check constraint, indexes, FK, and trigger/function definitions. The expected-source table and external-cashbook tables had no existing rehearsal rows, so the new external-registration check and approval transition have not yet been exercised with a complete valid source-register/workflow fixture. That behavioural test remains outstanding; catalog presence alone is not treated as lifecycle acceptance.

The same clone remains free of temporary bank/cashbook import rows. Production was rechecked after the preceding bank/cashbook rehearsals and still has 10 migration-history rows, zero public RLS policies, and none of the four rehearsed bank/cashbook tables. No production changes or migration-history insertions were made.


### Additional isolated rehearsals: provider-authenticated bank statements and cashbook transfer pairs

**Provider-authenticated bank statement metadata — `20261128350000_AddBankStatementProviderAuthenticationMetadata`**

- Added nullable `AuthenticationProviderCode` and `ProviderVerifiedSha256` to `BankStatementImportBatches`.
- Replaced the authentication check constraint with the migration definition. The revised rule distinguishes manual authentication from provider methods and requires a non-empty provider code plus a provider-verified SHA-256 equal to the original statement hash for provider-authenticated statuses.
- DDL completed on the clone. The import-batch table had no rows, so provider/manual authentication lifecycle behaviour has not yet been exercised with persisted evidence or a provider integration. This is schema rehearsal only.

**External cashbook transfer-pair controls — `20261128350000_AddIpsas24CashbookTransferPairs`**

- Created `ExternalCashbookTransferPairs` with the migration's decision and identity checks and restrictive FKs to both imported cashbook legs and the workflow request.
- Created all seven supporting/unique indexes, including active-pair uniqueness for each leg and transfer reference.
- Installed the four migration-defined guard functions and triggers: transfer-pair proposal/decision guard, approved-pair source-row guard, budget-actual exclusion guard, and record-level cash-source reconciliation guard.
- Verified the table's columns, four check constraints, three FKs, seven indexes, four functions, and four triggers in the clone catalog. Primary-key constraint names were aligned with the migration identifiers after catalog inspection.
- The transfer-pair trigger requires two independently authenticated source batches, matching transaction evidence, distinct accounts, a linked pending workflow, and independent approval. No complete two-leg/workflow fixture was created, so those end-to-end business rules remain untested. The structural objects are present; they are not being represented as fully behaviourally accepted.

**Production and fixture checks**

- Production still reports 10 migration-history rows, zero public RLS policies, and none of the bank statement, external cashbook, or transfer-pair tables.
- The rehearsal clone contains no retained bank accounts, import batches, imported transactions, or transfer-pair rows. The previous rollback-only test assertions completed before the intentional rollback marker.
- The provider-authentication and transfer-pair migrations share timestamp `20261128350000` but have distinct migration IDs and were treated as separate operations. Neither ID was inserted into migration history.

### Rehearsal inventory count clarification

The rehearsal inventory comprises **11 IPSAS 24 tables plus one Zimbabwe DSWT table (12 tables total)** from the earlier budget/source/attestation and DSWT rehearsals. The separate bank-statement and external-cashbook objects described above are additional rehearsed tables, not part of that 11-table IPSAS count.


### Additional isolated rehearsal: IPSAS 24 cashbook reversal-source linkage

The `20261202110000_LinkIpsas24CashbookReversals` migration was rehearsed only after the external-cashbook import tables, source-registration columns, provider-authentication metadata, and transfer-pair controls had been created on the isolated clone.

- Added nullable `ReversalSourceRecordId` to `PublicSectorBudgetExecutionActuals`.
- Added the restrictive FK to `ExternalCashbookImportedTransactions`.
- Added the filtered unique index so one imported reversal row cannot be consumed by multiple budget actuals.
- Replaced `apex_guard_budget_execution_actual()` with the migration's expanded reversal guard, which checks the source reversal pair, matching amount/currency/account, company and budget-period boundaries, authenticated batch identity, workflow evidence, and non-reuse of source rows.
- Catalog inspection confirmed the new column, FK, filtered unique index, and preserved budget-actual constraints/indexes.

No actual, cashbook, or workflow fixtures were created for this step. The expanded reversal trigger's positive and negative business paths remain untested end to end; this is a dependency-complete schema rehearsal only. It does not authorise production application.

Production recheck remains unchanged: 10 migration-history rows, zero public RLS policies, and no external-cashbook import tables. No production changes or history insertions were made.


### IPSAS 24 dependency correction and end-to-end record-level reconciliation test

A deeper execution-actual fixture exposed an important migration-order dependency: the final cashbook-reversal guard references fields introduced by earlier migrations that were not yet present in the rehearsal clone. The source files establish this order:

1. `20261128080000_AllowIpsas24SourceSplitAllocations` replaces the original source uniqueness index with the source-allocation index.
2. `20261128190000_AddIpsas24CertifiedActualReversals` adds `ReversalReason`, the filtered source-allocation index, the one-reversal index, and the certified-reversal guard.
3. `20261128220000_AddIpsas24CashFxProvenance` adds source amount, FX date/source/reference, inverse-rate and approver provenance fields, the ExchangeRates approval fields, historical same-currency backfill logic, and the positive source-amount check.
4. `20261202110000_LinkIpsas24CashbookReversals` adds the external cashbook reversal-source FK/index and the final guard that consumes those preceding fields.

Those prerequisite effects were then rehearsed in the clone in that order. The FX backfill ran against zero actual rows; it did not invent historical business values. The final reversal guard was reinstalled only after the referenced fields existed.

With the full prerequisite chain present, a rollback-only end-to-end record-level reconciliation test succeeded:

- Created a temporary company-matched fund centre, budget version, budget version line, expected cash source, cash-source submission, and budget execution actual.
- Advanced the expected source through Draft → PendingApproval → Approved.
- Advanced the cash-source submission through Draft → PendingReview → Reviewed.
- Inserted a valid record-level allocation line against the reviewed submission and budget actual.
- Confirmed duplicate allocation to the same actual is rejected by uniqueness enforcement.
- Confirmed reconciliation-line update and deletion are rejected by the append-only trigger.
- Advanced record-level status NotStarted → PendingReview → Reviewed.
- The test ended with an intentional rollback marker; aggregate post-test counts for all seven fixture classes were zero.

This closes the previously recorded valid-parent reconciliation test gap for the database-level lifecycle and selected uniqueness/immutability rules. It does not validate application-service orchestration, real source-provider evidence, or tenant RLS. The external-cashbook registration and transfer-pair workflows still require their own complete multi-actor workflow fixtures.


### External cashbook transfer-pair negative workflow rehearsal

A rollback-only multi-object test exercised the transfer-pair guard's independence requirement using a complete source/batch/transaction/workflow fixture:

- Created an approved ExternalCashbook expected-source registration with source-system, ledger/account, currency convention, source-owner and authority evidence fields supplied at initial insert. This confirmed the registration identity must be complete at creation; the immutable-source guard prevents filling those identity fields later.
- Created two distinct, balanced, authenticated cashbook batch envelopes, one outgoing and one incoming transaction, and linked each batch to an approved import workflow.
- Created a pending transfer-pair workflow and attempted to propose the exact two-leg transfer.
- The database rejected the proposal because each source batch's uploader and independent authenticator were the same user. This is the intended segregation-of-duties denial.
- The entire fixture was rolled back. Aggregate counts for the expected source, both source batches, both transaction rows, transfer pair, workflow requests, and workflow approvals were all zero afterward.

A positive multi-actor approval path cannot yet be tested with the existing clone user population: there is exactly one active user per company, while the transfer workflow requires distinct source uploaders, independent authenticators, and a proposer/approver who are not those actors. No artificial users or credentials were created. The positive workflow remains blocked on an authorised test identity set; the negative self-authentication guard is verified.

Production recheck after this test: migration history remains 10 rows, public RLS policies remain zero, and all five bank/external-cashbook rehearsal tables remain absent. No production changes or migration-history insertions were made.


### Additional isolated rehearsals: Zimbabwe DSWT filing, ECOT workflow, and AP payment reference

**AP payment bank reference — `20261128310000_AddApPaymentBankReference`**

- Added nullable text `ApPayments.BankReference` on the rehearsal clone.
- The column is absent from production and is classified as an absent, nullable additive effect. No AP payment rows or values were changed.

**Zimbabwe taxpayer TIN — `20261128320000_AddZimbabweTaxpayerTin`**

- `Companies.ZimbabweTaxpayerTin` is already present on both the rehearsal clone and production.
- Production has only 10 migration-history rows; the exact TIN migration ID is not assumed applied merely because the column exists. This is an effect-present/history-provenance case, not a reason to re-add the column or record the migration ID.

**Zimbabwe DSWT filing workflow — `20261128330000_AddZimbabweDswtFilingWorkflow`**

- Created `ZimbabweDswtFilings` with the migration's return identity, taxpayer, amounts, payload/hash, submission, acknowledgement, and payment-evidence fields.
- Verified the tax-period/version, non-negative amount/count, and SHA-256/idempotency-key checks, plus the three unique indexes for company-period-version, idempotency key, and optional submission reference.
- Rollback-only tests accepted a valid filing and rejected a filing with invalid period, amounts, and hash. No test rows remained.

**Zimbabwe electronic-commerce tax workflow — `20261128340000_AddZimbabweElectronicCommerceTaxWorkflow`**

- Created the operator, revenue-record, and filing tables with their source migration columns, restrictive operator/reversal FKs, amount/tax-rate/period/legacy-treatment checks, and unique/indexed source, reversal, period/version, and idempotency identities.
- Applied `20261128350000_AlignEcotRevenueStatusIndex` after table creation, renaming the revenue period/status index to the final model name.
- Rollback-only tests accepted a valid foreign operator and revenue record, rejected an unsupported tax rate, accepted a valid quarterly filing, and rejected a duplicate filing idempotency key.
- All ECOT and DSWT filing test rows were absent after rollback.

**Other public-sector goods-receipt acceptance**

- `PublicSectorGoodsReceiptAcceptances` already exists on the rehearsal clone with the expected positive-quantity/evidence check, restrictive GoodsReceiptLine FK, unique company/line index, and supporting index. No additional DDL was applied for this table in this pass.
- Its table is still absent from the production catalog in the prior production object-presence inventory; production application remains gated.

Production recheck after these rehearsals: `Companies.ZimbabweTaxpayerTin` is present; `ApPayments.BankReference` is absent; migration history remains 10 rows; public RLS policies remain zero. No production DDL/DML or history changes were made.


### Additional isolated rehearsal: append-only commitment subledger

The `20261202210000_AddCommitmentLedgerEntries` migration was rehearsed after the commitment realisation column was present on the clone.

- Created `CommitmentLedgerEntries` with the source migration's amount check, restrictive commitment FK, commitment lookup index, and unique company/commitment/sequence index.
- Installed the append-only UPDATE/DELETE guard, statement-level TRUNCATE guard, and tenant/aggregate reconciliation insert guard.
- The migration's legacy opening-balance backfill ran against zero commitments on the clone and inserted zero rows. No historic amount or actor was invented.
- A rollback-only test created a temporary commitment, confirmed an inconsistent opening-balance ledger entry was rejected, accepted a correctly reconciled first `Created` event, and confirmed update, delete, and truncate were blocked. An adjustment inconsistent with the commitment aggregate was also rejected.
- The test ended with an intentional rollback marker; post-test counts were zero commitments and zero ledger entries.

Production currently has zero commitments, but it does not have `Commitments.RealisedAmount` or `CommitmentLedgerEntries`. The ledger migration cannot be applied independently of the prerequisite commitment-realisation migration. The zero-row aggregate observation supports further clone rehearsal, not automatic production history repair or immediate production application. Production remains unchanged with 10 migration-history rows and zero public RLS policies.


### Additional isolated rehearsal: IPSAS 24 modified-cash recognition policy and ledger schema

The `20261128260000_AddIpsas24ModifiedCashRecognition` migration was rehearsed after the budget-version, budget-version-line, commitment-realisation, and commitment-ledger foundations existed on the clone.

Created and catalog-verified:

- `ModifiedCashRecognitionPolicies`: effective/reporting period checks, non-negative recognition window, positive version, restrictive budget-version FK, unique company/version identity, and supporting index.
- `ModifiedCashRecognitionMappings`: restrictive policy and budget-version-line FKs, unique company/policy/source-event-kind mapping, and supporting indexes.
- `ModifiedCashRecognitionLedgerEvents`: positive amount check, restrictive policy/commitment/self-reversal FKs, unique source-event identity, one-reversal filtered unique index, and commitment/status/date plus FK indexes.

Rollback-only tests accepted a valid policy, rejected a negative post-period recognition window, and rejected a duplicate policy version. All temporary policy and budget-version fixtures were rolled back. The migration defines no lifecycle trigger in this file, so application workflow, certification, and append-only behaviour must be verified in the service/domain layer or by later migrations; the table DDL test does not imply those controls exist.

Production recheck: all three modified-cash tables and the commitment ledger table remain absent; the production Commitments table has zero rows and lacks the prerequisite `RealisedAmount` column. Production migration history remains 10 rows and public RLS policies remain zero. No production changes were made.


### Targeted reconciliation: workflow scope, master-data defaults, PO currency and IFRS 18 snapshot immutability

The next comparison covered low-volume additive migrations whose schema effects can be checked without touching production:

- **Commitment realisation** (`20261127140000`): `Commitments.RealisedAmount` and its range check exist on the clone but not production. Production currently has zero commitment rows. This is a favourable precondition for the migration's zero default, but remains a prerequisite migration for the commitment ledger and must be included in the ordered reconciliation package.
- **Department active state** (`20261127170000`): `Departments.IsActive` is present in production; production currently has zero departments. No schema action is needed for this effect.
- **Monetary account classification** (`20261127190000`): `GlAccounts.IsMonetary` is present in production. One existing GL account is currently false. This is a business classification, not a value to infer from account code/name. Existing value is preserved; classification correctness needs accounting-owner review.
- **Workflow approval company scope** (`20261127200000`): production lacks `WorkflowApprovals.CompanyId`, its index and company FK. Production currently has zero workflow approvals and zero workflow requests, so the parent-derived backfill has no existing rows to assign. Clone contains the completed migration effect, and its FK/index are verified. The migration remains ordered after the workflow/company foundation and must be rehearsed in the final reconciliation chain.
- **Workflow request amount/fund centre** (`20261127210000`): production lacks both columns, FK and index; production currently has zero workflow requests. The clone has the two columns and fund-centre FK/index.
- **Purchase order currency** (`20261202190000`): the nullable Currency column exists in production, but the immutable-currency trigger/function is absent. Production currently has zero purchase orders, so there are no historical currencies to reconstruct or validate. The clone trigger test accepted a valid three-letter currency, rejected a lowercase code, and rejected changing a recorded currency.
- **IFRS 18 expense disclosure snapshot protection** (`20261210110000`): the append-only trigger is absent in production and present in the clone. A rollback-only clone test confirmed snapshot-keyed CompanySettings records reject both UPDATE and DELETE, while ordinary CompanySettings values remain updateable/deletable. No production CompanySettings rows were changed.
- **Public-sector goods receipt acceptance** (`20261128360000`): the table is present on the clone with the expected evidence/quantity check and unique company/receipt-line index, but absent in production. Production preconditions and the complete goods-receipt parent/line linkage still need their own controlled verification before package application.

The clone test completed with zero remaining PO or CompanySettings fixtures. Production aggregate counts were zero for Commitments, Departments, WorkflowApprovals, WorkflowRequests and PurchaseOrders; one GL account exists and has `IsMonetary=false`. No production DDL/DML was run.

### Migration inventory source-count clarification

The checked-in inventory now contains 63 distinct migration source paths and 64 migration IDs. `20261128320000_AddZimbabweTaxpayerTin.cs` intentionally contains two attributed migration classes: the taxpayer-TIN column migration and the DSWT filing workflow migration. The four additional `.Designer.cs` files are generated metadata for existing migrations, not additional Up/Down migration sources. The `20261211120000_EnforceIpsas24TaxReferentialIntegrity` source adds the 62nd migration ID; `20261211130000_EnforceInvoiceCompanyScopedReferences` adds the 63rd; `20261211160000_EnablePostgisExtension` adds the 64th. The duplicate path entry is intentional and must not be treated as a missing DSWT migration.


### Migration rollback defects corrected and rehearsed

The source review found two incorrect object names in `Down` methods:

1. `20261128060000_AddIpsas24SettlementSources` created FK `FK_ArInvoices_FundCentres_FundCentreId`, but its rollback attempted to drop `FK_ArInvoice_FundCentre`.
2. `20261128250000_ScopeBudgetReconciliations` created index `UX_PublicSectorBudgetRecon_SourceScope`, but its rollback attempted to drop `UX_PublicSectorBudgetRecon_ScopeDescription`.

Both `Down` methods have been corrected on the audit branch. The clone contained the actual Up-side objects under the names declared by the migrations. I executed both corrected rollback sequences inside isolated PL/pgSQL exception subtransactions; both sequences reached their rollback sentinels without object-not-found errors, and their DDL was rolled back so the clone remained in the forward state.

The same batch extended the clone rehearsal for IPSAS 24:

- Revenue/expense amounts and the final no-difference attestation constraint.
- Budget amendment nature check.
- Disclosure reference columns.
- Budget reconciliation source scope, statement period check and unique index.
- DSWT bank-statement linkage columns and filtered unique indexes.
- Source submission revision number, positive revision check, unique source/revision index, and revised reconciliation-actual uniqueness scope.

Behavioural checks accepted a valid no-difference attestation, rejected an all-zero reconciliation without the attestation, rejected an invalid statement period and unsupported amendment nature, and rejected duplicate source-scope reconciliation identity. Source submissions accepted revisions 1 and 2, rejected revision 0, and the duplicate revision identity was rejected. One attempted UPDATE of an existing submission revision was blocked earlier by the pre-existing immutable-submission trigger; the check constraint was therefore tested with an invalid INSERT rather than misreported as an update-path check test.

The clone's pre-existing AR/AP invoice-line CostCentreId columns, FKs and indexes were already present; they were not recreated. The ExchangeRates provenance and TenantLifecycleJobs.DispatchAttempts columns were also already present in the clone. This demonstrates why the rehearsal compares actual catalog state before applying each effect.

All behavioural fixtures used rollback-only transactions. No production schema, data, roles, history, or credentials were changed.


### Tax-allocation NULL uniqueness defect corrected

A behavioural test of `20261128240000_AddIpsas24TaxAllocationControls` exposed a PostgreSQL uniqueness gap: both the tax-account mapping and public-sector tax-budget policy unique indexes include nullable `TaxCodeId`. Under the default PostgreSQL unique-index semantics, multiple rows with NULL in that key position were accepted. This allowed duplicate `AP-WHT-PAYABLE` mapping versions and duplicate withholding budget-policy versions for the same company/version.

The correction is applied consistently on this audit branch:

- `ApexErpDbContext.cs`: both unique index definitions now carry `Npgsql:NullsDistinct = false`.
- `ApexErpDbContextModelSnapshot.cs`: both index annotations match the runtime model.
- `20261128240000_AddIpsas24TaxAllocationControls.cs`: the two unique indexes are created with PostgreSQL `NULLS NOT DISTINCT` semantics.
- `migration-operation-inventory-2026-12-11.json`: refreshed for the changed migration source and its two SQL operations.

On the clone, both indexes were rebuilt with `NULLS NOT DISTINCT`. Repeat duplicate-withholding inserts for both tables were rejected by unique-violation enforcement. Index definitions were read back from PostgreSQL and explicitly show `NULLS NOT DISTINCT`. All test inserts rolled back; all four tax-allocation tables contain zero rows.

The tax-allocation domain entities currently expose scalar IDs rather than EF navigation relationships, and this migration creates no FK constraints for the mapping's GL account/tax code or the tax component's journal/mapping/account IDs. This is recorded as a separate referential-integrity design review item; the NULL-aware uniqueness correction does not imply those relationships are FK-enforced.

Production does not contain any of the four tax-allocation tables. Production migration history remains 10 rows and public RLS policies remain zero. No production changes were made.


### Bank statement import and tax allocation rehearsal extension

**Bank statement import workflow**

The clone contains both bank-statement import tables and the provider-authentication metadata/check added by the later migration. A rollback-only fixture test verified:

- A valid draft statement batch satisfies period, original-byte length, balance equation, totals, and draft authentication-state checks.
- An inconsistent closing balance is rejected.
- A provider-authenticated batch is accepted only when the provider-verified SHA-256 matches the uploaded statement SHA-256 and required authentication evidence is present.
- A provider hash mismatch is rejected.
- A valid debit-only imported transaction is accepted.
- A duplicate company/account transaction fingerprint is rejected.
- A transaction with both debit and credit, invalid source-line number, and malformed fingerprint is rejected.

All temporary bank account, batch, and transaction records were rolled back; aggregate fixture counts returned zero.

**Tax allocation workflow**

The four tax-allocation tables and their indexes/checks were installed on the clone from the migration's source definitions. Tests accepted a valid AR VAT mapping/component, valid separate tax-budget policy, and valid invoice-line settlement allocation. They rejected invalid purpose/tax-type pairing, duplicate mapping version, invalid invoice tax kind/code/amount, separate budget treatment without a GL account, and a tax remittance allocated to a non-tax component. The additional NULL-key uniqueness defect and its correction are recorded above.

**Post-test state**

The final clone aggregate query returned zero retained records for bank accounts/batches/transactions, tax mappings, tax policies, invoice tax components, settlement allocations, budget reconciliations, budget-version fixtures, source/submission fixtures, and DSWT reconciliation fixtures.

Production recheck: migration history remains 10 rows; public RLS policies remain zero; bank statement import and tax allocation rehearsal tables remain absent. No production DDL or DML was performed.


### Production data-precondition refresh for additive migrations

A read-only aggregate query on production confirms these tables currently contain zero rows: PayrollRuns, TaxCodes, Vendors, ExchangeRates, TenantLifecycleJobs, ArInvoices, Commitments, WorkflowApprovals, WorkflowRequests, PurchaseOrders, BankAccounts and BankTransactions. The four Companies have no populated ZimbabweTaxpayerTin values. The one existing GL account has `IsMonetary=false`.

Implications:

- The payroll-currency migration's explicit empty-table preflight currently has a clear data precondition. The existing `PayrollRuns.Currency` column is present despite the migration ID being absent from the 10-row history. With zero payroll runs, no historical currency can be inferred or needs a data backfill at present. This still does not authorise inserting the migration ID into history.
- The tax-code expiry and vendor-eligibility fields are already present but there are currently no TaxCodes or Vendors whose historical values need reconciliation.
- The tenant-scoped workflow approval company backfill currently has zero child and parent workflow rows in production; this is an empty data precondition, not proof that the migration is applied.
- The commitment realisation and ledger prerequisites currently have zero commitment rows.
- Bank statement import and cashbook workflows have no production bank account/transaction records to reconcile at this point.
- The TIN column is present but all four company records are currently null; actual taxpayer identifiers must come from authoritative company/ZIMRA records, never be guessed or defaulted.
- The single GL account's monetary classification remains an accounting-owner review item; its current false value is reported, not silently reclassified.

These are point-in-time aggregate observations only. They do not change the mixed migration-history/schema provenance finding and do not replace the full schema-only snapshot, application tests, or controlled migration approvals.


### Regression tests added for corrected migration behaviour

Added PostgreSQL integration tests to `backend/tests/ApexERP.Tests/PostgresIntegrationTests.cs` for:

- Rejecting duplicate withholding-tax mapping versions when `TaxCodeId IS NULL`.
- Rejecting duplicate withholding tax-budget policy versions when `TaxCodeId IS NULL`.
- Rolling back `20261128060000_AddIpsas24SettlementSources` and verifying its FK/column are removed.
- Rolling back `20261128250000_ScopeBudgetReconciliations` and verifying the source-scope index is removed and the original description index is restored.

The test project uses PostgreSQL 16 and the repository's real EF migration chain. GitHub Actions pull-request run #48768260644 completed successfully on head `e5392ffdd3f62b98164146cbd07a9b3d82318fd7`; all three jobs passed: backend build and unit/PostgreSQL integration tests, frontend type-check/tests/build plus IFRS 18 Playwright acceptance, and migration drift/clean install/hardening/RLS/backup-recovery checks. This verifies the committed regression tests and current CI suite; it does not close the separate production schema reconciliation, full external-cashbook positive multi-actor workflow, target-specific RLS, or production-change approval gates.


## Tax-allocation referential-integrity review — 11 December 2026

A source-level review compared the tax-allocation migration `20261128240000_AddIpsas24TaxAllocationControls`, its domain entities, and the corresponding `ApexErpDbContext` model configuration.

### Database-enforced controls confirmed

- `InvoiceTaxComponents`: amount, invoice-kind and VAT/WHT tax-code-shape check constraints; unique company/invoice/journal-line/optional invoice-line index; mapping lookup index.
- `TaxAccountMappings`: version, effective-period and supported-purpose/tax-type/code-shape checks; unique version key with PostgreSQL `NULLS NOT DISTINCT` semantics.
- `PublicSectorTaxBudgetPolicies`: version, effective-period, separate-treatment and VAT/WHT tax-code-shape checks; unique version key with `NULLS NOT DISTINCT` semantics.
- `SettlementComponentAllocations`: component-shape, positive-amount, settlement-kind and tax-remittance checks; allocation uniqueness and tax-component lookup indexes.

The migration definitions and model configuration contain these controls. The current tax migration does **not** declare conventional foreign keys for the tax-code, GL-account, mapping, journal, fund-centre, cost-centre, invoice, invoice-line, settlement-allocation or tax-component identifiers. The presence of scalar UUID properties must not be reported as database referential integrity.

### Referential-integrity classification

| Identifier relationship | Classification | Required next verification |
|---|---|---|
| TaxAccountMapping → TaxCode / GL account | Candidate conventional FK, with nullable TaxCodeId intentionally used for code-less WHT | Confirm TaxCode and GL account ownership is company-consistent; prefer composite company-scoped FK where parent keys permit it. |
| PublicSectorTaxBudgetPolicy → TaxCode / budget GL / Fund Centre / Cost Centre | Candidate conventional FKs | Verify optionality, company ownership, active-state rules and restrictive delete behaviour. |
| InvoiceTaxComponent → TaxAccountMapping / GL account / JournalEntry / JournalLine | Candidate conventional FKs | Verify exact journal-line-to-entry relationship and company consistency; retain immutable historical mapping references. |
| InvoiceTaxComponent → invoice / invoice line | Polymorphic AR/AP reference | A single ordinary FK cannot target both AR and AP tables. Enforce and test kind-specific existence and company matching in a database trigger or service transaction. |
| SettlementComponentAllocation → settlement allocation / invoice | Polymorphic AR/AP reference | A single ordinary FK cannot target both receipt and payment allocation tables. Require kind-specific existence and company matching. |
| SettlementComponentAllocation → InvoiceLine or TaxComponent | Discriminated component reference | Existing check constraint enforces exactly one identifier for the selected component kind, but not target-row existence. Test a trigger or transactional service invariant for existence and same-company scope. |

### Decision and release impact

No FK or trigger was added in this audit-only pass. Adding a guessed FK could reject valid AR/AP polymorphic references, break historical evidence, or impose incorrect delete semantics. The next implementation must inspect the actual AR/AP allocation and journal schemas, establish company-scoped candidate keys, then add only supported constraints with clean-install, rollback, positive and negative cross-company tests. Until that work is complete, these relationships remain an explicit integrity gap; application-level validation must not be described as database-enforced integrity.

The application layer does contain important company-scoped validation paths: AP invoice posting resolves tax codes and tax-account mappings within the active company and validates the selected GL account; the public-sector tax mapping/policy endpoints likewise check company ownership and active account/dimension records. These checks are useful defence-in-depth but are not substitutes for database referential integrity: direct SQL, another service path, or a future code regression can bypass them, and the review has not yet established equivalent coverage for every write path.

This review is source-level only. It does not prove the live production schema contains or lacks these constraints, and it does not alter the production reconciliation finding, production data, migration history, roles or RLS status.

## External-cashbook transfer workflow acceptance review — 11 December 2026

The transfer-pair API and its PostgreSQL integration test were reviewed together.

### Controls present in the implementation

- Proposals resolve both source rows and both import batches within the authenticated company, acquire deterministic transaction and batch locks, and reload the rows after locking.
- Both batches must be independently authenticated; each source row must remain unmatched, non-reversal, within its authenticated period, and consistent with its batch's account identity and currency.
- The two rows must have the exact same transfer reference and amount, opposite cash-flow directions under each account's declared debit/credit convention, and distinct source cash accounts.
- The proposer cannot be either batch uploader or source authenticator. The nominated approver must be an active company user and independent of the proposer and source actors.
- The decision endpoint requires the assigned approver, an active company user, and separation from uploaders, authenticators, matchers and excluders. The workflow approval, workflow status and terminal pair status are persisted in the same transaction.
- Database triggers prevent pending/approved transfer rows from being recognised as budget actuals and prevent an approved transfer leg from being reconciled as an ordinary cash-source line. Source rows remain unchanged; an approved pair is an elimination classification, not deletion or netting of cash movements.

### Controller-action acceptance coverage added — 11 December 2026

Added `ExternalCashbookTransferPairControllerIntegrationTests`, using the real PostgreSQL migrations and disposable per-test databases. The tests instantiate the actual controller actions with isolated company/user claims and a real `ApexErpDbContext`; they exercise the controller's transaction and database-trigger paths.

Coverage now includes:
- Successful proposal by an independent proposer followed by approval by the specifically assigned independent approver; asserts workflow and pair terminal states, approval evidence, preserved source rows and no budget-actual creation.
- Rejection by the assigned approver; asserts rejected workflow/pair states and unchanged source rows.
- Rejection when a source uploader attempts to propose, when a source uploader is nominated as approver, when an approver belongs to another company, and when the proposer attempts to decide instead of the assigned approver.
- Amount, currency and exact transfer-reference mismatch rejection, with no partial pair/workflow persistence.
- Two concurrent proposals attempting to reserve the same source rows; exactly one proposal may succeed.

These are controller-action integration tests, **not** full HTTP-host tests: they do not execute ASP.NET routing, JWT signature validation, authorization filters or the `[HasPermission]` middleware pipeline. Those remain a distinct API-host acceptance item. They also do not yet cover cross-company source-row IDs as a seeded adversarial fixture, inactive approvers, every malformed debit/credit direction case, or a concurrent decision race.

### Remaining external-cashbook acceptance work

Complete the full external-cashbook lifecycle in the next consolidated work cycle: approved source-register creation and documentary authority review; CSV upload and immutable-file verification; independent workflow review/authentication; bank, AR receipt and AP payment matching; exclusion; record-level cash reconciliation; transfer pairing; source-register completeness and budget-actual interactions. Add HTTP-host/JWT permission tests and adversarial company-scope, inactive-user, duplicate-match, reversal, period-continuity, concurrency and audit-evidence tests. Run all of these on disposable PostgreSQL, then run the complete backend, frontend, clean migration, rollback, RLS and recovery CI suite.

Tax-allocation referential integrity remains a separate unresolved item: inspect real AR/AP and journal candidate keys before adding any FK or trigger. Do not invent polymorphic FKs or delete semantics.
No production identities, credentials, source records or database state were used or changed. This is a source/test-coverage review, not a claim that the external cashbook adapter is certified or complete.


## Live production recheck — 2026-12-11

A second read-only check was run against the Neon default branch after the current PR head was prepared. It confirms the 10-row migration history and 132-table public schema recorded in the immutable 10 December snapshot; no production writes were made.

- Actual production engine: PostgreSQL 18.7. The current GitHub clean-install workflow uses PostgreSQL 16, so a PostgreSQL 18.7 clone rehearsal remains a separate release gate.
- The four legacy companies remain fully assigned: NevTech Technology, RMZ, Smith Holdings and Starnet each have one distinct non-null TenantId. This matches the platform-owner-approved one-company/one-tenant backfill restored in PR #62; the migration must not infer tenants from ParentCompanyId.
- Production still has 10 recorded migration IDs, 132 public tables, zero RLS-enabled/forced tables and zero public RLS policies.
- The live `apex_app` role remains non-superuser, NOBYPASSRLS and non-owner, but the existing grants still include table CRUD on all 132 public tables, including the four EF migration-history privileges. This is not the final runtime privilege posture.
- The current branch hardening now explicitly revokes all runtime privileges on `__EFMigrationsHistory`, asserts that no SELECT/INSERT/UPDATE/DELETE privilege remains, and makes API RLS startup validation fail if the runtime role can access migration history. This correction must pass a fresh exact-head CI run and a PostgreSQL 18.7 RLS rehearsal before production provisioning.
- Render's existing `ApexEnterpriseMS` service is currently live; recent `/health/ready` requests returned HTTP 200. This verifies the current deployed commit only, not the code in this PR.
- The production branch remains unprotected in Neon. No branch-protection change, production DDL/DML, migration-history repair, role provisioning, RLS activation, credential change, merge or deployment was performed during this recheck.

**Release decision:** do not deploy PR #63 yet. Migration/schema parity, the exact-head PostgreSQL 18.7 rehearsal, live managed-Neon backup/isolated-restore evidence, runtime-role privilege correction and independent production acceptance remain release gates.

## Consolidated external-cashbook and IPSAS 24 controlled verification — 11 December 2026

### External-cashbook lifecycle acceptance

The branch now contains a layered acceptance suite for the external-cashbook lifecycle:

- **ExternalCashbookUploadWorkflowIntegrationTests:** upload validation, immutable original bytes/hash, source-registration binding, independent workflow authentication, cross-period transaction-identity protection, chronological/non-overlapping period enforcement, exact period-boundary continuity, opening-balance continuity, and full original-linked reversals (rejecting partial, duplicate and reversal-of-reversal cases).
- **ExternalCashbookImportLifecycleControllerIntegrationTests:** authenticated-row matching to posted bank transactions, AR receipts and AP payments, duplicate-source protection, and independent exclusion with audit evidence.
- **ExternalCashbookSourceRegisterCertificationIntegrationTests:** approved expected-source registration, documentary authority review, source submission and independent review, certified budget actual, record-level allocation/exclusion reconciliation, and final expected-source-register certification.
- **ExternalCashbookTransferPairControllerIntegrationTests:** independent proposal and approval/rejection, source-actor segregation, cross-company approver rejection, exact amount/currency/reference validation, same-direction rejection, cross-company source-row rejection, inactive assigned-approver rejection, concurrent proposal reservation and concurrent decision race.
- **ExternalCashbookHttpPipelineIntegrationTests:** actual ASP.NET host, JWT validation, unauthenticated rejection, permission enforcement and company-level isolation within a shared tenant.
- **ExternalCashbookImportConcurrencyIntegrationTests:** concurrent review submissions cannot create duplicate workflows.

The transfer-pair test suite was extended with four additional adversarial cases on this branch. An xUnit analyzer warning in the existing concurrency assertion was also corrected. These latest changes still require a new exact-head CI run; the earlier 590-test result below predates them.

### IPSAS 24 tax referential-integrity migration

Added migration 20261211120000_EnforceIpsas24TaxReferentialIntegrity and the corresponding PostgreSQL integration tests.

The migration adds 13 conventional foreign keys, six database validation/guard functions, nine triggers, and additional policy/component check constraints. The trigger layer enforces same-company and kind-specific AR/AP/journal/settlement references where a simple FK cannot express the polymorphic relationship. Approved tax configuration versions and posted tax/settlement evidence are protected from direct SQL mutation. The nullable code-less WHT mapping remains supported.

### PostgreSQL 18.7 controlled rehearsal

The exact migration Up and Down SQL was rehearsed on Neon PostgreSQL 18.7 using the existing production-derived migration-parity rehearsal branch br-lingering-water-adoiupss:

- The migration Up applied successfully; Down removed its objects; Up was then reapplied successfully.
- The final catalog contained all 13 expected FKs, all nine expected triggers and all six expected functions.
- Rollback-only negative tests rejected a cross-company GL-account reference, a cross-company tax-code reference and a nonexistent tax-code reference. A valid code-less WHT mapping was accepted, and an approved mapping update was rejected. The test fixtures were rolled back; the tax tables retained zero rows.
- The current RLS hardening script was then applied to this rehearsal branch. All 163 public tables present on that branch had both RLS enabled and forced; 161 policies were present.
- The apex_app role was confirmed non-superuser and NOBYPASSRLS. It had no SELECT/INSERT/UPDATE/DELETE privilege on __EFMigrationsHistory and no SELECT privilege on ApexRlsContextSigningKeys.
- A signed HMAC session as apex_app could see the selected legal entity but not another company's row; apex_rls_context_valid() returned true. The temporary test signing key was removed after the test.

**Scope limitation:** this was a controlled PostgreSQL 18.7 rehearsal on an existing migration-parity clone, not a fresh clone of the current production branch. The rehearsal branch already contained 162 public tables before the RLS script created the signing-key table; current production was separately observed with 132 public tables. This rehearsal validates the new tax migration and the RLS hardening script on PostgreSQL 18.7, but it does not prove the complete 63-migration chain against a fresh current-production clone.

### CI evidence and latest-head status

GitHub Actions run [#48777234583](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48777234583) passed all three jobs on the prior head 7e64f9ddc0b012353224fcd6400102849290954a:

- Backend: 590 passed, zero failed, zero skipped.
- Frontend: typecheck, tests, production build, dependency audits and IFRS 18 browser/permission tests passed.
- Migrations: model/migration drift, clean PostgreSQL 16 install, hardening idempotency, least-privilege runtime role, API boot with RLS, CI backup/PITR and restore checks passed.

The subsequent test additions and analyzer correction are on a newer head and must receive their own complete CI run before acceptance.

### Release decision and remaining production gates

Engineering progress is substantial, but this PR is not yet production-deployable. The remaining gates are specific:

1. Complete the operation-by-operation comparison of all 64 migration IDs and every Up/Down effect against the live production catalog, including columns, defaults, nullability, FK/delete actions, index predicates, functions and triggers. The inventory is an operation catalogue; it is not, by itself, proof that every production object matches.
2. Rehearse the complete final migration chain and rollback against a fresh clone of the current production branch on PostgreSQL 18.7, reconciling the existing 10-row migration history without blindly inserting missing IDs or replaying already-present DDL.
3. Complete managed-Neon backup and isolated-restore evidence for the actual production branch, including measured recovery point and recovery time.
4. Verify the final runtime-role grants and tenant RLS context against the exact production-derived schema before enabling RLS or changing production role grants.
5. Obtain final release acceptance, then deploy the verified commit and perform post-deployment health and tenant-isolation checks.

The latest read-only production observation remains PostgreSQL 18.7, 10 migration-history rows, 132 public tables, zero RLS-enabled tables and zero public RLS policies. apex_app still has migration-history table privileges on production; the revocation demonstrated above was on the rehearsal branch only.

No production DDL/DML, migration-history insertion, RLS activation, role/grant change, credential change, merge or deployment was performed during this cycle. The production branch remains untouched.

## Production recovery and deployment-path inspection — 11 December 2026

### Neon production backup configuration

Read-only inspection of the actual Neon production branch and project settings found:

- Production branch ID: br-broad-butterfly-adcwvczy; it is the primary/default branch and is not protected.
- PostgreSQL 18.7; PITR history retention is 21,600 seconds (six hours).
- No automatic snapshot schedule is configured.
- The only listed manual snapshot is “ApexERP pre-release audit checkpoint 2026-12-09”, created 9 December 2026. It is not a current pre-deployment backup.
- The project is at its ten-branch limit. The previous attempt to create another rehearsal branch was refused by Neon; no existing branch was deleted to make room.

Therefore the repository's CI backup/PITR drill and the PostgreSQL 18.7 rehearsal do not satisfy the live-production recovery gate. No current-production snapshot/restore with measured RPO/RTO has been completed. A pre-deployment snapshot and a sustainable automatic snapshot/retention policy must be agreed before production DDL or deployment. The existing six-hour PITR window must not be described as a measured RPO or RTO.

### Render production deployment path

The existing Render service ApexEnterpriseMS was inspected in My Workspace:

- It deploys from the GitHub repository's main branch.
- Auto-deploy is enabled on each commit.
- The currently live deployment is commit 95baeb3ab38a36ed29d082262145b66d66520246 (PR #62).
- The service uses the backend Dockerfile and /health/ready health check.
- It is a single-instance free-plan web service; maintenance mode is off.

Consequently, merging PR #63 into main will automatically initiate a Render deployment. Do not merge until the migration and recovery gates pass. Do not issue a manual Render deploy after a merge; the configured auto-deploy is the release trigger. Post-deployment health and tenant-isolation verification must follow the deployment.

### Current-production versus stale rehearsal catalog comparison

A read-only catalog comparison was also run between production and the older runtime-schema rehearsal branch br-steep-base-ad1z676k. Both had 132 public tables, but the rehearsal branch was stale:

- Production had 1,857 columns versus 1,844 on the rehearsal branch.
- Production had 1,310 constraints versus 1,303.
- Production had 240 indexes versus 237.
- Production had six non-internal triggers versus five.
- Production migration history had ten rows versus nine on the rehearsal branch.

The production-only schema objects included CostCentreId on AP and AR invoice lines; FundCentreId on AR invoices; Departments.IsActive; GlAccounts.IsMonetary; PayrollRuns.Currency; PurchaseOrders.Currency; TaxCodes.EffectiveTo; vendor eligibility fields; JournalLines.TaxCodeId; the related cost-centre/fund-centre FKs and indexes; and the purchase-order currency immutability trigger. The missing history row on that rehearsal branch was 20261127190000_AddMonetaryAccountClassification, while production records that migration.

This comparison is not a defect report against current production: it proves that br-steep-base-ad1z676k is not an exact current-production clone and must not be used as the final release rehearsal baseline. It also confirms that equal table counts do not establish schema parity. The full production snapshot remains the authority for the next operation-by-operation reconciliation.

No production backup schedule, PITR retention, branch protection, Render configuration, service deployment, database schema, data, role, grant or credential was changed during this inspection.

## Full migration-source object-presence pass — 11 December 2026

A source-level presence pass was completed across all 64 migration IDs in the 63 migration source files, comparing the standard EF Core Up operations and identifiable raw-SQL objects against the production catalog snapshot. The live catalog was rechecked and retained the snapshot totals: 132 tables, 1,857 columns, 1,310 constraints and 240 indexes. Production migration history remains ten rows; 54 migration IDs are unrecorded.

### Nine unrecorded migrations whose principal schema effects are already present

These must be classified as effect-present/history-unrecorded, not replayed or inserted into migration history without provenance and exact-definition approval.

| Migration | Production effect observed |
|---|---|
| 20261127170000_AddDepartmentActiveState | Departments.IsActive: boolean NOT NULL DEFAULT true. |
| 20261127220000_AddPayrollRunCurrency | PayrollRuns.Currency: text NOT NULL DEFAULT 'USD'. |
| 20261127230000_AddTaxCodeEffectiveEndDate | TaxCodes.EffectiveTo: nullable timestamp with time zone. |
| 20261127250000_AddVendorEligibilityControls | Vendors.IsBlacklisted: boolean NOT NULL DEFAULT false; BlacklistedReason text nullable; TaxClearanceValidTo and RegistrationValidTo nullable timestamps with time zone. |
| 20261127260000_RequirePayrollRunCurrency | The PayrollRuns.Currency non-null/default requirement is present. |
| 20261128060000_AddIpsas24SettlementSources | ArInvoices.FundCentreId: nullable UUID, restrictive FK to FundCentres, and supporting index. |
| 20261128120000_PersistArApTaxPostingAccounts | ArInvoices.VatOutputAccountId and ApInvoices.VatInputAccountId/WhtPayableAccountId: nullable UUIDs. |
| 20261128230000_AddIpsas24InvoiceLineCostCentres | AP/AR invoice-line CostCentreId nullable UUIDs, restrictive CostCentres FKs and supporting indexes. |
| 20261202190000_AddPurchaseOrderCurrency | PurchaseOrders.Currency: nullable varchar(3), with fn_guard_purchase_order_currency and TR_PurchaseOrders_CurrencyImmutable. The trigger enforces uppercase three-letter currency and prevents changing a recorded value. |

These definitions were checked against live PostgreSQL catalog metadata, including FK delete actions, index definitions and the purchase-order trigger/function definition. The source provenance of effects applied without migration-history records is still unknown; do not repair history by inference.

### Forty-four unrecorded migrations with one or more material effects absent

The following IDs have missing schema effects in production. Some are dependent migrations whose prerequisite tables or columns are also absent; they must be rehearsed and applied in dependency order, not individually or by blindly replaying the entire chain:

- 20261127140000_AddCommitmentRealisation
- 20261127200000_TenantScopeWorkflowApprovals
- 20261127210000_AddWorkflowApprovalAmountAndFundCentre
- 20261128000000_AddExchangeRateProvenance
- 20261128010000_AddLifecycleDispatchAttempts
- 20261128020000_AddPublicSectorBudgetAllocations
- 20261128030000_AddIpsas24BudgetComparison
- 20261128040000_AddIpsas24BudgetExecutionActuals
- 20261128070000_AddIpsas24CashPeriodAttestations
- 20261128080000_AllowIpsas24SourceSplitAllocations
- 20261128090000_AddIpsas24ExpectedCashSources
- 20261128100000_AddIpsas24CashSourceSubmissions
- 20261128120000_AddIpsas24RecordReconciliation
- 20261128130000_AddIpsas24SourceRegisterAttestation
- 20261128140000_AddIpsas24VarianceExplanations
- 20261128150000_AllowIpsas24SourceSubmissionRevisions
- 20261128160000_AddIpsas24RevenueExpenseReconciliation
- 20261128170000_AddIpsas24BudgetAmendmentNature
- 20261128180000_AddIpsas24ReconciliationActualIndex
- 20261128190000_AddIpsas24CertifiedActualReversals
- 20261128200000_AddIpsas24DisclosureReferences
- 20261128210000_FixIpsas24NoDifferenceAttestationConstraint
- 20261128220000_AddIpsas24CashFxProvenance
- 20261128240000_AddIpsas24TaxAllocationControls
- 20261128250000_ScopeBudgetReconciliations
- 20261128260000_AddIpsas24ModifiedCashRecognition
- 20261128270000_AddIpsas24BankStatementImports
- 20261128280000_AddZimbabweDswtWithholdingRegister
- 20261128290000_AddDswtApPaymentReconciliation
- 20261128300000_AddDswtBankStatementReconciliation
- 20261128310000_AddApPaymentBankReference
- 20261128330000_AddIpsas24ExternalCashbookImports
- 20261128330000_AddZimbabweDswtFilingWorkflow
- 20261128340000_AddZimbabweElectronicCommerceTaxWorkflow
- 20261128340000_GovernExternalCashbookSourceRegistration
- 20261128350000_AddBankStatementProviderAuthenticationMetadata
- 20261128350000_AddIpsas24CashbookTransferPairs
- 20261128350000_AlignEcotRevenueStatusIndex
- 20261128360000_AddPublicSectorGoodsReceiptAcceptance
- 20261202110000_LinkIpsas24CashbookReversals
- 20261202210000_AddCommitmentLedgerEntries
- 20261210110000_ProtectIfrs18ExpenseDisclosureSnapshots
- 20261211120000_EnforceIpsas24TaxReferentialIntegrity
- 20261211160000_EnablePostgisExtension

The absence classifications include the commitment-realisation prerequisite, workflow company scope, the public-sector budget/actual/reconciliation chain, expected cash-source and attestation tables, tax allocation tables, bank statement and external-cashbook imports, provider authentication, transfer pairs, DSWT/ECOT workflows, goods-receipt acceptance, cashbook reversal linkage, commitment ledger and IFRS 18 snapshot guard. In particular, the tax referential-integrity migration cannot be applied to production before its four tax-allocation tables exist.

### PostgreSQL identifier-length normalization

PostgreSQL 18.7 reports max_identifier_length = 63 bytes. Six source identifiers in the migration inventory exceed that limit and are stored under their first 63 bytes. The comparison now normalizes expected names before classifying objects. For example:

- IX_PublicSectorCashSourceReconciliationLines_BudgetExecutionActualId → IX_PublicSectorCashSourceReconciliationLines_BudgetExecutionAct
- IX_PublicSectorTaxBudgetPolicies_CompanyId_TaxType_TaxCodeId_VersionNumber → IX_PublicSectorTaxBudgetPolicies_CompanyId_TaxType_TaxCodeId_Ve
- IX_ZimbabweDswtWithholdingRecords_CompanyId_TaxPeriodYear_TaxPeriodMonth_Status → IX_ZimbabweDswtWithholdingRecords_CompanyId_TaxPeriodYear_TaxPe
- IX_ZimbabweDswtWithholdingRecords_CompanyId_BankStatementTransactionId → IX_ZimbabweDswtWithholdingRecords_CompanyId_BankStatementTransa
- IX_ZimbabweDswtFilings_CompanyId_TaxYear_TaxPeriod_ReturnVersion → IX_ZimbabweDswtFilings_CompanyId_TaxYear_TaxPeriod_ReturnVersio
- FK_SettlementComponentAllocations_InvoiceTaxComponents_TaxComponentId → FK_SettlementComponentAllocations_InvoiceTaxComponents_TaxCompo

The tenant-administrator invitation FK initially appeared absent when compared using the untruncated source name; a direct production catalog query confirmed it exists under its PostgreSQL-truncated name and has the correct restrictive reference to CustomerOrganisations. The long tax FK was likewise confirmed on the PostgreSQL 18.7 rehearsal under its truncated name, with the expected restrictive reference. This is a naming-normalization issue, not permission to weaken or rename constraints.

### What this pass does and does not establish

This closes the object-presence classification across the 64 migration IDs: ten IDs are recorded, nine unrecorded IDs have their principal schema effects present, and 45 unrecorded IDs have one or more material effects absent. It does **not** close full semantic parity. The remaining engineering pass must compare every present object's complete definition and every raw SQL/data transformation and Down path, reconcile migration dependencies, and rehearse the final ordered package on a fresh current-production clone. No migration-history row may be inserted merely because an effect is present.
### PostGIS prerequisite added to the release migration chain

The production deployment gate requires PostGIS. A live production catalog query showed that the extension files are available (postgis default version 3.6.4) but the extension is not installed, and no production columns currently use geometry/geography types. Migration `20261211160000_EnablePostgisExtension` has therefore been added to PR #63. Its Up path checks that the extension is available and installs it in `public`; its Down path drops the extension without `CASCADE`, so it cannot silently remove dependent spatial objects. The migration job now uses a PostGIS-capable PostgreSQL 16 image and removes image-initialized extensions from the disposable test database before running the migration lifecycle. The complete rollback/reapply check now expects 64 migrations.

The isolated recovery workflow has also been corrected on this branch: it uses PostgreSQL 18 client tools, a PostgreSQL 18/PostGIS 3.6.4 restore target matching Neon, authenticated source-catalog metadata, exact source/restore table, migration, RLS and extension comparisons, and measured RPO/RTO. It no longer treats PostGIS installed by the restore image as proof that the source had PostGIS, nor does it require a nonzero policy count merely to test backup fidelity. The production acceptance gate remains stricter and will reject current production evidence until PostGIS is installed and tenant RLS policies are enabled.

The daily GitHub backup workflow is present on main, but no scheduled run or successful backup/restore artifact was found for the current main commit. Its corrected version is in PR #63; actual production backup/restore evidence must be generated and reviewed before deployment. Neon itself still has no automatic snapshot schedule and retains six hours of PITR history.
### Tenant RLS coverage threshold validated on PostgreSQL 18.7 rehearsal

The RLS hardening script was inspected and its catalog coverage was measured on an isolated PostgreSQL 18.7 production-derived rehearsal branch (not production). The current verification branch has 134 public base tables after PostGIS and the RLS signing-key table were installed. Of these, 133 have both RLS enabled and FORCE RLS enabled; the sole exception is the shared PostGIS `spatial_ref_sys` reference table, which has no tenant key and is owned by Neon's managed `cloud_admin` role.

A controlled read-only ACL and HMAC rehearsal confirmed that `apex_app` can SELECT the global coordinate-system catalogue but cannot INSERT, UPDATE, DELETE or TRUNCATE it. The RLS script deliberately does not attempt to ALTER this Neon-managed extension table. The API runtime validator excludes only this named global relation from the forced-RLS table count and separately fails closed unless it is readable and has no write privileges. The runtime-role provisioning script grants application CRUD on application tables but excludes `spatial_ref_sys`, preserving SELECT-only access. On this rehearsal branch the catalog comparison returned 133/133 expected tables protected, zero unprotected tables, zero policy gaps and 131 policies. A signed HMAC session as `apex_app` saw only its selected legal entity; a forged signature combined with a requested RLS bypass was rejected and returned no company rows. The temporary test signing key was deleted after the test.

The managed-Neon recovery evidence now records tenantKeyTableCount, rlsEnabledTables, rlsForcedTables and extensionsMatched. The production gate requires a nonzero tenant-key table count, RLS-enabled and FORCE-RLS counts at least equal to that tenant-key count, positive policy count, PostGIS installed in the restored source catalog, and exact extension parity between source and restore. Negative tests now reject insufficient RLS coverage and extension drift. Production currently has zero policies and zero RLS-enabled/forced tables, so it correctly fails these checks.

## Exact live-production catalog revalidation — 11 December 2026

A fresh read-only catalog comparison was run against the current Neon production branch and the 10 December snapshot. The comparison returned exact matches with no missing or extra definitions in every section: 1,857 columns, 1,310 constraints, 240 indexes, 6 triggers, 5 routines, 132 relations and 528 `apex_app` table grants. The PostgreSQL 18 `NOT NULL` constraint representation was normalized to the snapshot's CHECK classification, and schema qualification was normalized for trigger definitions. The live production branch still has zero RLS policies. This establishes that the 10 December snapshot remains an accurate description of the live catalog; it does not establish parity with the current 64-migration source chain.

The production branch still has only 10 migration-history rows and 132 public base tables. PostGIS is not installed, and RLS is not enabled. The current production catalog also does not contain the external-cashbook import/source-submission tables or the IPSAS 24 tax-allocation tables (`TaxAccountMappings`, `PublicSectorTaxBudgetPolicies`, `InvoiceTaxComponents`, and `SettlementComponentAllocations`). Those features therefore cannot be enabled by deploying application code alone; their migrations must be reconciled and applied in order.

## Rehearsal branch integrity and Neon capacity — 11 December 2026

The branch named `apexerp-production-migration-rehearsal-20261211` is a production child, but it is not a valid clean rehearsal target for the current source chain: its migration history contains 20 rows, including `20261127140000_EnforceCompanyTenantAssignment`, an obsolete migration ID that is not present in the current source inventory. It was used only for the controlled PostGIS/RLS policy rehearsal recorded above. The `apexerp-migration-parity-rehearsal-20261210` branch has the correct 10-row production history, but it contains manual schema additions and is not a pristine clone for full-chain execution.

The Neon project currently has 10 branches and its branch limit is reached. Creating a new no-compute child from production was rejected with `branches limit exceeded`. The project also has one manual snapshot, `ApexERP pre-release audit checkpoint 2026-12-09`, and no automatic snapshot schedule. Creating a current pre-deployment snapshot was rejected with `snapshots limit exceeded`. No branch or snapshot was deleted, reset or replaced.

**Release consequence:** the clean production-derived full-chain migration rehearsal and a current pre-deployment recovery checkpoint remain outstanding. Production deployment must wait until capacity is made available (by an explicitly approved cleanup or a plan-limit increase), a clean branch is created from the current production branch, and the complete current migration chain is exercised against that clone. The existing 9-present/44-absent operation inventory and clean-install CI are not substitutes for this production-derived upgrade rehearsal.


### IPSAS 24 tax referential-integrity SQL rehearsal on PostgreSQL 18.7 — 11 December 2026

On the production-derived `apexerp-migration-parity-rehearsal-20261210` branch, the four IPSAS 24 tax-allocation tables existed but were empty. The current migration's exact SQL was extracted from its `Up` and `Down` methods and executed in separate Neon transactions against this PostgreSQL 18.7 branch. The Down path completed all 31 statements, removed all 13 expected foreign keys, 9 expected triggers and their 6 functions, and restored the previous `CK_PublicSectorTaxBudgetPolicies_Separate` definition. The Up path completed all 31 statements and restored all 13 foreign keys, 9 triggers and 6 functions, including the stricter separate-classification check. The five reference-validation constraint triggers were confirmed DEFERRABLE INITIALLY DEFERRED.

This complements the passing EF migrator rollback/reapply and positive/negative database-integrity tests on the disposable PostgreSQL CI database. The Neon rehearsal had zero tax rows, so it proves PostgreSQL 18.7 DDL compatibility and reversible object state, not populated-data acceptance. No production database was changed, and the rehearsal branch's migration-history table was not altered.


### Existing customer-organisation assignments verified — 11 December 2026

The production branch's already-applied `20261127130000_BackfillApprovedLegacyTenantProvisioning` migration is the source of the four customer-organisation assignments. Its source explicitly records the platform owner's confirmation that the four named legacy companies are independent customer organisations; it does not infer tenant ownership from `ParentCompanyId`. A read-only production check confirms four companies, four distinct non-null TenantIds, four matching CustomerOrganisations, zero missing tenant records and zero parent-company cross-tenant links. The assignments are: NevTech Technology → NevTech Technology; RMZ → RMZ; Smith Holdings → Smith Holdings; and Starnet → Starnet. No new tenant mapping or production data change was made in this cycle.

Each tenant has one trial subscription and one onboarding record. NevTech Technology is `InProgress`; RMZ, Smith Holdings and Starnet are `AdministratorCreated`. Only NevTech Technology currently has a jurisdiction row (Zimbabwe, ZWG, IFRS; `PendingStatutoryReview`). No tenant operational-check rows or administrator invitations exist yet. These are onboarding/configuration completion items, not missing tenant assignments. The one self-referencing `ParentCompanyId` on NevTech Technology is same-tenant and was not used to infer tenant ownership.

### Full-feature-schema RLS validation on PostgreSQL 18.7 — 11 December 2026

The controlled RLS validation was repeated on the larger production-derived rehearsal branch containing the external-cashbook and IPSAS 24 tax tables. Its catalog had 164 public base tables: 163 required tenant/company tables had both RLS and FORCE RLS enabled, with zero unprotected tables, zero policy gaps and zero unsigned-context policy gaps. It had 161 policies. The only non-RLS table was the Neon-managed PostGIS `spatial_ref_sys` catalogue; `apex_app` had SELECT and no INSERT/UPDATE/DELETE/TRUNCATE privilege on it.

A signed HMAC session as `apex_app` saw exactly its selected legal entity and no other tenant's companies. The runtime role could not read the signing-key table or EF migration history. A forged signature combined with a requested bypass was rejected and returned zero company rows. The temporary signing key was deleted after the test. This validates the full-feature rehearsal schema on PostgreSQL 18.7; it does not enable RLS on production.


### Production-derived backup, restore, complete migration and RLS rehearsal — 11 December 2026

GitHub Actions workflow run [#48824684972](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48824684972), on source commit `099962ef262e23568c4bbf3a0dcddcf47887ecb3`, completed successfully against a fresh encrypted logical backup taken from the live Neon production branch. The backup job used the direct (unpooled) Neon connection, PostgreSQL 18.7 client tools, AES-256-CBC/PBKDF2 encryption, SHA-256 checksums and HMAC authentication. It uploaded the encrypted archive and metadata as a 30-day GitHub Actions artifact.

The restore job verified the artifact checksums and HMAC, restored it into an isolated PostgreSQL 18.7 instance, and confirmed exact source/restore table, migration-history, RLS and extension metadata parity before changing the restored copy. The restored production baseline contained 10 migration-history rows and 132 public tables. The guarded reconciliation script verified the nine already-present migration effects and recorded those nine IDs only in the restored copy; it did not infer or rewrite any production history.

The full EF migration chain then completed at 64/64 migrations. The same release hardening scripts enabled and forced RLS on all 163 tenant/company-keyed application tables, created 161 policies, and preserved the Neon-managed `spatial_ref_sys` catalogue as read-only. The rehearsal verified all four existing company-to-tenant assignments, no missing assignments, no cross-tenant parent links, zero invoice company-reference mismatches, a non-owner/non-BYPASSRLS runtime role, no runtime access to migration history or the RLS signing-key table, a valid signed tenant context, rejection of a forged bypass, and API readiness HTTP 200. PostGIS 3.7.0 was installed in the restored copy.

Measured evidence: backup completed at `2026-12-11T16:25:40Z`; restore began at `2026-12-11T16:26:43Z`; isolated database restore took 2 seconds; measured RPO at restore start was 63 seconds; end-to-end RTO through successful RLS-enabled API readiness was 68 seconds. The migration rehearsal evidence reports 64 migrations, nine reconciled pre-existing effects, 163/163 RLS-enabled and FORCE-RLS tables, 161 policies, and HTTP 200. Artifact SHA-256 digests are recorded by the workflow run; the encrypted backup artifact is retained until 10 January 2027.

**Scope and limits:** the 63-second RPO is the age of this specific daily logical backup at restore start, not the worst-case loss window under a daily schedule. The workflow explicitly records `pointInTimeRecoveryAvailable: false`; this was not a Neon WAL/PITR drill. The restore and migration rehearsal modified only the isolated copy. The live production branch remains unchanged: 10 history rows, 132 public tables, zero RLS-enabled/forced tables, zero policies, and the existing `apex_app` migration-history privileges. Production migration, role/grant changes, RLS activation, Render configuration changes, merge and deployment remain pending.


### Live application database identity and Neon endpoint mode — 11 December 2026

A read-only `pg_stat_activity` inspection of the live production branch observed three idle application sessions authenticated as `apex_app` and one active `neondb_owner` session used for the inspection. The `apex_app` role is LOGIN-enabled, is not superuser, has no `BYPASSRLS`, `CREATEDB` or `CREATEROLE` privileges, and owns zero public tables. The live Neon read-write compute reports `pooler_enabled=false`; the application is therefore not configured to use Neon transaction pooling for these sessions. No database connection string or password was read or changed.

This confirms the live application already connects as the intended non-owner runtime role. Its existing grants still include migration-history access in the pre-release baseline; the controlled release must revoke those grants and keep the signing-key table inaccessible to `apex_app` before enabling RLS.


## Controlled production preflight — 2026-12-13

This section records a fresh, read-only inspection performed against the managed Neon production branch and the Render ApexERP service. It supersedes the older catalog counts above only where the same measurement was repeated; no production writes were performed.

### Live Neon production catalog

Read-only query target: project `crimson-lab-38309546`, branch `br-broad-butterfly-adcwvczy` (`production`), database `neondb`, PostgreSQL `18.7`.

| Control | Observed result |
|---|---:|
| EF migration-history rows | 10 |
| Public base tables | 132 |
| RLS-enabled public tables | 0 |
| FORCE-RLS public tables | 0 |
| Public RLS policies | 0 |
| PostGIS installed | No |
| Companies | 4 |
| Companies with TenantId | 4 |
| Distinct assigned tenants | 4 |
| apex_app superuser / BYPASSRLS / CREATEDB / CREATEROLE | No / No / No / No |
| apex_app grants on __EFMigrationsHistory | 4 |

The four company-to-tenant assignments remain present and distinct. They are authoritative and must be preserved unchanged. This read-only query did not enumerate or export company names, tenant identifiers, credentials or business rows.

### Live Render deployment configuration

Service: `ApexEnterpriseMS` (`srv-d9avajtaeets73a0ihs0`), URL `https://apexenterprisems.onrender.com`, health path `/health/ready`.

- Configured branch: `main`.
- Automatic deployment: enabled on commit.
- Service plan: `free`.
- The six service environment-variable names observed were `ASPNETCORE_ENVIRONMEN`, `ASPNETCORE_ENVIRONMENT`, `ConnectionStrings__Default`, `Frontend__Origin`, `Jwt__Issuer`, and `Jwt__Secret`.
- Neither `APEX_RLS_CONTEXT_HMAC_KEY` nor `Security__RowLevelSecurity__Enabled` is present in the service's directly configured environment-variable names.
- Variable values were not read or exposed.

The release workflow correctly fails closed unless Render automatic deployment is Off, the service is on a non-Free plan, and the RLS signing key is supplied. The service configuration has not been changed.

### Managed Neon recovery controls

- Project history retention is configured for 21,600 seconds (six hours).
- The production branch has no automatic snapshot schedule.
- The project currently exposes one manual snapshot, `ApexERP pre-release audit checkpoint 2026-12-09`, timestamped `2026-12-09T10:24:46Z`.
- A request to create a new point-in-time snapshot at `2026-12-13T08:45:00Z` was rejected by Neon with `snapshots limit exceeded`. No snapshot was created or deleted; the existing checkpoint was preserved.
- Consequently, a fresh point-in-time restore drill has not been completed. The six-hour configured history window is not itself proof of a successful PITR restore.
- A non-finalising restore request against the preserved 9 December Neon snapshot was also rejected with `branches limit exceeded`. No new branch was created. Together, the snapshot and branch capacity limits currently prevent a fresh PITR/snapshot restore rehearsal without approved resource cleanup or a plan change.

The latest successful encrypted logical backup/restore and production-derived migration rehearsal remain run [#48824684972](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48824684972). Its recovery measurement was 63 seconds of backup age at restore start and 68 seconds end-to-end restore-to-API-readiness time. The 63 seconds is not the worst-case RPO under the daily backup schedule. That run restored into an isolated PostgreSQL 18.7 target, reconciled the nine reviewed effect-present migration IDs, applied all 64 migration IDs, verified tenant assignments, enabled RLS/FORCE RLS on all 163 tenant/company tables, and passed signed-context and forged-bypass checks. Production was not modified.

### Exact-head engineering verification

The PR head `f655f874354a11b0462108d743806501d11e8187` passed workflow run [#48829673761](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48829673761):
- Backend: 611 passed, 0 failed, 0 skipped.
- Frontend: dependency installation and lockfile integrity, type-check, tests, production build, dependency audits and IFRS 18 browser/permission tests passed.
- Migration/operations: no model drift, clean migration install, production migration SQL generation, final migration rollback/reapply, idempotent hardening, target-guard tests, least-privilege runtime role, signed-RLS boot, CI backup/restore/PITR fixture, procurement acceptance gate and RLS rollback checks passed.

The production-derived restore rehearsal is on the same implementation code baseline with a later documentation-only descendant; the exact current PR head has the separate full CI verification above.

### Controlled-release decision

Engineering verification is green. Production release remains fail-closed until all of the following are evidenced and completed in order:

1. A current signed production acceptance bundle with valid evidence and explicit RPO/RTO targets is configured in the GitHub `production` environment; required-reviewer protection is verified.
2. A fresh managed-Neon recovery/PITR control is demonstrated or the signed acceptance explicitly adopts the documented six-hour history window and daily encrypted logical-backup limitations within an approved RPO.
3. Render is upgraded from Free to an appropriate paid production plan and automatic deployment is switched Off before any merge.
4. A new RLS context HMAC key (at least 32 bytes) is configured through the approved secret stores, without changing existing database or JWT passwords.
5. The controlled production workflow is run from `main`; it must verify the signed acceptance, take/verify the release backup, reconcile only the nine proven pre-existing migration effects, apply and verify the complete 64-migration chain, provision the existing runtime role without changing its password, enable RLS, configure Render, deploy the exact main commit, and pass live smoke/tenant-isolation checks.

No production DDL/DML, migration-history write, RLS activation, role/grant change, credential/password change, Render service configuration change, merge or deployment was performed during this preflight. The PR remains draft until the release gates above are satisfied.


## Superseding production deployment, recovery and isolated RLS rehearsal — 13 December 2026

This section supersedes the earlier 13 December preflight statements above that described the live backup/restore and production deployment as outstanding. It records the completed current-main cycle; historical findings remain useful only for their dated scope.

### Exact production release commit

- Main commit: `cb73ba8276dc12d4646d17e3529f011953286859`.
- Full mainline CI [#49158085711](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49158085711): backend/PostgreSQL integration tests, frontend typecheck/tests/build and migration lifecycle/hardening checks all passed.
- Managed Neon migration workflow [#49158085726](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49158085726) completed successfully. The encrypted pre-migration backup was uploaded, guarded schema migrations were applied, and the Render `/health/ready` post-deployment check passed with HTTP 200.
- The Vercel commit status for this exact main commit is `success` and reports “Deployment has completed”. No paid Vercel, Render or Neon upgrade was used; the existing Free hosting configuration was retained.

### Encrypted Neon backup and isolated restore

Workflow [#49158085700](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49158085700) completed both jobs successfully:

- Encrypted daily logical backup, source metadata, SHA-256 checksums and keyed HMAC sidecars created and uploaded.
- The restore target ran PostgreSQL 18.7 with PostGIS 3.6.4 and source-compatible `pg_session_jwt` 0.5.0.
- Authenticated metadata and archive integrity checks passed before decryption.
- The encrypted archive decrypted and restored successfully.
- Exact source/restore schema-object counts, 65-row migration history, extension names/versions, tenant keys, policy counts and RLS-state metadata matched.
- Restored object count: 174 table/view objects; migration history: 65 rows; required core tables: 7; tenant-keyed tables: 139.
- Recovery evidence artifact: `apexerp-neon-recovery-evidence-49158085700`, SHA-256 `7b6f185beea21e3e193bf39b5294472050daa935244da8d1276bed5ed34e5d39`.
- Migration rehearsal evidence artifact: `apexerp-neon-migration-rehearsal-49158085700`, SHA-256 `3aedb24ab2d556effe1fafd127210ca72c7be63cc3dc703702459b243f241094`.
- Encrypted backup artifact: `apexerp-neon-backup-49158085700`, SHA-256 `a344edbd634e785d9c165fd5b90b6544700e854b8427c6c232abb2aaa800e962`.

Measured recovery evidence:

| Measure | Result |
|---|---:|
| Backup age at restore start (measured RPO scope) | 59 seconds |
| Restore duration | 1 second |
| Restore start through RLS-enabled API readiness (measured RTO scope) | 60 seconds |
| Point-in-time recovery | Not available in this logical-backup test |

The 59-second RPO is the age of this specific daily logical backup at restore start; it is not the worst-case data-loss window under a daily schedule. This run is not a Neon WAL/PITR drill and does not claim continuous recovery.

### Production-derived migration and RLS rehearsal — isolated copy only

The same run completed the full migration and RLS rehearsal against the disposable restored copy:

- The source migration history already contained all 65 reviewed migration IDs. Exact ID-set and EF Core 8.0.10 product-version checks passed. **Zero** history rows were reconciled or inserted; the EF migration update completed with the inventory still at 65/65.
- RLS and FORCE RLS were enabled on 163/163 tenant/company tables in the isolated copy; 161 tenant policies were created. The Neon-managed PostGIS reference relation remains outside the tenant-keyed table count.
- All four production company-to-tenant assignments remained complete; no missing tenant assignments and no cross-tenant parent-company links were found.
- The non-owner runtime role was verified. A valid signed tenant/company HMAC context passed; a forged bypass request was rejected.
- The RLS-enabled API booted against the isolated restored database and returned readiness HTTP 200.
- Evidence explicitly records `productionDatabaseModified: false` and `restoredCloneModified: true`.

### Read-only live production recheck after deployment

A separate read-only Neon query against project `crimson-lab-38309546`, production branch `br-broad-butterfly-adcwvczy`, database `neondb` returned:

| Control | Current production result |
|---|---:|
| EF migration-history rows | 65 |
| Migration IDs matching reviewed inventory | 65/65 |
| Non-8.0.10 EF product versions | 0 |
| PostGIS | 3.6.4 |
| Companies | 4 |
| Distinct assigned tenants | 4 |
| Missing tenant assignments | 0 |
| Cross-tenant parent-company links | 0 |
| RLS-enabled public tables | 0 |
| FORCE-RLS public tables | 0 |
| Public RLS policies | 0 |

**Production RLS remains inactive.** The 163/163 RLS result belongs exclusively to the isolated restored copy. No production RLS activation, policy creation, runtime-role change, signing-key change or RLS secret configuration was performed. Treat production RLS activation as a separate authorised operation; do not infer it from the rehearsal.

### Remaining boundaries

- Core frontend/backend deployment, managed Neon migrations, encrypted logical backup, isolated restore and production-derived migration/RLS rehearsal are verified on the current main commit.
- The managed Neon strategy remains a daily encrypted logical backup plus the configured Neon history window; it is not a continuous WAL/PITR service.
- Production RLS activation remains outstanding and must be handled separately with its signing-key/runtime configuration prerequisites and explicit authorisation.
- PRAZ/e-GP, statutory identity, qualified signatures, independent performance-security issuer confirmation, third-party DMS, notification delivery, payments, authoritative FX, object-store retention and physical-erasure evidence remain optional provider/acceptance workstreams. They do not invalidate unrelated core ERP functionality.
- No paid hosting plan or backup service was introduced.



## Latest mainline verification after documentation merge — 13 December 2026

- Documentation-only merge commit: `d4c988a729ddd071805bf992444902a001833af2`; no application source changed.
- Exact-commit CI [#49159269466](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49159269466) passed all three jobs: backend/PostgreSQL integration, frontend typecheck/tests/build, and migration lifecycle/hardening.
- Managed Neon production migration [#49159269529](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49159269529) completed successfully, including encrypted pre-migration backup and Render API readiness HTTP 200.
- Encrypted daily backup, isolated restore and production-derived migration/RLS rehearsal [#49159269515](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49159269515) completed successfully. The source-compatible PostgreSQL 18.7/PostGIS 3.6.4 target passed extension installation, authenticated archive verification, decryption, restore, exact migration-history and extension parity, and isolated full migration/RLS/API rehearsal.
- Latest evidence artifacts:
  - Recovery evidence: `apexerp-neon-recovery-evidence-49159269515`, SHA-256 `a8b3547f6995487eb4bcfd5e446ce8d3f2ff5b047d7798523ed10cdc89bff7af`.
  - Migration rehearsal: `apexerp-neon-migration-rehearsal-49159269515`, SHA-256 `2e743f581c46a562052c8dfb2cc430917cb39d9456e679456e7262ed0d7dde1d`.
  - Encrypted backup: `apexerp-neon-backup-49159269515`, SHA-256 `716756da205193a8ab5ff3f8ed573c9fed5c13bf8bcc470d990ccad11986126e`.
- Latest measured recovery values: backup completed `2026-12-13T20:24:27Z`; restore started `20:25:44Z`; restore completed `20:25:45Z`; measured backup-age RPO 77 seconds; isolated restore duration 1 second; restore-start through RLS-enabled API readiness RTO 61 seconds. RPO measures the age of this backup in the controlled run, not the maximum loss window under daily scheduling. PITR is not available in this logical-backup test.
- The isolated rehearsal retained 65/65 migration IDs with zero history reconciliation writes, 163/163 tenant/company tables with RLS and FORCE RLS, 161 policies, 139 tenant-keyed tables, four complete company-to-tenant assignments, zero cross-tenant parent links, a verified non-owner runtime role, a valid signed context, forged-bypass rejection and API readiness HTTP 200. The production database was not modified by this rehearsal.
- A fresh read-only production check after the migration reported 65 migration rows, PostGIS 3.6.4, four companies mapped to four tenants, zero missing assignments, zero cross-tenant parent links, and production RLS still inactive (zero RLS-enabled tables and zero policies).
- Vercel reported `Deployment rate limited — retry in 24 hours` for documentation-only commit `d4c988a729ddd071805bf992444902a001833af2`. The deployed application code remains the successful Vercel build for `cb73ba8276dc12a953425c395cc439771e5de9bf`; no frontend source changed in the documentation merge and no paid plan was purchased.
- No paid Render, Neon or Vercel plan was introduced. Production RLS remains inactive and requires its own prerequisites and explicit authorisation.

