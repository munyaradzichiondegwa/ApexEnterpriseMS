# Operating ApexERP

This guide covers what a person running the system needs: first-time upgrade steps, configuration, backups and recovery, monitoring, and what to do when something needs attention.

## 1. Upgrading to this version (do these in order)

1. **Generate and commit the database migration.** The code now has new tables and columns (controls, automation, sign-in security). Until the migration is applied, sign-in fails because the `Users` table lacks the new lockout columns.
   ```powershell
   .\scripts\generate-migrations.ps1 -MigrationName ControlsAndAutomation     # Windows, uses Docker (no .NET SDK needed)
   ```
   ```bash
   ./scripts/generate-migrations.sh ControlsAndAutomation                     # macOS / Linux
   ```
   Open the generated file once. It should create the new tables and add columns; existing rows keep working (`IsPostable` defaults to true, `MatchStatus` to `NotRequired`). Commit it. The API applies migrations when it starts.
2. Run `cd frontend && npm install` (new dependency: `qrcode`, used to enrol authenticator apps).
3. Start the stack (`docker compose up --build`). Everyone must **sign in again** once: tokens are no longer kept in browser storage.
4. Sign in as an administrator and, under **Governance & Approvals**, set the approval limits, materiality thresholds and settings that suit the company (section 2). Under **Administration > Roles**, grant the new permissions to the right roles (section 3).
5. For production, follow `docker-compose.prod.yml` and sections 4 to 6.

## 2. Configuration reference

| Setting | Where | Default | Meaning |
|---|---|---|---|
| `Auth:RefreshTokenCookieOnly` | API | `true` | The refresh token lives only in an HttpOnly cookie and is not returned in the response body. |
| `Auth:CookieSameSite` | API | `Strict` | Use `None` only if the browser calls the API on a different site than the web app (not recommended; the web app proxies `/backend` so this is normally unnecessary). |
| `Security:TrustForwardedHeaders` | API | `false` | `true` only when all traffic comes through a proxy you control; then the real client IP is used for rate limiting and the audit trail. |
| `Security:RowLevelSecurity:Enabled` | API | `false` | Database-enforced tenant/company isolation. Requires the signed-context key below and the database-side key provisioned before enabling. Read section 5. |
| `APEX_RLS_CONTEXT_HMAC_KEY` | API + database provisioner | unset | Private HMAC-SHA256 key (at least 32 UTF-8 bytes) binding tenant, company, user, bypass state and expiry. Store only in the deployment secret manager; never expose to the browser or logs. |
| `Jobs:Enabled` | API | `true` | Background scheduler on or off for this instance. |
| `FDMS_DEVICE_KEY_PEM` | environment | unset | ZIMRA fiscal device private key. Unset = invoices are recorded as **not fiscalised**. |
| `NEXT_PUBLIC_API_URL`, `API_PROXY_TARGET` | web build | | Public API URL, and where the web server reaches the API to forward `/backend/*`. |
| `NEXT_PUBLIC_DIRECT_API` | web build | unset | `true` makes the browser call the API origin directly (then `Auth:CookieSameSite=None` and CORS credentials are required). |

**Per-company settings** (Governance > Settings; all optional, all audited):

| Key | Effect |
|---|---|
| `controls.allowSelfApproval` | `true` lets a preparer approve their own work. Leave off. |
| `ap.match.quantityTolerancePct`, `ap.match.priceTolerancePct` | Tolerance for the three-way match. |
| `ap.directPayment.maxAmount` | Payments above this must go through an authorised payment run. |
| `period.close.requireChecklist` | Every period needs its close checklist complete before it can be closed. |
| `gl.fx.rateTolerancePct`, `gl.fx.rateMaxAgeDays`, `gl.fx.roundingAccountId`, `gl.fx.roundingTolerance` | Foreign-currency rate validation and rounding-difference posting. Off until set. |
| `integrations.arControlAccountId` | Trade debtors account used when a provider payment becomes a receipt. |
| `recon.ap.accounts`, `recon.ar.accounts` (and `recon.<area>.accounts`) | Comma-separated control-account ids. If unset the reconciliation uses the account most used by that module and tells you which one. |

## 3. Permissions added

| Permission | Allows |
|---|---|
| `controls.approve` | Approve accruals, prepayments, contracts, impairments, stock write-downs, credit notes, ECL runs, petty cash |
| `ap.payments.authorise` | Authorise a payment run (must not be its preparer) |
| `ap.suppliers.verify-bank` | Verify a supplier bank-detail change |
| `controls.governance.manage` / `.approve` | Change settings, SoD rules, delegations, approval limits / approve materiality, policies, statutory rates |
| `controls.exceptions.review` | Independently review and close a control exception |
| `controls.reconciliation.signoff`, `controls.bank-rec.certify`, `controls.period.certify` | Sign off reconciliations, certify bank reconciliations, certify a period |
| `controls.evidence.manage` | Attach evidence |
| `public-sector.procurement-files.commercial.read` | Read commercial-in-confidence procurement file register entries |
| `public-sector.procurement-files.confidential.read` | Read confidential procurement file register entries |
| `public-sector.procurement-files.highly-confidential.read` | Read highly confidential procurement file register entries |
| `public-sector.procurement-retention.manage` | Record retention schedules, assess disposal eligibility and execute controlled file disposal |
| `public-sector.procurement-legal-hold.manage` | Place and release procurement legal holds |
| `public-sector.procurement-evidence.verify` | Verify procurement evidence and internal authority (or delegate that authority) |
| `integrations.manage` | Configure payment integrations and requeue dead letters |

The shared accounting process workspace follows the owning module's default permissions rather than a separate `automation.*` grant: `gl.read/write` covers accruals and prepayments, `ar.read/write` covers IFRS 15 revenue contracts, `fixed-assets.read/write` covers IAS 36 impairment, and `inventory.read/write` covers IAS 2 valuation. Cash-management preparation and read operations use `cashbank.read/write`; independent bank certification and petty-cash approval/replenishment continue to require the Controls permissions above.

The module permissions `automation.*`, `controls.*` and `integrations.*` also exist (read/write). Segregation-of-duties conflicts between these are checked when a role is created (header `X-Accept-SoD-Risk` records a justified exception).

## 3A. Procurement file governance

The Section 69 file register, retention, legal-hold and disposal workflow is documented in `docs/PROCUREMENT_FILE_GOVERNANCE.md`. The first-party provider codes are `APEX-EVIDENCE` for tender document storage and `APEX-EVIDENCE-AUTHORITY` for internal authority evidence. Grant the permissions above by role using least privilege; file classification is enforced by the API on every register read.

The first-party authority provider verifies ApexERP users and active delegations. It is not a connection to an external statutory identity registry. External statutory identity, PRAZ/e-GP and third-party DMS integrations require their published API specifications, endpoint trust configuration and credentials. Procurement content disposal removes online database content and retains an audit tombstone; it does not erase backup/WAL copies ahead of the configured infrastructure retention schedule.

## 3C. Neon Free backup and recovery boundary

The Neon Free backup workflow creates a daily encrypted PostgreSQL logical dump from the direct (unpooled) Neon endpoint, uploads the encrypted archive with its SHA-256 checksum and keyed HMAC sidecar as a GitHub Actions artifact, then verifies, decrypts and restores it into an isolated PostgreSQL/PostGIS service. The HMAC check detects ciphertext modification before decryption; the checksum detects transfer/storage corruption. The archive is encrypted with OpenSSL AES-256-CBC/PBKDF2 and the passphrase is supplied only through the GitHub Actions secret `APEXERP_BACKUP_PASSPHRASE`. The direct database URI is supplied through `NEON_DIRECT_DATABASE_URL`. Neither secret is written to the repository or emitted by the backup script.

This is a logical backup and restore test, not Neon WAL/PITR, and GitHub Actions artifact storage is not an independent off-site disaster-recovery vault. Artifact retention is limited by the workflow setting and GitHub account storage policy. The workflow is not considered operational until a real run against the configured database completes both backup and isolated restore. Do not treat the synthetic script test or normal application CI as proof of a production recovery drill.

## 3B. Core ERP production gate and optional external integrations

ApexERP's core ERP must remain usable without PRAZ/e-GP, statutory identity, qualified-signature, performance-security, third-party DMS, notification, payment-provider, authoritative FX or secure-erasure services. These integrations are optional capabilities, not prerequisites for starting the ERP or using unrelated finance, inventory, HR, sales, purchasing and internal procurement functions.

Run the signed production preflight from the repository root:

```bash
bash scripts/procurement-deployment-gate.sh
```

### Always-required production controls

