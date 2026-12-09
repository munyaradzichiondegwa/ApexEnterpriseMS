# Payroll currency migration — environment evidence record

Use one copy of this record for **each persistent database environment** that may receive the payroll-currency migrations. Keep completed records in the organisation's approved restricted release-evidence store; do not commit populated records to this repository.

## Environment identification

| Field | Value |
|---|---|
| Environment (staging / production / other) | |
| Database identifier (non-secret alias only) | |
| Audit date/time (UTC) | |
| Operator / role | |
| PostgreSQL version | |
| Read-only transaction confirmed | Yes / No |
| Audit script commit | |

## Read-only audit results

Copy only the aggregate output from `docs/sql/audit-payroll-currency-readiness.sql`. Do not include connection strings, passwords, employee details, payroll amounts, bank data, or row-level extracts.

| Check | Observed result |
|---|---|
| `PayrollRuns` table present | |
| `PayrollRuns.Currency` column present | |
| Data type / nullability / default | |
| Total payroll rows | |
| NULL currency rows | |
| NULL-or-blank currency rows | |
| Aggregate currency buckets and counts | |
| `20261127220000_AddPayrollRunCurrency` | APPLIED / NOT APPLIED |
| `20261127260000_RequirePayrollRunCurrency` | APPLIED / NOT APPLIED |

## Historical-currency evidence

- Approved source records used to establish historical payroll currency (reference only; no personal data):
- Reconciliation performed by:
- Exceptions or unresolved records:
- Evidence confirms whether the USD default reflects historical facts, rather than an automatic migration default: Yes / No

## Recovery and approval

| Control | Evidence / reference |
|---|---|
| Environment-specific backup completed and verified | |
| Restore / PITR test reference and measured RPO/RTO | |
| Migration SQL reviewed for this environment | |
| Application owner approval | |
| Finance / payroll owner approval | |
| DBA / release operator approval | |

## Decision

Select exactly one:

- [ ] **GO** — migration history, schema, payroll currency, authoritative historical evidence, and recovery controls are reconciled and approved.
- [ ] **NO-GO** — any required evidence is absent, ambiguous, inconsistent, or unresolved.

**A GO decision must not be inferred from CI or a zero-row development database.** If historical currency cannot be proven for existing payroll rows, do not apply the migration and do not assume USD. Resolve the records from authoritative approved source evidence first.

Decision owner:
Decision timestamp (UTC):
Release/change reference:


## Extended recovery and approval procedure

Complete the [persistent-environment release evidence gate](persistent-environment-release-gate.md) for every persistent database and use the [persistent-target recovery drill record](persistent-target-recovery-drill-record.md) to document each target's restore test. It defines the authoritative source hierarchy and per-run reconciliation, backup and WAL evidence, isolated PITR restore validation, measured RPO/RTO, independent witness, segregation of duties, and final release approvals. Keep completed sensitive records in the approved restricted evidence store, not in Git.
