# ApexERP production Neon security and recovery assessment

**Assessment date:** 18 December 2026  
**Environment:** Neon Free, PostgreSQL 18.7  
**Project:** `apexerp-ms` (`crimson-lab-38309546`)  
**Production branch:** `production` (`br-broad-butterfly-adcwvczy`)  
**Evidence workflow:** [GitHub Actions run #51](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50306301455)  
**Workflow result:** Success — encrypted backup, isolated restore, migration rehearsal, RLS hardening, runtime-role validation and API readiness.

## 1. Production-derived recovery drill

A consistent logical backup was created from the direct Neon production endpoint. The backup workflow verified SHA-256 and keyed HMAC sidecars, encrypted the dump with AES-256-CBC/PBKDF2 (200,000 iterations), and uploaded the encrypted archive and metadata as a 30-day GitHub Actions artifact. The archive itself is not committed to this repository.

The archive was decrypted and restored into an isolated PostgreSQL 18.7/PostGIS 3.6.4 test database. The restore's per-schema object counts, table counts, migration history, RLS/policy counts, tenant-key tables, required core tables and extension versions matched the source. The isolated copy was then advanced through the reviewed migration chain and hardened; no production database changes were made.

| Measure | Observed result |
|---|---:|
| Backup completion | 2026-12-18 13:35:54 UTC |
| Restore start / completion | 13:36:53 / 13:36:54 UTC |
| Measured backup age at restore start (RPO sample) | 59 seconds |
| Database restore duration | 1 second |
| End-to-end restore-to-API-ready duration (RTO sample) | 79 seconds |
| API health after migration and RLS rehearsal | HTTP 200 |
| Production migration history at backup | 66 migrations |
| Reviewed branch migration inventory after rehearsal | 69 migrations |
| Migration IDs matched after rehearsal | Yes |
| RLS-enabled / forced tables after rehearsal | 163 / 163 |
| Tenant policies after rehearsal | 161 |
| Runtime role verified | Yes |
| Signed RLS context validated | Yes |
| Forged RLS bypass rejected | Yes |
| Company/tenant assignments complete | Yes — 4 companies / 4 tenants |
| Cross-tenant parent-company links | 0 |
| Production database modified | No |

**RPO/RTO interpretation:** the 59-second RPO figure is the age of this particular consistent daily backup when the restore began. It is not the maximum loss window under a daily schedule; the worst-case backup-based RPO can approach the backup interval. The 79-second RTO includes restore, migration reconciliation, EF migrations, RLS hardening, runtime-role provisioning and API boot. These are controlled test measurements, not a contractual production SLA.

The workflow evidence is retained in GitHub Actions artifacts. Artifact digests:

- Encrypted backup: `sha256:2a13f7717667f1d8e4c4801cc4fb63fa1c5e2327e421ba294b4626c4f88de669`
- Recovery evidence: `sha256:a2a33d941463b7034aef0bdc944c31a9cb137dc909943898453c440f1725be0`
- Migration rehearsal evidence: `sha256:f6edce1fe7b0d3dd4648e51fde324121d607de235a7533fa5f847b7ef0390ef4`

Machine-readable copies are committed beside this assessment:
- `neon-production-recovery-evidence-2026-12-18.json`
- `neon-production-migration-rehearsal-2026-12-18.json`

## 2. Live production security observations

Read-only project metadata and catalog queries were executed against the production branch.

| Control | Observed state |
|---|---|
| Runtime role `apex_app` | Login role; no superuser, BYPASSRLS, CREATEROLE, CREATEDB or replication privileges; no role memberships |
| Public base tables | 164 |
| RLS enabled / forced | 163 / 163 |
| Tables with RLS policies | 161 |
| Tables with RLS enabled but no policy | `ApexRlsContextSigningKeys`, `__EFMigrationsHistory` |
| Runtime role table privileges on those two tables | No SELECT or INSERT |
| Unprotected production branch | Yes |
| Project IP allowlist | Empty |
| Public connections blocked | No |
| PITR history window | 21,600 seconds (6 hours) |
| PITR change-history limit | 1 GiB |
| Automatic snapshot schedule | Not available |
| Manual snapshot inventory | One older manual snapshot |
| New manual snapshot created during this assessment | No |

The single manual snapshot is dated 9 December 2026. Neon metadata reports a one-snapshot limit and an estimated storage cost of USD 0.09/GB/month; no additional manual snapshot was created.

The older restored snapshot branch from 9 December is not current-schema recovery evidence: it contains only five migration-history rows and no RLS policies. The successful 18 December production-derived CI restore and migration rehearsal above supersedes that older drill for current-schema evidence.

## 3. Transport-security evidence boundary

The application startup code calls `PostgresConnectionStringNormalizer.Normalize` with `requireSsl: !isDevelopment`; production PostgreSQL URI connections therefore require TLS and downgrade modes are rejected.

However, the live production catalog query found no active `apex_app` sessions at the observation time. The Neon management-query session itself reported `pg_stat_ssl.ssl = false`; that session is not the application's connection. Consequently, the source-code TLS enforcement is verified, but a live application-session TLS handshake is **not** independently proven by this assessment. Capture that evidence from an active application connection before sign-off.

## 4. Outstanding security and recovery release gates

1. Protect the production branch and restrict public connectivity only after confirming the deployed API's required egress path and avoiding an application lockout.
2. Configure an appropriate IP allowlist after the API egress addresses are established; the allowlist is currently empty.
3. Obtain an active `apex_app` session and record its TLS version/cipher to prove application transport encryption at runtime.
4. Perform a separate PITR point-in-time restore drill. PITR is available for six hours but was not used or verified in this run.
5. Define and approve a recovery objective that acknowledges the daily logical-backup cadence and the six-hour Neon PITR window.
6. Review the two forced-RLS tables without policies and confirm that the absence of runtime-role privileges is intentional and remains compatible with key management and migration operations.
7. Obtain an independent security/recovery reviewer’s dated approval and signature.

## 5. Attestation status

<badge color="success">Technical recovery rehearsal passed</badge>

This record is a technical evidence summary of the successful CI run and read-only production observations. The backup's source metadata and archive were SHA-256/HMAC verified, and the GitHub artifacts have recorded SHA-256 digests. The document itself is **not a cryptographic signature or independent reviewer sign-off**. The accountable security/recovery reviewer must complete the final approval after the outstanding gates above are closed.

**Production change statement:** no production schema, data, branch-protection setting, IP allowlist, connection setting or snapshot setting was changed during this assessment.
