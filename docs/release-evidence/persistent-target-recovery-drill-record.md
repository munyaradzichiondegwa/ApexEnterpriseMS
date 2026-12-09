# Persistent-target recovery drill record

**Store completed records in the approved restricted evidence repository. Do not commit completed records here.** Use a non-secret environment alias; never include endpoints, credentials, encryption keys, employee/payroll data, or backup contents.

## Target and change

| Field | Value |
|---|---|
| Environment alias (non-secret) | |
| Environment type | |
| Approved change / incident simulation reference | |
| Drill date (UTC) | |
| Operator and role | |
| Independent witness and role | |
| Approved RPO objective | |
| Approved RTO objective | |

## Backup and WAL evidence

| Check | Evidence / result |
|---|---|
| Backup artifact reference (restricted store) | |
| Backup type and completion time (UTC) | |
| SHA-256 checksum reference | |
| Encryption verified (Yes/No; evidence ref) | |
| Independent/off-site copy receipt | |
| WAL archive start/end coverage | |
| Latest successfully archived WAL segment (reference only) | |
| WAL archive gaps / resolution | |
| Recovery-key access test reference (no key material) | |

## Isolated restore

| Check | Evidence / result |
|---|---|
| Isolated recovery target alias | |
| Restore start time (UTC) | |
| Restore completion time (UTC) | |
| PITR target timestamp (UTC) | |
| Recovery point timestamp (UTC) | |
| Failure/incident simulation timestamp (UTC) | |
| Measured RPO | |
| Measured RTO | |
| Database integrity checks and result | |
| Schema / migration checks and result | |
| Application health / representative workflow checks | |
| Data-integrity comparison reference and result | |
| Confirmed live source was not modified (Yes/No) | |

## Independent review and approval

| Role | Name / identity in approval system | Evidence reference | Decision | UTC timestamp |
|---|---|---|---|---|
| DBA / database operator | | | | |
| Independent recovery witness | | | | |
| Application owner | | | | |
| Security / risk owner | | | | |
| Change authority / release manager | | | | |

## Outcome

- [ ] **PASS** — isolated restore and application validation succeeded; measured RPO/RTO meet approved objectives; independent review and approvals recorded.
- [ ] **FAIL / NO-GO** — any required evidence is absent, inconsistent, restore failed, objectives missed, or approval outstanding.

Exceptions and corrective-action references:

Final decision owner and role:

Final decision timestamp (UTC):

**Do not mark PASS based only on a CI fixture, backup creation, successful shell exit code, or unverified WAL status.**