- Production environment, HTTPS browser/API origins, strong non-placeholder JWT and separate runtime credentials.
- PostgreSQL RLS enabled and the API running as the least-privilege non-owner role.
- Encrypted backups and a successful isolated restore, using the recovery mechanism supported by the selected database service.
- Explicit `PRODUCTION_DATABASE_RECOVERY_MODE`: `managed_neon` for the current Render + Vercel + Neon topology, or `self_hosted_postgres` for a PostgreSQL server operated by the deployment owner.
- For `managed_neon`: direct/unpooled Neon backup connectivity, encryption key custody, a configured Neon Free history window (1–6 hours), and signed `neonBackupRestore` plus `neonHistoryWindow` evidence. No PostgreSQL server-side WAL or physical base-backup commands are required or supported by this profile.
- For `self_hosted_postgres`: WAL archiving and restore commands, a physical `pg_basebackup` archive, off-host retention, and a successful isolated replay test.
- Signed manifest, detached signature, pinned signer fingerprint, immutable production environment binding and current digest-pinned evidence.
- Measured recovery-point age and restore duration, signed in the profile-specific acceptance controls and within positive integer `PRODUCTION_RPO_TARGET_SECONDS` and `PRODUCTION_RTO_TARGET_SECONDS`. CI fixtures are never accepted as production evidence.

### Optional integration switches

Every switch defaults to `false`. Leave it false until the provider is contracted, configured, contract-tested, sandbox-verified and independently accepted. A switch set to true requires its provider configuration and accepted evidence in the signed manifest.

| Switch | Capability | Safe interim operation while disabled |
|---|---|---|
| `PRAZ_EGP_ACCEPTANCE_REQUIRED` | PRAZ / e-GP exchange | Prepare, review and export procurement packets; capture manual portal references as operator evidence. Do not claim publication or receipt. |
| `STATUTORY_IDENTITY_ACCEPTANCE_REQUIRED` | External statutory identity / delegation | Use internal company users, permissions and controlled delegations; do not label statutory identity as externally verified. |
| `QUALIFIED_SIGNATURE_ACCEPTANCE_REQUIRED` | Qualified signature and revocation | Keep internal approval workflow and original signature bytes/digests; signature-dependent execution remains blocked where legally required. |
| `PERFORMANCE_SECURITY_ACCEPTANCE_REQUIRED` | Independent issuer verification | Record instrument metadata and evidence; do not mark issuer authenticity as verified or execute contracts requiring unverified security. |
| `THIRD_PARTY_DMS_ACCEPTANCE_REQUIRED` | External DMS/object storage | Use the first-party tenant-scoped APEX-EVIDENCE repository and digest verification. |
| `NOTIFICATION_DELIVERY_ACCEPTANCE_REQUIRED` | External notification delivery | Queue immutable outbox intents and allow controlled manual dispatch; do not infer delivery from queue acceptance. |
| `PAYMENT_DISBURSEMENT_ACCEPTANCE_REQUIRED` | Bank/payment-provider disbursement | Use existing AP payment-run approval and export/manual bank execution with independent statement reconciliation; never mark paid from instruction creation alone. |
| `AUTHORITATIVE_FX_ACCEPTANCE_REQUIRED` | External authoritative FX feed | Use approved manual rates with source, timestamp, maker-checker and transaction snapshot; no inferred or stale rate. |
| `OBJECT_STORE_RETENTION_ACCEPTANCE_REQUIRED` | Third-party object-lock/version retention | Continue first-party evidence storage and configured backup controls; do not claim external WORM or object-version expiry. |
| `SECURE_ERASURE_ACCEPTANCE_REQUIRED` | Independent erasure verification | Keep logical disposal/tombstones and deny normal downloads; do not claim physical erasure from backups, WAL or replicas. |

Recovery evidence is mandatory, but the required mechanism is database-profile specific. WAL retention and PITR are mandatory only for `self_hosted_postgres`. For `managed_neon`, the gate instead requires a successful live Neon logical-backup/isolated-restore run and verified history-window evidence. Neither profile may substitute synthetic CI fixtures for production evidence.

### Provider configuration when enabling a capability

Only populate the corresponding credentials in the deployment secret manager when its switch is enabled:

- PRAZ/e-GP: `PRAZ_EGP_BASE_URL`, `PRAZ_EGP_CLIENT_ID`, `PRAZ_EGP_CLIENT_SECRET`, `PRAZ_EGP_CA_BUNDLE`.
- Statutory identity: `STATUTORY_IDENTITY_BASE_URL`, `STATUTORY_IDENTITY_CLIENT_ID`, `STATUTORY_IDENTITY_CLIENT_SECRET`, `STATUTORY_IDENTITY_CA_BUNDLE`.
- Qualified signatures: `QUALIFIED_SIGNATURE_TRUST_BUNDLE`, `QUALIFIED_SIGNATURE_REVOCATION_URL`.
- Performance security: `PERFORMANCE_SECURITY_BASE_URL`, `PERFORMANCE_SECURITY_CLIENT_ID`, `PERFORMANCE_SECURITY_CLIENT_SECRET`, `PERFORMANCE_SECURITY_CA_BUNDLE`.
- Third-party DMS: `PROCUREMENT_DMS_BASE_URL`, `PROCUREMENT_DMS_CLIENT_ID`, `PROCUREMENT_DMS_CLIENT_SECRET`, `PROCUREMENT_DMS_CA_BUNDLE`.
- Notifications: `NOTIFICATION_PROVIDER_BASE_URL`, `NOTIFICATION_PROVIDER_CLIENT_ID`, `NOTIFICATION_PROVIDER_CLIENT_SECRET`, `NOTIFICATION_PROVIDER_CALLBACK_SECRET`.
- Payments: `PAYMENT_DISBURSEMENT_BASE_URL`, `PAYMENT_DISBURSEMENT_CLIENT_ID`, `PAYMENT_DISBURSEMENT_CLIENT_SECRET`, `PAYMENT_DISBURSEMENT_CALLBACK_SECRET`.
- FX: `FX_RATE_SOURCE_BASE_URL`, `FX_RATE_SOURCE_CLIENT_ID`, `FX_RATE_SOURCE_CLIENT_SECRET`, `FX_RATE_SOURCE_CA_BUNDLE`.
- Object retention: `OBJECT_STORE_ENDPOINT`, `OBJECT_STORE_BUCKET`, `OBJECT_STORE_ACCESS_KEY`, `OBJECT_STORE_SECRET_KEY`, `OBJECT_STORE_VERSION_EXPIRY_POLICY_ID`, `OBJECT_STORE_IMMUTABLE_RETENTION_DAYS`.
- Secure erasure: `SECURE_ERASURE_VERIFIER_BASE_URL`, `SECURE_ERASURE_VERIFIER_CLIENT_ID`, `SECURE_ERASURE_VERIFIER_CLIENT_SECRET`, `SECURE_ERASURE_VERIFIER_CA_BUNDLE`.

The production GitHub Environment must contain `PRODUCTION_ACCEPTANCE_BUNDLE_B64`, a base64-encoded gzip tar archive containing `manifest.json`, `manifest.sig`, `public-key.pem` and the `evidence/` directory. It must also contain the pinned public-key SHA-256, target environment ID, recovery target variables and the normal production runtime/backup/WAL secrets referenced by the deployment workflow. Build the archive only after the target-environment drill; synthetic CI evidence must never be uploaded as production evidence. The deployment job executes the gate after GitHub Environment approval and before creating an SSH key or contacting the production host.

The signed manifest marks each disabled capability as `deferred` or `disabled`. Once enabled, its entry must be `accepted` and reference current, digest-pinned evidence. The gate rejects enabled integrations with missing credentials, trust material or acceptance evidence. The CI fixtures test this conditional logic only; they are not provider acceptance.

A disabled connector must also be disabled at the application capability/business-action boundary. The deployment switch is not permission to silently bypass a statutory requirement. If a particular transaction legally or contractually requires external verification, that transaction remains pending/blocked while the rest of the ERP continues operating.

The production Compose profile provisions the dedicated `apex_app` non-owner, non-superuser, `NOBYPASSRLS` API role and enables WAL archiving. Apply migrations and RLS hardening as database owner, provision the runtime role, then run the API as that role. A local restore or configured archive command is not proof of production PITR, immutable object retention or secure erasure.

## 4. Backups and recovery

