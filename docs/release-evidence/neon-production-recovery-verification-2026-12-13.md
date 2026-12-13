# Neon production recovery verification — 13 December 2026

**Result:** Passed  
**Workflow:** [Run 49158085700](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49158085700)  
**Machine-readable evidence:** [neon-production-recovery-verification-2026-12-13.json](./neon-production-recovery-verification-2026-12-13.json)

## Verified recovery

- Encrypted logical backup creation: passed.
- Backup checksum and keyed-authentication verification: passed.
- Decryption and isolated restore: passed.
- PostgreSQL source and restore target: 18.7.
- PostgreSQL extension catalog parity: passed; PostGIS 3.6.4.
- Restored migration history: all 65 migration IDs matched the reviewed source inventory.
- Production-derived migration and RLS rehearsal: passed.
- RLS-enabled and forced tables in the isolated restored clone: 163 / 163.
- Runtime role remained non-owner and non-superuser; signed RLS context passed and forged bypass was rejected.
- API readiness in the isolated rehearsal: HTTP 200.

## Tenant and data integrity

- Companies: 4; distinct tenants: 4.
- Company-to-tenant assignments complete: yes.
- Missing tenant assignments: 0.
- Cross-tenant parent links: 0.
- Invoice company-reference mismatches: 0.
- Tenant-key tables: 139; tenant policies: 161.

## Measured recovery objectives

| Measure | Result |
|---|---:|
| Measured backup age at restore start (test RPO) | 59 seconds |
| Restore operation duration | 1 second |
| Measured end-to-end rehearsal RTO | 60 seconds |

**Important limitation:** The 59-second RPO is the age of this particular consistent backup when the test restore began. It is not the maximum data-loss window under a daily backup schedule. Point-in-time recovery is not available on the current Neon configuration. The daily encrypted backup cadence therefore remains the operational recovery limitation.

## Production isolation

The restore and migration/RLS rehearsal ran against an isolated copy. The evidence records `productionDatabaseModified=false` and `productionRlsActivationPerformed=false`. The 163-table RLS result applies to the isolated restored clone; production RLS activation remains a separate operation.

The production migration workflow separately confirmed that all 65 migrations were already present, PostGIS was installed, the four authoritative tenant assignments were intact, and the Render API readiness endpoint returned successfully. No paid hosting or database tier was introduced.
