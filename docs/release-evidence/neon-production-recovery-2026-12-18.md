# Production Neon security and recovery evidence — 18 December 2026

**Scope:** read-only production configuration inspection plus two production-derived encrypted logical-backup restore rehearsals. The production database was not modified.

## Latest active-branch migration rehearsal

- Workflow run: [50306301455](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455)
- Branch commit used: fa9b8674a84ebb11958fb525a74c8c36d7c70010
- Backup completed: 2026-12-18 13:35:54 UTC
- Isolated restore started: 2026-12-18 13:36:53 UTC
- Measured backup-age RPO: **59 seconds** at restore start. This is the age of the consistent logical backup in this controlled test, not the maximum loss window under a daily schedule.
- Measured RTO: **79 seconds** from restore start through successful RLS-enabled API readiness, including migration reconciliation, EF migrations, RLS hardening, runtime-role provisioning and API boot.
- Restore duration excluding migration/API rehearsal: 1 second.
- Source production backup: 175 restored tables, 164 public tables, PostgreSQL 18.7, 66 source migrations, 161 tenant policies, 163 RLS-enabled and 163 RLS-forced public tables, 139 tenant-key tables, PostGIS present and extensions matched.
- Migration rehearsal: **PASS — restored production data upgraded through 69 migrations**.
- Post-rehearsal API health: HTTP 200.
- Post-rehearsal controls: 163 RLS-enabled/forced tables, 161 tenant policies, 139 tenant-key tables, runtime role verified, signed RLS context valid, forged bypass rejected, company/tenant assignments complete and zero cross-tenant parent links.
- Production database modified: **false**.
- Backup artifact SHA-256 digest: 2a13f7717667f1d8e4c4801cc4fb63fa1c5e2327e421ba294b4626c4f88de669.
- Artifacts (30-day GitHub Actions retention): recovery evidence ID 17231410848; migration rehearsal ID 17231261216; encrypted backup ID 17231096955.

The run's recovery JSON records 66 as the source migration count; the migration rehearsal log explicitly confirms upgrade through 69 migrations. These are different points in the same drill, not contradictory counts.

## Main-branch baseline rehearsal

Workflow run [50253966008](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50253966008) also succeeded on 18 December:
- Measured backup-age RPO: 48 seconds.
- Measured RTO: 81 seconds.
- Production-derived backup restored to an isolated PostgreSQL 18.7 target.
- Migration rehearsal passed through the 66 migrations then present on main.
- RLS, runtime role, signed RLS context, forged-bypass denial and API readiness passed.

## Current production Neon configuration (read-only)

Production project: apexerp-ms; branch: production.
- PostgreSQL 18.7; 66 migrations applied through 20261213110000_VersionDeploymentProfileApplications at inspection time.
- 164 public base tables; 163 have RLS enabled and forced. The only non-RLS table is PostGIS spatial_ref_sys.
- 161 public tables have explicit RLS policies. ApexRlsContextSigningKeys and __EFMigrationsHistory have forced RLS with no policies and no SELECT/INSERT privilege for apex_app; they are inaccessible to the runtime role.
- apex_app has no superuser, BYPASSRLS, CREATEROLE, CREATEDB or replication privileges and no role memberships.
- Production branch protection is disabled; IP allowlist is empty; public connections are enabled.
- PITR is available with a six-hour history window and 1 GiB change-history limit, but PITR was not used or verified in either drill.
- Automatic snapshot schedule is unavailable; manual snapshot limit is one. No manual snapshot was created. Manual snapshot storage is listed at USD 0.09/GB/month.
- A daily encrypted logical backup is configured in GitHub Actions; artifacts are retained for 30 days.
- Neon management-session pg_stat_ssl reported ssl=false. This is not proof of the deployed application's database connection TLS state; app-side TLS evidence remains required.

## What the evidence proves — and does not prove

**Proves:** a current production-derived logical backup can be decrypted, restored to an isolated PostgreSQL 18.7 target, migrated through the active branch's 69 migrations, hardened with RLS, booted with the restricted runtime role and validated through an authenticated API health check.

**Does not prove:** PITR restore, point-in-time selection, maximum RPO under the daily backup schedule, disaster recovery from a regional outage, production branch protection, private-only network access, application-side TLS, or production deployment of the 69-migration branch.

The measured 59-second RPO is a single backup-age observation. It must not be represented as a 59-second contractual RPO while the cadence is daily. The 79-second RTO is a controlled restore-to-health measurement, not a guaranteed production recovery SLA.

## Remaining production release gates

- [ ] Owner-approved application and administrator egress addresses before enabling the IP allowlist or disabling public connections.
- [ ] Verify application-side TLS and certificate validation from the deployed API.
- [ ] Establish an approved access/MFA plan and protect the production branch where the current plan supports it.
- [ ] Exercise Neon PITR from a selected point in time and retain the evidence; the six-hour window is not yet tested.
- [ ] Approve RPO/RTO targets and confirm daily encrypted artifact retention, off-platform retention and restore cadence meet them.
- [ ] Run the current exact-head backend/PostgreSQL, frontend, migration, recovery and browser acceptance suite.
- [ ] Apply migrations to production only through an approved controlled deployment, with a current backup and rollback plan.
- [ ] Obtain qualified independent accounting review and sign-off before publishing any report as independently reviewed.

No production configuration, schema, row data, branches or credentials were changed during this assessment.