* **Backups:** `scripts/backup.sh` creates the logical dump and `scripts/physical-backup.sh` creates a physical PostgreSQL base backup with streamed WAL. Both run daily through `backup-loop.sh`, are encrypted with the production passphrase, checksummed, copied off-host and pruned by the configured retention hooks. The physical base backup is the base image needed for WAL replay; the logical dump remains useful for logical restore but cannot be replayed with WAL. The deployment script synchronizes the current `scripts/`, `docker-compose.yml`, `docker-compose.prod.yml` and `backend/database/production/pg_hba.conf` from the tagged release to the remote `DEPLOY_PATH` before taking pre-deployment backups. It deliberately does not overwrite the remote `.env` containing production secrets. It permits password-authenticated replication only from private Docker bridge ranges to the non-published database port. The backup service uses the existing database owner/backup identity; the API remains on the separate least-privilege runtime role.
* **Logical restore test:** run `scripts/restore-test.sh` at least weekly (CI runs it too). It restores the logical dump into an isolated scratch database, checks its checksum, verifies ledger balance and the audit-log append-only guard, reports age/duration and cleans up the scratch database and decrypted dump.
* **PITR drill:** configure `POSTGRES_WAL_ARCHIVE_COMMAND` and `POSTGRES_WAL_RESTORE_COMMAND` against the same trusted off-host WAL archive; both commands must use PostgreSQL's `%p` and `%f` placeholders. Configure `PHYSICAL_BACKUP_FETCH_CMD` to retrieve the encrypted physical base backup and checksum sidecar into `PHYSICAL_BACKUP_DIR`. The backup service starts independently of PostgreSQL, so the recovery tools remain available when the primary database is down. After a physical base backup exists, run `docker exec apexerp-backup bash -lc 'PITR_SOURCE_AVAILABLE=false PITR_TARGET_TIME_UTC=2026-12-08T10:00:00Z PITR_REPORT_FILE=/backups/pitr-recovery-report.json bash /scripts/pitr-restore-test.sh'` with a real target later than the selected base backup and earlier than current UTC time. Set `PITR_SOURCE_AVAILABLE=false` for a disaster-recovery drill so the script uses only the retained physical backup and off-host WAL archive; set it true only when deliberately testing the live archive-switch path. The script fetches and verifies the physical backup, decrypts and restores it into an isolated PostgreSQL instance, replays WAL to the requested target and validates restored data. It measures RPO from the declared incident boundary to the latest replayed transaction and RTO from drill initiation through promotion and recovery-data validation. It fails closed if replay exceeds the requested target or incident boundary, a data assertion fails, or either measurement exceeds its approved target. The JSON report records recovery start/incident boundary, completion time, target, replay timestamp, base-backup identity, measured RPO/RTO and restored-table count. This is an isolated recovery test; it does not switch the live production database. Do not sign `pitrRecovery` evidence until the target-environment drill succeeds and an independent reviewer approves the report.
* **Recovery objectives:** there are no assumed production RPO/RTO defaults. The service owner must set positive integer `PRODUCTION_RPO_TARGET_SECONDS` and `PRODUCTION_RTO_TARGET_SECONDS` values reflecting business impact and available infrastructure. The signed production acceptance gate rejects any PITR report whose measured RPO or RTO exceeds those targets. The daily backup interval is not an RPO claim: continuous WAL archiving and the actual replay timestamp determine recovery-point loss. The logical `restore-test.sh` duration is not a PITR RTO measurement.
* **Logical recovery:** stop the API; restore a logical dump with `pg_restore --clean --if-exists --no-owner -d apexerp <backup>` (decrypt first with `openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE`); start the API and run Audit > Control self-tests and the Reconciliation workspace.
* **PITR recovery:** the drill script validates a separate isolated restore and produces evidence; it does not switch the live database. For a real incident, provision an isolated replacement PostgreSQL instance, retrieve the approved physical backup and WAL archive, restore to the approved recovery target, validate application data and tenant/RLS controls, then execute the documented infrastructure failover/switchover plan. Do not overwrite the failed primary or promote the drill instance automatically.
* Keep the **backup passphrase and database password in a password manager or secrets vault, not on the server**.

## 5. Row-level security (mandatory in production; optional for development)

ApexERP's database RLS policies use an HMAC-SHA256 signed context binding tenant, company, user, bypass state and expiry. The private signing key is stored in `ApexRlsContextSigningKeys`; the `apex_app` runtime role cannot read it. Raw session-variable changes and forged bypass flags fail closed.

**Production database policy state — 15 December 2026:** Neon has RLS enabled and forced on 163/164 public base tables, with 161 policies across 161 tables. Neon-managed PostGIS `spatial_ref_sys` is the sole table without RLS. `__EFMigrationsHistory` and `ApexRlsContextSigningKeys` are force-RLS with no policies, deliberately denying runtime access. The helper functions are installed; only the runtime role has the required EXECUTE grants.

# Operating ApexERP

This guide covers what a person running the system needs: first-time upgrade steps, configuration, backups and recovery, monitoring, and what to do when something needs attention.

## 1. Upgrading to this version (do these in order)

1. **Generate and commit the database migration.** The code now has new tables and columns (controls, automation, sign-in security). Until the migration is applied, sign-in fails because the `Users` table lacks the new lockout columns.
   ```powershell
   .\scripts\generate-migrations.ps1 -MigrationName ControlsAndAutomation     # Windows, uses Docker (no .NET SDK needed)
   ```
   ```bash
   ./scripts/generate-migrations.sh ControlsAndAutomation                     # macOS / Linux
   ```
   Open the generated file once. It should create the new tables and add columns; existing rows keep working (`IsPostable` defaults to true, `MatchStatus` to `NotRequired`). Commit it. The API applies migrations when it starts.
2. Run `cd frontend && npm install` (new dependency: `qrcode`, used to enrol authenticator apps).
3. Start the stack (`docker compose up --build`). Everyone must **sign in again** once: tokens are no longer kept in browser storage.
4. Sign in as an administrator and, under **Governance & Approvals**, set the approval limits, materiality thresholds and settings that suit the company (section 2). Under **Administration > Roles**, grant the new permissions to the right roles (section 3).
5. For production, follow `docker-compose.prod.yml` and sections 4 to 6.

## 2. Configuration reference

| Setting | Where | Default | Meaning |
|---|---|---|---|
| `Auth:RefreshTokenCookieOnly` | API | `true` | The refresh token lives only in an HttpOnly cookie and is not returned in the response body. |
| `Auth:CookieSameSite` | API | `Strict` | Use `None` only if the browser calls the API on a different site than the web app (not recommended; the web app proxies `/backend` so this is normally unnecessary). |
| `Security:TrustForwardedHeaders` | API | `false` | `true` only when all traffic comes through a proxy you control; then the real client IP is used for rate limiting and the audit trail. |
| `Security:RowLevelSecurity:Enabled` | API | `false` | Database-enforced tenant/company isolation. Requires the signed-context key below and the database-side key provisioned before enabling. Read section 5. |
| `APEX_RLS_CONTEXT_HMAC_KEY` | API + database provisioner | unset | Private HMAC-SHA256 key (at least 32 UTF-8 bytes) binding tenant, company, user, bypass state and expiry. Store only in the deployment secret manager; never expose to the browser or logs. |
| `Jobs:Enabled` | API | `true` | Background scheduler on or off for this instance. |
| `FDMS_DEVICE_KEY_PEM` | environment | unset | ZIMRA fiscal device private key. Unset = invoices are recorded as **not fiscalised**. |
| `NEXT_PUBLIC_API_URL`, `API_PROXY_TARGET` | web build | | Public API URL, and where the web server reaches the API to forward `/backend/*`. |
| `NEXT_PUBLIC_DIRECT_API` | web build | unset | `true` makes the browser call the API origin directly (then `Auth:CookieSameSite=None` and CORS credentials are required). |

**Per-company settings** (Governance > Settings; all optional, all audited):

| Key | Effect |
|---|---|
| `controls.allowSelfApproval` | `true` lets a preparer approve their own work. Leave off. |
| `ap.match.quantityTolerancePct`, `ap.match.priceTolerancePct` | Tolerance for the three-way match. |
| `ap.directPayment.maxAmount` | Payments above this must go through an authorised payment run. |
| `period.close.requireChecklist` | Every period needs its close checklist complete before it can be closed. |
| `gl.fx.rateTolerancePct`, `gl.fx.rateMaxAgeDays`, `gl.fx.roundingAccountId`, `gl.fx.roundingTolerance` | Foreign-currency rate validation and rounding-difference posting. Off until set. |
| `integrations.arControlAccountId` | Trade debtors account used when a provider payment becomes a receipt. |
| `recon.ap.accounts`, `recon.ar.accounts` (and `recon.<area>.accounts`) | Comma-separated control-account ids. If unset the reconciliation uses the account most used by that module and tells you which one. |

## 3. Permissions added

