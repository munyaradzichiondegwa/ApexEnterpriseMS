# Production tenant-isolation rehearsal — 9 December 2026

## Scope and environment

This is an isolated rehearsal, not a production security change. A fresh Neon branch named `apexerp-release-isolation-rehearsal-20261209` was created from the Neon production branch after the approved four-company tenant assignments were present. The rehearsal branch ID is `br-dawn-union-adx3ysir`. No production RLS flags, policies, database roles, grants, or application connection settings were changed.

## Production baseline observed

- 131 public base tables.
- 98 tables have a UUID `CompanyId` column.
- 12 tables have a UUID `TenantId` column (some scope dimensions overlap).
- 24 tables have neither direct column and therefore require explicit parent-scope or global/control-plane treatment.
- Production RLS state at the start: 0 enabled, 0 forced; no public RLS policies.
- Production database role inventory did not contain `apex_app`. The current connection role was `neondb_owner`, which has `BYPASSRLS`; it is not an acceptable application runtime identity for RLS enforcement.
- Four company-to-tenant assignments are present and resolve to four distinct active customer organisations.

## Policy coverage change rehearsed

The PR branch's `backend/database/hardening/002_row_level_security.sql` now adds:

1. Inherited parent-row policies for 19 child tables, including journal lines, AP/AR invoice lines, payment allocations, payroll lines, goods receipt lines, workflow approvals, and other dependent records.
2. Read-only SELECT policies for the global reference catalogues `DeploymentProfiles`, `JurisdictionProfiles`, and `SubscriptionPlans`. No write policies are created for those catalogues.
3. RLS enabled and forced on `__EFMigrationsHistory` without a runtime policy, making migration history invisible to the application role.
4. Idempotent policy replacement so repeated hardening runs do not duplicate policies.

The child policy resolves the child foreign-key/reference value through its parent table. The parent table's own RLS policy then enforces the selected company and tenant context. The `SubAwardDisbursements` policy uses its required `SubAwardId` relationship to `SubAwards`; the live schema does not declare a corresponding FK constraint, so the policy still verifies parent-row existence at read/write time.

## Isolated execution results

The existing base RLS script and the additional child/global/control-plane policies were executed on the isolated branch. The child/global policy block was executed again to verify idempotency.

| Check | Result |
|---|---:|
| Public base tables | 131 |
| RLS enabled | 131 |
| FORCE RLS | 131 |
| Tables with explicit policies | 130 |
| Tables without policies | 1 — `__EFMigrationsHistory`, intentionally default-deny |
| Child-table inherited policies | 19 |
| Global reference catalogues | 3, SELECT-only |

A temporary test role `apex_rls_test` was created only on the isolated branch. It was NOLOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, and NOCREATEROLE. Under this role:

- Tenant 1 context returned only NevTech Technology and its one customer-organisation row.
- Tenant 2 context returned only RMZ and its one customer-organisation row.
- An absent tenant context returned zero company and customer-organisation rows.
- `__EFMigrationsHistory` returned zero rows.
- Direct reads of `JournalLines` and `ApInvoiceLines` returned zero rows in the test data.

The existing production JournalEntries/JournalLines and invoice-line tables were empty at the time of the audit. Therefore, the rehearsal verifies policy installation, parent-scope evaluation, and isolation of populated Companies/CustomerOrganisations, but it does not claim a positive child-row retrieval test. Existing PostgreSQL integration coverage in PR #58 separately exercises JournalEntry/JournalLine company query filtering.

## Production disposition

**RLS remains disabled in production.** The rehearsal does not authorize production activation because:

- The production application role `apex_app` is not yet present.
- The current Neon owner role has `BYPASSRLS`; FORCE RLS does not constrain a BYPASSRLS role.
- The production migration/schema reconciliation is incomplete: 7 EF migration IDs are recorded, 52 source migration IDs are absent from history, and a targeted comparison of the first 30 pending migrations found 73 expected tables/columns absent from the live catalog.
- The production Render connection must be verified to use a dedicated non-owner, NOBYPASSRLS role with transaction-local tenant/company/user context before RLS activation.
- Direct child-row positive/negative integration tests must run with seeded synthetic records and the exact production runtime role before rollout.

Do not enable production RLS, change the Render database connection identity, rotate any existing application-user passwords, or insert synthetic EF migration-history rows as part of this rehearsal. The PR workflow must pass against the updated hardening script, and the exact production schema repair must be reviewed and rehearsed before rollout.

## Related evidence

- [Production migration and recovery audit](neon-render-production-readiness-audit-2026-12-09.md)
- [Persistent-environment release gate](persistent-environment-release-gate.md)
- [Migration integrity audit](../MIGRATION_INTEGRITY_AUDIT.md)


## Positive and negative child-row isolation test — 9 December 2026

The isolated rehearsal branch was seeded with synthetic-only AccountingPeriods, a GL account, JournalEntries and JournalLines for NevTech and RMZ. No production data was used or changed. With the NOLOGIN/NOBYPASSRLS `apex_rls_test` role:

| Context | Visible journal entries | Visible journal lines | Visible debit total |
|---|---:|---:|---:|
| NevTech tenant + NevTech company | 1 | 1 | 10.00 |
| RMZ tenant + RMZ company | 1 | 1 | 20.00 |
| No tenant/company context | 0 | 0 | 0.00 |

Each tenant returned only its own parent journal and child journal line. The test also confirmed that the associated GL account was visible only in the matching company context. The synthetic rows exist only on the isolated rehearsal branch and are not production records.

This closes the positive/negative database-policy test for the journal parent/child relationship on the rehearsal branch. It does not substitute for authenticated application requests using the actual Render runtime role; that role remains absent from production.