| Permission | Allows |
|---|---|
| `controls.approve` | Approve accruals, prepayments, contracts, impairments, stock write-downs, credit notes, ECL runs, petty cash |
| `ap.payments.authorise` | Authorise a payment run (must not be its preparer) |
| `ap.suppliers.verify-bank` | Verify a supplier bank-detail change |
| `controls.governance.manage` / `.approve` | Change settings, SoD rules, delegations, approval limits / approve materiality, policies, statutory rates |
| `controls.exceptions.review` | Independently review and close a control exception |
| `controls.reconciliation.signoff`, `controls.bank-rec.certify`, `controls.period.certify` | Sign off reconciliations, certify bank reconciliations, certify a period |
| `controls.evidence.manage` | Attach evidence |
| `public-sector.procurement-files.commercial.read` | Read commercial-in-confidence procurement file register entries |
| `public-sector.procurement-files.confidential.read` | Read confidential procurement file register entries |
| `public-sector.procurement-files.highly-confidential.read` | Read highly confidential procurement file register entries |
| `public-sector.procurement-retention.manage` | Record retention schedules, assess disposal eligibility and execute controlled file disposal |
| `public-sector.procurement-legal-hold.manage` | Place and release procurement legal holds |
| `public-sector.procurement-evidence.verify` | Verify procurement evidence and internal authority (or delegate that authority) |
| `integrations.manage` | Configure payment integrations and requeue dead letters |

The shared accounting process workspace follows the owning module's default permissions rather than a separate `automation.*` grant: `gl.read/write` covers accruals and prepayments, `ar.read/write` covers IFRS 15 revenue contracts, `fixed-assets.read/write` covers IAS 36 impairment, and `inventory.read/write` covers IAS 2 valuation. Cash-management preparation and read operations use `cashbank.read/write`; independent bank certification and petty-cash approval/replenishment continue to require the Controls permissions above.

The module permissions `automation.*`, `controls.*` and `integrations.*` also exist (read/write). Segregation-of-duties conflicts between these are checked when a role is created (header `X-Accept-SoD-Risk` records a justified exception).

## 3A. Procurement file governance

The Section 69 file register, retention, legal-hold and disposal workflow is documented in `docs/PROCUREMENT_FILE_GOVERNANCE.md`. The first-party provider codes are `APEX-EVIDENCE` for tender document storage and `APEX-EVIDENCE-AUTHORITY` for internal authority evidence. Grant the permissions above by role using least privilege; file classification is enforced by the API on every register read.

The first-party authority provider verifies ApexERP users and active delegations. It is not a connection to an external statutory identity registry. External statutory identity, PRAZ/e-GP and third-party DMS integrations require their published API specifications, endpoint trust configuration and credentials. Procurement content disposal removes online database content and retains an audit tombstone; it does not erase backup/WAL copies ahead of the configured infrastructure retention schedule.

## 3C. Neon Free backup and recovery boundary

The Neon Free backup workflow creates a daily encrypted PostgreSQL logical dump from the direct (unpooled) Neon endpoint, uploads the encrypted archive with its SHA-256 checksum and keyed HMAC sidecar as a GitHub Actions artifact, then verifies, decrypts and restores it into an isolated PostgreSQL/PostGIS service. The HMAC check detects ciphertext modification before decryption; the checksum detects transfer/storage corruption. The archive is encrypted with OpenSSL AES-256-CBC/PBKDF2 and the passphrase is supplied only through the GitHub Actions secret `APEXERP_BACKUP_PASSPHRASE`. The direct database URI is supplied through `NEON_DIRECT_DATABASE_URL`. Neither secret is written to the repository or emitted by the backup script.

This is a logical backup and restore test, not Neon WAL/PITR, and GitHub Actions artifact storage is not an independent off-site disaster-recovery vault. Artifact retention is limited by the workflow setting and GitHub account storage policy. The workflow is not considered operational until a real run against the configured database completes both backup and isolated restore. Do not treat the synthetic script test or normal application CI as proof of a production recovery drill.

## 3B. Core ERP production gate and optional external integrations

ApexERP's core ERP must remain usable without PRAZ/e-GP, statutory identity, qualified-signature, performance-security, third-party DMS, notification, payment-provider, authoritative FX or secure-erasure services. These integrations are optional capabilities, not prerequisites for starting the ERP or using unrelated finance, inventory, HR, sales, purchasing and internal procurement functions.

Run the signed production preflight from the repository root:

```bash
bash scripts/procurement-deployment-gate.sh
```

### Always-required production controls

- Production environment, HTTPS browser/API origins, strong non-placeholder JWT and separate runtime credentials.
- PostgreSQL RLS enabled and the API running as the least-privilege non-owner role.
- Encrypted backups and a successful isolated restore, using the recovery mechanism supported by the selected database service.
- Explicit `PRODUCTION_DATABASE_RECOVERY_MODE`: `managed_neon` for the current Render + Vercel + Neon topology, or `self_hosted_postgres` for a PostgreSQL server operated by the deployment owner.
- For `managed_neon`: direct/unpooled Neon backup connectivity, encryption key custody, a configured Neon Free history window (1–6 hours), and signed `neonBackupRestore` plus `neonHistoryWindow` evidence. No PostgreSQL server-side WAL or physical base-backup commands are required or supported by this profile.
- For `self_hosted_postgres`: WAL archiving and restore commands, a physical `pg_basebackup` archive, off-host retention, and a successful isolated replay test.
- Signed manifest, detached signature, pinned signer fingerprint, immutable production environment binding and current digest-pinned evidence.
- Measured recovery-point age and restore duration, signed in the profile-specific acceptance controls and within positive integer `PRODUCTION_RPO_TARGET_SECONDS` and `PRODUCTION_RTO_TARGET_SECONDS`. CI fixtures are never accepted as production evidence.

### Optional integration switches

Every switch defaults to `false`. Leave it false until the provider is contracted, configured, contract-tested, sandbox-verified and independently accepted. A switch set to true requires its provider configuration and accepted evidence in the signed manifest.

| Switch | Capability | Safe interim operation while disabled |
|---|---|---|
| `PRAZ_EGP_ACCEPTANCE_REQUIRED` | PRAZ / e-GP exchange | Prepare, review and export procurement packets; capture manual portal references as operator evidence. Do not claim publication or receipt. |
| `STATUTORY_IDENTITY_ACCEPTANCE_REQUIRED` | External statutory identity / delegation | Use internal company users, permissions and controlled delegations; do not label statutory identity as externally verified. |
| `QUALIFIED_SIGNATURE_ACCEPTANCE_REQUIRED` | Qualified signature and revocation | Keep internal approval workflow and original signature bytes/digests; signature-dependent execution remains blocked where legally required. |
| `PERFORMANCE_SECURITY_ACCEPTANCE_REQUIRED` | Independent issuer verification | Record instrument metadata and evidence; do not mark issuer authenticity as verified or execute contracts requiring unverified security. |
| `THIRD_PARTY_DMS_ACCEPTANCE_REQUIRED` | External DMS/object storage | Use the first-party tenant-scoped APEX-EVIDENCE repository and digest verification. |
| `NOTIFICATION_DELIVERY_ACCEPTANCE_REQUIRED` | External notification delivery | Queue immutable outbox intents and allow controlled manual dispatch; do not infer delivery from queue acceptance. |
| `PAYMENT_DISBURSEMENT_ACCEPTANCE_REQUIRED` | Bank/payment-provider disbursement | Use existing AP payment-run approval and export/manual bank execution with independent statement reconciliation; never mark paid from instruction creation alone. |
| `AUTHORITATIVE_FX_ACCEPTANCE_REQUIRED` | External authoritative FX feed | Use approved manual rates with source, timestamp, maker-checker and transaction snapshot; no inferred or stale rate. |
| `OBJECT_STORE_RETENTION_ACCEPTANCE_REQUIRED` | Third-party object-lock/version retention | Continue first-party evidence storage and configured backup controls; do not claim external WORM or object-version expiry. |
| `SECURE_ERASURE_ACCEPTANCE_REQUIRED` | Independent erasure verification | Keep logical disposal/tombstones and deny normal downloads; do not claim physical erasure from backups, WAL or replicas. |

Recovery evidence is mandatory, but the required mechanism is database-profile specific. WAL retention and PITR are mandatory only for `self_hosted_postgres`. For `managed_neon`, the gate instead requires a successful live Neon logical-backup/isolated-restore run and verified history-window evidence. Neither profile may substitute synthetic CI fixtures for production evidence.

### Provider configuration when enabling a capability

Only populate the corresponding credentials in the deployment secret manager when its switch is enabled:

- PRAZ/e-GP: `PRAZ_EGP_BASE_URL`, `PRAZ_EGP_CLIENT_ID`, `PRAZ_EGP_CLIENT_SECRET`, `PRAZ_EGP_CA_BUNDLE`.
- Statutory identity: `STATUTORY_IDENTITY_BASE_URL`, `STATUTORY_IDENTITY_CLIENT_ID`, `STATUTORY_IDENTITY_CLIENT_SECRET`, `STATUTORY_IDENTITY_CA_BUNDLE`.
- Qualified signatures: `QUALIFIED_SIGNATURE_TRUST_BUNDLE`, `QUALIFIED_SIGNATURE_REVOCATION_URL`.
- Performance security: `PERFORMANCE_SECURITY_BASE_URL`, `PERFORMANCE_SECURITY_CLIENT_ID`, `PERFORMANCE_SECURITY_CLIENT_SECRET`, `PERFORMANCE_SECURITY_CA_BUNDLE`.
- Third-party DMS: `PROCUREMENT_DMS_BASE_URL`, `PROCUREMENT_DMS_CLIENT_ID`, `PROCUREMENT_DMS_CLIENT_SECRET`, `PROCUREMENT_DMS_CA_BUNDLE`.
- Notifications: `NOTIFICATION_PROVIDER_BASE_URL`, `NOTIFICATION_PROVIDER_CLIENT_ID`, `NOTIFICATION_PROVIDER_CLIENT_SECRET`, `NOTIFICATION_PROVIDER_CALLBACK_SECRET`.
- Payments: `PAYMENT_DISBURSEMENT_BASE_URL`, `PAYMENT_DISBURSEMENT_CLIENT_ID`, `PAYMENT_DISBURSEMENT_CLIENT_SECRET`, `PAYMENT_DISBURSEMENT_CALLBACK_SECRET`.
- FX: `FX_RATE_SOURCE_BASE_URL`, `FX_RATE_SOURCE_CLIENT_ID`, `FX_RATE_SOURCE_CLIENT_SECRET`, `FX_RATE_SOURCE_CA_BUNDLE`.
- Object retention: `OBJECT_STORE_ENDPOINT`, `OBJECT_STORE_BUCKET`, `OBJECT_STORE_ACCESS_KEY`, `OBJECT_STORE_SECRET_KEY`, `OBJECT_STORE_VERSION_EXPIRY_POLICY_ID`, `OBJECT_STORE_IMMUTABLE_RETENTION_DAYS`.
- Secure erasure: `SECURE_ERASURE_VERIFIER_BASE_URL`, `SECURE_ERASURE_VERIFIER_CLIENT_ID`, `SECURE_ERASURE_VERIFIER_CLIENT_SECRET`, `SECURE_ERASURE_VERIFIER_CA_BUNDLE`.

The production GitHub Environment must contain `PRODUCTION_ACCEPTANCE_BUNDLE_B64`, a base64-encoded gzip tar archive containing `manifest.json`, `manifest.sig`, `public-key.pem` and the `evidence/` directory. It must also contain the pinned public-key SHA-256, target environment ID, recovery target variables and the normal production runtime/backup/WAL secrets referenced by the deployment workflow. Build the archive only after the target-environment drill; synthetic CI evidence must never be uploaded as production evidence. The deployment job executes the gate after GitHub Environment approval and before creating an SSH key or contacting the production host.

The signed manifest marks each disabled capability as `deferred` or `disabled`. Once enabled, its entry must be `accepted` and reference current, digest-pinned evidence. The gate rejects enabled integrations with missing credentials, trust material or acceptance evidence. The CI fixtures test this conditional logic only; they are not provider acceptance.

A disabled connector must also be disabled at the application capability/business-action boundary. The deployment switch is not permission to silently bypass a statutory requirement. If a particular transaction legally or contractually requires external verification, that transaction remains pending/blocked while the rest of the ERP continues operating.

The production Compose profile provisions the dedicated `apex_app` non-owner, non-superuser, `NOBYPASSRLS` API role and enables WAL archiving. Apply migrations and RLS hardening as database owner, provision the runtime role, then run the API as that role. A local restore or configured archive command is not proof of production PITR, immutable object retention or secure erasure.

## 4. Backups and recovery

* **Backups:** `scripts/backup.sh` creates the logical dump and `scripts/physical-backup.sh` creates a physical PostgreSQL base backup with streamed WAL. Both run daily through `backup-loop.sh`, are encrypted with the production passphrase, checksummed, copied off-host and pruned by the configured retention hooks. The physical base backup is the base image needed for WAL replay; the logical dump remains useful for logical restore but cannot be replayed with WAL. The deployment script synchronizes the current `scripts/`, `docker-compose.yml`, `docker-compose.prod.yml` and `backend/database/production/pg_hba.conf` from the tagged release to the remote `DEPLOY_PATH` before taking pre-deployment backups. It deliberately does not overwrite the remote `.env` containing production secrets. It permits password-authenticated replication only from private Docker bridge ranges to the non-published database port. The backup service uses the existing database owner/backup identity; the API remains on the separate least-privilege runtime role.
* **Logical restore test:** run `scripts/restore-test.sh` at least weekly (CI runs it too). It restores the logical dump into an isolated scratch database, checks its checksum, verifies ledger balance and the audit-log append-only guard, reports age/duration and cleans up the scratch database and decrypted dump.
* **PITR drill:** configure `POSTGRES_WAL_ARCHIVE_COMMAND` and `POSTGRES_WAL_RESTORE_COMMAND` against the same trusted off-host WAL archive; both commands must use PostgreSQL's `%p` and `%f` placeholders. Configure `PHYSICAL_BACKUP_FETCH_CMD` to retrieve the encrypted physical base backup and checksum sidecar into `PHYSICAL_BACKUP_DIR`. The backup service starts independently of PostgreSQL, so the recovery tools remain available when the primary database is down. After a physical base backup exists, run `docker exec apexerp-backup bash -lc 'PITR_SOURCE_AVAILABLE=false PITR_TARGET_TIME_UTC=2026-12-08T10:00:00Z PITR_REPORT_FILE=/backups/pitr-recovery-report.json bash /scripts/pitr-restore-test.sh'` with a real target later than the selected base backup and earlier than current UTC time. Set `PITR_SOURCE_AVAILABLE=false` for a disaster-recovery drill so the script uses only the retained physical backup and off-host WAL archive; set it true only when deliberately testing the live archive-switch path. The script fetches and verifies the physical backup, decrypts and restores it into an isolated PostgreSQL instance, replays WAL to the requested target and validates restored data. It measures RPO from the declared incident boundary to the latest replayed transaction and RTO from drill initiation through promotion and recovery-data validation. It fails closed if replay exceeds the requested target or incident boundary, a data assertion fails, or either measurement exceeds its approved target. The JSON report records recovery start/incident boundary, completion time, target, replay timestamp, base-backup identity, measured RPO/RTO and restored-table count. This is an isolated recovery test; it does not switch the live production database. Do not sign `pitrRecovery` evidence until the target-environment drill succeeds and an independent reviewer approves the report.
* **Recovery objectives:** there are no assumed production RPO/RTO defaults. The service owner must set positive integer `PRODUCTION_RPO_TARGET_SECONDS` and `PRODUCTION_RTO_TARGET_SECONDS` values reflecting business impact and available infrastructure. The signed production acceptance gate rejects any PITR report whose measured RPO or RTO exceeds those targets. The daily backup interval is not an RPO claim: continuous WAL archiving and the actual replay timestamp determine recovery-point loss. The logical `restore-test.sh` duration is not a PITR RTO measurement.
* **Logical recovery:** stop the API; restore a logical dump with `pg_restore --clean --if-exists --no-owner -d apexerp <backup>` (decrypt first with `openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE`); start the API and run Audit > Control self-tests and the Reconciliation workspace.
* **PITR recovery:** the drill script validates a separate isolated restore and produces evidence; it does not switch the live database. For a real incident, provision an isolated replacement PostgreSQL instance, retrieve the approved physical backup and WAL archive, restore to the approved recovery target, validate application data and tenant/RLS controls, then execute the documented infrastructure failover/switchover plan. Do not overwrite the failed primary or promote the drill instance automatically.
* Keep the **backup passphrase and database password in a password manager or secrets vault, not on the server**.

## 5. Row-level security (mandatory in production; optional for development)

ApexERP's database RLS policies use an HMAC-SHA256 signed context binding tenant, company, user, bypass state and expiry. The private signing key is stored in `ApexRlsContextSigningKeys`; the `apex_app` runtime role cannot read it. Raw session-variable changes and forged bypass flags fail closed.

**Production database policy state — 15 December 2026:** Neon has RLS enabled and forced on 163/164 public base tables, with 161 policies across 161 tables. Neon-managed PostGIS `spatial_ref_sys` is the sole table without RLS. `__EFMigrationsHistory` and `ApexRlsContextSigningKeys` are force-RLS with no policies, deliberately denying runtime access. The helper functions are installed; only the runtime role has the required EXECUTE grants.

**API activation is live:** Render deployment `dep-dcgqt329lscs73dn42o0` runs commit `218dd537fcb66396e6008a9014618d5f07fe77e7` on the existing Free plan. `Security__RowLevelSecurity__Enabled=true`. The service is subject to Render Free idle spin-down: after the 21:18:59 UTC deployment, the process shut down at 21:33:59 UTC with no `server_failed` event; Render documents a 15-minute idle threshold and an approximately one-minute wake-up. No paid always-on plan or keep-alive job was added. The API normalises Neon pooled connection strings to the direct endpoint when RLS is enabled. Production activity shows the Render `apex_app` sessions from direct private client addresses, with no `application_name=pgbouncer` on those runtime sessions. A separate idle PgBouncer loopback backend was visible after a management SQL inspection and its last query was a pool-reset command; it is not identified as a Render runtime connection. No Render application session was observed using the transaction pooler after deployment. Readiness requests return HTTP 200 and the post-deployment application log window contains no warning/error events.

**Runtime role:** `apex_app` is LOGIN, non-owner, non-superuser, `NOBYPASSRLS`, `NOCREATEDB` and `NOCREATEROLE`. It cannot read the signing-key table or EF migration history.

**Live direct-login database probes:** a Neon transaction authenticated directly as `apex_app` returned `session_user = current_user = apex_app`, `rolsuper=false` and `rolbypassrls=false`. The role sees zero Companies without signed context. A forged tenant/company/user context with `app.rls_bypass=true` fails HMAC validation, the bypass helper returns false, and zero Companies remain visible. The runtime role has no SELECT privilege on migration history or signing-key storage. These probes verify database fail-closed behaviour; they do not substitute for authenticated end-user API tests.

**Child-table write policy audit:** 19 child-table policies allow a valid signed system bypass in their `USING` predicate but retain a parent-existence predicate in `WITH CHECK`; the write predicate does not include the bypass function. This is catalog-level evidence. Populated production child-row write acceptance remains outstanding.

### Built-in scheduler production evidence

The API-hosted `ScheduledJobRunner` is executing against production under the direct `apex_app` connection. The latest record for each of the eight scheduled job codes is `Succeeded`: accrual reversal, prepayment amortisation, revenue recognition, control detection, control self-tests, procurement award-publication deadlines, nightly subledger reconciliation and integration retries. The latest control self-test run reports 8/8 passed; the latest nightly reconciliation reports 6/6 reconciled; the integration retry job completed successfully at 21:30 UTC on 15 December. Historical failed records through 13 December reference schema objects/columns that were absent at that time; the latest run for each affected job code is successful.

This verifies the built-in scheduled-job path, not the separate external tenant-lifecycle worker. Render has no background-worker service and the API environment does not contain `OPERATIONS_WORKER_URL` or `OPERATIONS_WORKER_SECRET`; lifecycle dispatch to that external worker remains unavailable and must not be represented as complete.

### Remaining live acceptance

1. Exercise authenticated tenant A and tenant B reads/writes through the deployed API, including cross-tenant identifier denial.
2. Verify company switching changes only the legal entity inside the same Customer Organisation and cannot switch tenant scope.
3. Exercise populated child-table inserts/updates with valid and invalid parent relationships; confirm invalid relationships are rejected even for signed system-scope operations.
4. Verify external tenant-lifecycle dispatch only after its worker service and authenticated endpoint are configured and independently accepted.
5. Recheck the old idle PgBouncer backend has not received new application work; do not terminate it merely because it is an old idle session.

Do not claim end-user tenant-isolation acceptance complete until these checks pass. Keep database RLS policies installed. If the API must be placed on safety hold, set the API flag false and redeploy; do not run `002_row_level_security_disable.sql` unless a separately approved decision is made to remove database policies.

## 6. Monitoring and alerts

| Check | How | Alert when |
|---|---|---|
| API alive and database reachable | `GET /health/ready` (the compose health check uses it) | non-200 for 2 minutes |
| Backup freshness and restore | `scripts/restore-test.sh` exit code | any failure |
| Failed jobs | Integrations & Jobs > Background jobs; dashboard "job failures" | any failure in 24 h |
| Dead-lettered payment messages | Integrations > Messages, dashboard | any |
| Control exceptions | Dashboard, Audit > Exceptions | any critical, or overdue |
| Failing integrity tests | Audit > Control self-tests (runs nightly) | any failure |
| Sign-in abuse | Audit log actions `Auth.AccountLocked`, `Auth.RefreshReuseDetected`; HTTP 429 counts | spikes |
| Every request | `X-Correlation-Id` is returned and appears on every log line | use it to follow one request through the logs |

Logs go to the container's standard output (rotated by `docker-compose.prod.yml`); ship them to your log service. Build alerts on the audit-log actions above and on `health/ready`; the application surfaces the rest on the dashboard.

## 7. Runbooks

* **A user is locked out.** Administration > Users > Unlock (audited). Lockout is 5 failed attempts, then 5, 10, 20, 40, 60 minutes.
* **A user lost their phone.** Use a recovery code; if none, an administrator resets MFA (Governance, audited) and the user re-enrols under Account Security.
* **A suspected stolen session.** `Auth.RefreshReuseDetected` already ended that session family. Deactivating a user revokes all their sessions at once.
* **A job failed.** Integrations & Jobs > Background jobs shows the message. Fix the cause, then "Run due jobs now": a failed run retries up to three times, and a run that succeeded is never repeated.
* **A payment message is dead-lettered.** Read the problem (usually: invoice number not found, currency mismatch, no settlement account), fix it, then Try again.
* **Period will not close.** Period close shows which step blocks it. Blocked automatic steps resolve themselves when their condition is met; waivers need a written reason and are audited.
* **A reconciliation shows a difference.** Explain it (at least 15 characters) so a second person can review and sign off; it is never hidden.

## 8. Things that need your input (cannot be built without them)

* **ZIMRA fiscalisation.** Signing, canonical payloads, QR and the retry/72-hour rules are built. Submitting to ZIMRA needs the registered device, its key (`FDMS_DEVICE_KEY_PEM`), and ZIMRA's current API specification and certificate: implement `IFdmsGateway` and register it. Until then every invoice is honestly recorded as not fiscalised.
* **Provider-specific payment formats.** The webhook pipeline (signature check, idempotency, receipt posting, retry, dead letters, reconciliation) is built around a signed-JSON envelope. If EcoCash, OneMoney, PayNow, ZimSwitch or a bank sends a different format or signature scheme, add one `IPaymentProviderAdapter` class for it once you have their specification and sandbox credentials. Initiating payments (outbound) needs the providers' APIs as well.
* **Statutory rates and loss rates.** The product does not decide these for you. Enter NSSA/AIDS-levy rates (with the notice they come from) under Governance > Statutory rates, and the credit-loss matrix from your own history under Receivables controls. The figures shown on screen are examples only.
* **Hosting.** `docker-compose.prod.yml` and `.github/workflows/deploy.yml` assume a Docker host reachable by SSH and GitHub Environments named `staging` and `production` (add required reviewers to `production`). Offsite backup storage, TLS and DNS are yours to provide.


### Signed acceptance manifest v2 — evidence bundle requirements

The production preflight now requires manifest schema version 2. In addition to the detached signature and pinned signer fingerprint, set:

- `PRODUCTION_ENVIRONMENT_ID`: immutable identifier for the exact production target (for example, the hosting account/project/environment ID, not a display label).
- `PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR`: read-only directory containing the evidence files referenced by the signed manifest.

Each mandatory control, including `walRetention` and `pitrRecovery`, must include `status`, `evidenceReference`, `evidenceFile` (relative path inside the evidence directory), `evidenceSha256` (SHA-256 of the exact file bytes), `verifiedAtUtc`, `expiresAtUtc`, `verificationMethod` and `testRunReference`. For `pitrRecovery`, the signed control must additionally include `drillCompletedAtUtc`, `measuredRpoSeconds` and `measuredRtoSeconds`; the measurements must not exceed `PRODUCTION_RPO_TARGET_SECONDS` and `PRODUCTION_RTO_TARGET_SECONDS`. The production deploy workflow supplies the signed bundle to the gate after the GitHub production-environment approval and before SSH deployment. Once the gate passes, `scripts/deploy.sh` takes both a logical dump and a physical base backup; either backup failing is now a hard stop before the production image is changed. The gate rejects missing or path-escaping files, digest mismatches, malformed/future timestamps, expired evidence, evidence that outlives the manifest, recovery metrics outside target, and a manifest bound to a different production environment. The manifest approval and each evidence validity window must be current at gate execution.

Generate the manifest and detached signature only after the independent acceptance reviewer has checked the evidence bundle. Keep the evidence directory read-only for the release operator; any evidence-byte change requires a new digest, manifest signature and approval. CI uses synthetic fixtures solely to test the verifier. A passing CI fixture is not production acceptance, provider connectivity, a PITR drill or secure-erasure certification.


## WAL archive freshness monitoring

The production backup service runs `scripts/wal-archive-health.sh` every `WAL_MONITOR_INTERVAL_SECONDS` (default 60 seconds) through `scripts/backup-loop.sh`, independently of its daily logical/physical backup schedule. The same probe can also be run manually. It checks PostgreSQL `archive_mode`, configured `archive_command`, the age of `pg_stat_archiver.last_archived_time`, and the archiver's cumulative `failed_count`. It exits non-zero on disabled/misconfigured archiving, a stale or future-dated archive timestamp, invalid settings, or failures above the configured threshold. It can write a machine-readable report with `WAL_ARCHIVE_HEALTH_REPORT`.

Configure `WAL_ARCHIVE_MAX_AGE_SECONDS` (default 300) and `WAL_ARCHIVE_MAX_FAILURES` (default 0) to match the database's WAL generation rate and approved operational policy. Alert on every non-zero exit; investigate archive destination permissions, capacity, credentials and network errors before resetting PostgreSQL archiver statistics. A healthy probe proves recent archive activity only: it does not prove off-host retention, immutable storage, successful PITR, or production RPO/RTO. Keep those as separate signed acceptance controls.


The backup service writes a `[wal-monitor] PASS` line on healthy checks and an `[backup-loop] ALERT` line on a failed check. Forward these container logs to the production alerting system and alert on every `ALERT` or `FAIL` line. The loop continues monitoring after a failed probe; it does not silently mark the production acceptance control as passed.


The scheduler persists the last attempted UTC backup date in `BACKUP_LAST_RUN_FILE` (default `/backups/.last-backup-day`, on the persistent backup volume). This prevents a backup-container restart after the scheduled time from launching a second full backup set on the same UTC day. If the marker cannot be persisted, the scheduler logs an alert and does not start the scheduled backup pair.


## Operational alert delivery

The backup service sends critical notifications for failed WAL archive checks, logical backup failures, physical base-backup failures and inability to persist the daily schedule marker. Configure `OPS_ALERT_WEBHOOK_URL` as an HTTPS endpoint in the production secret store; optionally set `OPS_ALERT_WEBHOOK_TOKEN` for bearer authentication. The webhook receives JSON containing service, severity, message and UTC occurrence time. The endpoint, token and response body are never written to logs. Delivery failures are logged locally as `[ops-alert] FAIL`; the monitoring platform must also alert on those failures. CI tests the request contract with a mock HTTP client; it does not prove the production receiver accepted a message.


## 9. Managed Neon Free database backups (Render + Vercel deployment)

The current hosted topology is Vercel frontend + Render API + Neon PostgreSQL. The self-hosted `docker-compose.prod.yml` WAL-archiving and physical-base-backup configuration applies only when PostgreSQL is operated on a host you control. Do not apply those PostgreSQL server settings to Neon: Neon manages the database server and does not expose its WAL archive commands or physical base-backup interface to this application.

A Free-plan recovery path is provided by `.github/workflows/neon-free-backup.yml`:

- Daily scheduled execution at 02:15 UTC, with manual workflow dispatch.
- Direct/unpooled Neon connection for `pg_dump`. The workflow rejects a hostname containing `-pooler`.
- Custom-format logical dump, structural archive validation, AES-256-CBC encryption using PBKDF2, SHA-256 sidecar and GitHub Actions artifact storage for 30 days.
- A separate job downloads the encrypted artifact, verifies its SHA-256 checksum and keyed HMAC, decrypts it and restores it into an isolated PostGIS/PostgreSQL service. It never connects to or modifies the production database during restore. Restore acceptance additionally checks that EF Core migration history exists, tenant RLS policies are present, PostGIS is installed, and the seven core organisation, identity, ledger and procurement tables are restored.
- On successful restore, the workflow emits a JSON evidence report containing the backup timestamp, measured backup age at restore start (RPO estimate), measured restore-and-validation duration (RTO), restored table count, workflow URL and uploaded backup artifact digest. This report is evidence input; it must still be independently reviewed and included in the signed production manifest.
- The CI workflow separately tests the backup script's endpoint validation, encryption/decryption, checksum and HMAC tamper detection.

### One-time secret configuration

In the repository's GitHub Actions secrets, configure:

| Secret | Value |
|---|---|
| `NEON_DIRECT_DATABASE_URL` | Neon connection URI using the direct hostname (remove `-pooler` from the pooled hostname shown in the Neon connection details), port 5432, database and role, with SSL required. Use the existing authorised password; this workflow does not require changing or rotating it. Store the URI only as a GitHub Actions secret and never commit or log it. |
| `APEXERP_BACKUP_PASSPHRASE` | A unique randomly generated passphrase of at least 24 characters. Keep a separately secured recovery copy; losing it makes encrypted backups unusable. |

Never commit either value or paste the replacement database password into a chat or issue. The direct Neon URI must be tested by the workflow; do not substitute the pooled Render application URI.

### Neon Free history setting and recovery boundaries

The production Neon project is currently configured with a **6-hour history window** (21,600 seconds). The Free plan limits retained change history to **1 GiB**; managed instant restore/Time Travel is available within those limits. The latest backup/restore rehearsal used a logical backup, not a Neon PITR restore, so provider capability is available but a dedicated PITR restore has not yet been verified. Do not select a paid plan.

The independent encrypted logical backup runs daily. Its nominal backup-age exposure can approach 24 hours immediately before the next successful run; Neon’s six-hour managed history window is a separate short-term recovery option. The owner-approved RPO target must reflect the daily backup cadence and the business’s tolerance for loss; do not silently set a 24-hour RPO if the business cannot tolerate it.

Neon Free does not provide automated snapshot schedules. One manual snapshot is available, but storage is billed at **US$0.09 per GB-month**; no manual snapshot has been created. GitHub Actions backup artifacts are retained for 30 days and consume the repository’s artifact-storage allowance. The latest confirmed full backup/restore/RLS rehearsal is [workflow #49345847859](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49345847859): measured backup-age RPO was 44 seconds, logical restore duration was 1 second, and end-to-end RTO through RLS-enabled API readiness was 58 seconds on an isolated production-derived copy. These are rehearsal measurements, not approved production SLOs or a live incident recovery test. The recovery evidence merger is being corrected so the backup artifact carries the same end-to-end RTO field required by the deployment gate; a fresh post-change run must pass before signed recovery acceptance.

The workflow is intentionally fail-closed when secrets are missing, the URI is pooled, encryption fails, the artifact is absent, its checksum/HMAC fails, or restore fails. It does not trigger a production deployment or alter the production database. It runs on pushes to `main` when the backup workflow or backup script changes, on the daily schedule, or by manual dispatch; both jobs are restricted to `refs/heads/main`, so feature-branch code cannot receive the production database credential or backup passphrase. The first main-branch attempt, [run #48093499291](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48093499291), failed before creating a dump because the repository secrets `NEON_DIRECT_DATABASE_URL` and `APEXERP_BACKUP_PASSPHRASE` were empty or missing. Configure both under GitHub **Settings → Secrets and variables → Actions → Repository secrets**. `NEON_DIRECT_DATABASE_URL` must be the existing authorised Neon credential in a direct/unpooled TLS URI (not the `-pooler` hostname); this does not require changing the database password. `APEXERP_BACKUP_PASSPHRASE` is a separate encryption passphrase of at least 24 characters, not the database password. Do not paste either value into chat, commit them, or put them in tracked files. Once configured, rerun the workflow; only a successful backup plus isolated restore and its evidence artifact can close this control.

### Managed-host deployment gate

For the Render + Vercel + Neon topology, set `PRODUCTION_DATABASE_RECOVERY_MODE=managed_neon`. The signed release evidence must include `neonBackupRestore` (actual workflow URL, backup artifact SHA-256 digest, backup completion time, successful isolated restore, measured RPO/RTO and independent reviewer) and `neonHistoryWindow` (evidence of the actual Free-plan history setting, 1–6 hours). The gate validates both controls and does not require self-hosted WAL commands. It also checks the recorded restore-start/restore-completion timestamps against the reported RPO/RTO, and rechecks the backup's current age at deployment against the approved RPO target; a once-valid drill cannot authorise deployment from a now-stale backup. The dedicated `.github/workflows/deploy-managed-host.yml` workflow runs only for `main` or a versioned `v*` release tag; it waits for the GitHub `production` Environment approval, verifies the signed bundle, triggers the Render and Vercel deployment hooks, and checks both HTTPS health endpoints. A workflow file referencing `environment: production` does not itself create required reviewers: repository administrators must configure and verify the Environment protection rule. The merge does not invoke this workflow. Configure `RENDER_DEPLOY_HOOK_URL`, `VERCEL_DEPLOY_HOOK_URL`, `API_HEALTH_URL` and `FRONTEND_HEALTH_URL` as production Environment secrets. Render's existing runtime database configuration is not overwritten; the existing Neon credential is reused unchanged. The Render release preflight requires the configured ApexEnterpriseMS web service to remain on the approved **Free** plan; no paid Render plan is required or permitted by this deployment profile. It separately requires Render automatic deploy-on-commit to be Off so that only the approved controlled release workflow can trigger deployment. The workflow verifies the service identity and Free plan and fails closed if either differs.

The separate `.github/workflows/deploy.yml` remains the self-hosted Compose deployment path and explicitly selects `self_hosted_postgres`. Do not use it for the managed Render/Vercel/Neon topology.

**Observed current provider setting — 15 December 2026:** Render's live service configuration reports `autoDeploy=yes` and `autoDeployTrigger=commit` for the `main` branch. This does not satisfy the signed deploy-hook workflow's preflight requirement that automatic deployment be Off. The current cycle did not change this setting; main-branch commits can still initiate Render deployments independently of the signed production Environment approval workflow.

**Important release-order control:** automatic provider Git-push deployment was not verified before PR #53 merged. The Vercel GitHub status reported `Deployment rate limited — retry in 24 hours`; this is not proof that no deployment occurred. Before any further release, disable automatic Git-push deployment from `main` in both Render and Vercel, inspect provider deployment history for the merge commit, and confirm the running API/frontend commit. Use only the approved deploy hooks after the signed acceptance gate. Do not assume the merge itself was a successful deployment.

For the managed-host workflow, configure these additional **production Environment** secrets without changing the existing Render database credential:

| Secret | Purpose |
|---|---|
| `JWT_SECRET` | Existing production JWT signing secret (at least 48 characters; never printed by the workflow) |
| `FRONTEND_ORIGIN` | Exact HTTPS Vercel application origin |
| `NEXT_PUBLIC_API_URL` | HTTPS Render API origin |
| `PRODUCTION_ENVIRONMENT_ID` | Stable identifier for this production deployment |
| `PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256` | Pinned SHA-256 fingerprint for the acceptance-signing public key |
| `PRODUCTION_ACCEPTANCE_BUNDLE_B64` | Signed manifest, public key and digest-pinned evidence archive |
| `RENDER_DEPLOY_HOOK_URL` | Render service deploy hook for the production API |
| `VERCEL_DEPLOY_HOOK_URL` | Vercel production deploy hook for the frontend |
| `API_HEALTH_URL` | HTTPS API readiness/health endpoint |
| `FRONTEND_HEALTH_URL` | HTTPS frontend health endpoint |

Set these production Environment variables:

| Variable | Requirement |
|---|---|
| `NEON_HISTORY_WINDOW_HOURS` | `6`, matching the configured Neon Free history window |
| `PRODUCTION_RPO_TARGET_SECONDS` | Owner-approved positive integer; must account for the daily independent-backup interval and Neon history limits |
| `PRODUCTION_RTO_TARGET_SECONDS` | Owner-approved positive integer |
| Optional integration switches | Explicit `false` unless the corresponding external provider has been independently accepted |

The GitHub `production` Environment must have required reviewers enabled. Keep the Render runtime `DATABASE_URL` in Render's existing secret configuration; this workflow does not read, replace or rotate it. The deploy hooks must be configured to deploy the intended production branch. A successful hook request is not deployment proof; both health checks must pass before the workflow succeeds.



### Neon isolated-restore compatibility correction — 8 December 2026

The first credential-backed live backup run completed successfully and uploaded the encrypted archive plus checksum/HMAC sidecars. Its isolated restore failed because the archive contains the PostgreSQL 17 `transaction_timeout` setting but the restore service was PostgreSQL 16. The restore service image is being aligned to PostgreSQL 17/PostGIS 3.5. Do not mark recovery readiness complete until a fresh run verifies checksum, HMAC, decryption, full restore, schema/migration/tenant-policy/PostGIS assertions and publishes the measured recovery-evidence artifact. The backup itself is now proven; the restore drill is not yet proven.


## Neon restore extension compatibility correction — 8 December 2026

The PostgreSQL 17 restore target resolved the earlier PostgreSQL 16 transaction_timeout incompatibility. The next live restore then reached pg_restore and failed because the Neon source database includes the pg_session_jwt extension, which is not shipped in the standard PostGIS container. This extension supplies JWT session functions used by PostgreSQL RLS and must not be silently omitted or replaced with permissive stubs.

The corrective workflow change uses the Debian-based PostgreSQL 17/PostGIS 3.5 image and installs the upstream-compatible pg_session_jwt 0.5.0 PostgreSQL 17 package from the signed Pigsty APT repository before restoring. The extension is portable to PostgreSQL deployments; the restore must still prove that the actual dump restores its extension objects and tenant policies. The extension install step and a new live run remain unverified until CI and the main-only Neon workflow complete.

Live evidence: [Neon workflow run #48111585978](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48111585978). Encrypted backup, checksum/HMAC sidecars and artifact upload passed. Restore failed at CREATE EXTENSION pg_session_jwt; no recovery-evidence artifact was emitted. Production recovery acceptance remains open.


### Retiring unused Neon Auth database grants — 14 December 2026

The Neon Data API and Neon Auth integration have been disabled; ApexERP continues to use its existing .NET JWT authentication path. Production inspection found legacy CRUD grants on the PostgreSQL `authenticated` role and default privileges that would grant the same role access to future public-schema tables. The existing `scripts/provision-runtime-role.sh` now removes those direct table, sequence and function grants and revokes the corresponding defaults for the current database owner. It fails closed if table privileges or future defaults remain. CI reproduces the legacy grant state, runs the provisioner twice, verifies password preservation and proves newly created tables do not inherit grants for the retired role. This is code and CI coverage only; production grants have not yet been changed. Production execution remains part of the coordinated RLS activation after backup, signing-key, Render configuration and tenant-isolation preconditions are satisfied.


### Production security and release recheck — 14 December 2026 (latest)

- Mainline commit `2ca742c80f65922a7d158bd3c74c4368bbd53907` passed workflow [#49394814402](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49394814402): frontend typecheck/tests/build, migration drift/clean-install/hardening/recovery fixtures, and backend unit plus PostgreSQL integration tests all passed.
- Managed Neon migration workflow [#49394814494](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49394814494) completed successfully. It created encrypted pre-migration backup artifact [16810592525](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/49394814494) (SHA-256 `ebbb3aad45ad23a4bb971605e92c7efb82dee2c5c8f0ba52b6ce9c0058eaf5`) and completed guarded migrations and API readiness. The migration history remains 66 rows, latest `20261213110000_VersionDeploymentProfileApplications`.
- Read-only production scope audit: 163 public base tables including Neon-managed `spatial_ref_sys`; all 162 application tables are classifiable by the existing RLS policy generator or its explicit tenant/child/global catalogue rules. Four companies have non-null tenant assignments; four customer organisations exist; zero cross-tenant parent-company links were found. This is schema-scope evidence, not proof that RLS is enabled.
- RLS remains inactive: zero RLS-enabled/forced public tables, zero policies, and `ApexRlsContextSigningKeys` is absent. `apex_app` is non-superuser, NOBYPASSRLS, does not own application tables and can be assumed by the configured owner; it still has SELECT access to `__EFMigrationsHistory`. The retired `authenticated` role still has 648 table CRUD privilege entries and 33 explicit function EXECUTE grants; its six default-ACL entries remain until the existing provisioner is run.
- Render service remains Free and the deployed API commit is still `aef4b67592f74a3ddb00832a421dd84a83fd0c5d` (the newer mainline changes above are documentation-only). Render does not yet contain `APEX_RLS_CONTEXT_HMAC_KEY` or `Security__RowLevelSecurity__Enabled`. Do not enable RLS until the existing hardening SQL and provisioner are applied to a fresh production backup, the same strong HMAC key is installed in the database and Render, and runtime/API tenant-isolation checks pass.
- Vercel's status for the documentation-only mainline commit reports provider `build-rate-limit`; frontend CI itself passed. No paid plan was selected. Treat the Vercel provider deployment as unverified until its deployment history confirms the current frontend commit.
- No production PostgreSQL grants, signing keys, RLS policies, Render secrets, or hosting plans were changed during this recheck. Production grant remediation and RLS activation remain outstanding.


### Current production recheck — 15 December 2026

Mainline commit `ffa44faf24f753f3d77d24926b8c93853b3529f7` is verified by all three mainline CI jobs, the managed Neon migration workflow, a live Render Free deployment and a successful Vercel status check. The latest production read-only audit still finds RLS disabled on all 163 public base tables, no RLS policies, no signing-key table or helper functions, and direct CRUD privileges for `apex_app` on `__EFMigrationsHistory`. Render does not yet have `APEX_RLS_CONTEXT_HMAC_KEY` or `Security__RowLevelSecurity__Enabled` configured. All four production companies retain distinct tenant assignments. These findings keep production RLS activation NO-GO; do not infer enablement from passing CI or a live API deployment. The next operation must be the separately approved, rehearsed least-privilege/signing-key/RLS sequence, followed by authenticated tenant-isolation and system-scope acceptance. No production RLS changes or secret changes were made in this recheck.
