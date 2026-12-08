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
| `Security:RowLevelSecurity:Enabled` | API | `false` | Database-enforced company isolation. Read section 5 before enabling. |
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

The module permissions `automation.*`, `controls.*` and `integrations.*` also exist (read/write). Segregation-of-duties conflicts between these are checked when a role is created (header `X-Accept-SoD-Risk` records a justified exception).

## 3A. Procurement file governance

The Section 69 file register, retention, legal-hold and disposal workflow is documented in `docs/PROCUREMENT_FILE_GOVERNANCE.md`. The first-party provider codes are `APEX-EVIDENCE` for tender document storage and `APEX-EVIDENCE-AUTHORITY` for internal authority evidence. Grant the permissions above by role using least privilege; file classification is enforced by the API on every register read.

The first-party authority provider verifies ApexERP users and active delegations. It is not a connection to an external statutory identity registry. External statutory identity, PRAZ/e-GP and third-party DMS integrations require their published API specifications, endpoint trust configuration and credentials. Procurement content disposal removes online database content and retains an audit tombstone; it does not erase backup/WAL copies ahead of the configured infrastructure retention schedule.

## 3B. Procurement external acceptance and production deployment gate

Do not deploy the public-sector procurement module as externally accepted merely because its internal workflows and PostgreSQL tests pass. Before production deployment, run the fail-closed preflight from the repository root:

```bash
bash scripts/procurement-deployment-gate.sh
```

The gate requires all of the following:

- Production-only configuration, HTTPS browser/API origins, a strong non-placeholder JWT secret, a separate strong `APEX_RUNTIME_PASSWORD`, PostgreSQL RLS enabled, encrypted backups, off-host backup copy/prune hooks and positive retention periods.
- A configured PostgreSQL `archive_command`, WAL archive destination and positive WAL retention period. The production Compose profile enables `wal_level=replica`, `archive_mode=on` and `archive_timeout=300`; the operator-supplied archive command must actually deliver and verify WAL files off-host.
- HTTPS endpoints and credentials/trust material for PRAZ/e-GP, statutory identity, performance-security issuer confirmation, third-party DMS, notification delivery, payment disbursement, authoritative FX rates, qualified-signature trust/revocation and secure-erasure verification.
- A signed production acceptance manifest, detached signature, and pinned SHA-256 fingerprint of the acceptance public key. The manifest must identify the approver and approval time and record `status: accepted` plus a non-empty evidence reference for every control: `prazEgp`, `statutoryIdentity`, `qualifiedSignature`, `performanceSecurity`, `thirdPartyDms`, `notificationDelivery`, `paymentDisbursement`, `fxSource`, `objectStoreRetention`, `walRetention` and `secureErasure`.

The gate expects these environment-variable groups (secret values must come from the deployment secret manager, not source control):

- `PRAZ_EGP_BASE_URL`, `PRAZ_EGP_CLIENT_ID`, `PRAZ_EGP_CLIENT_SECRET`, `PRAZ_EGP_CA_BUNDLE`
- `STATUTORY_IDENTITY_BASE_URL`, `STATUTORY_IDENTITY_CLIENT_ID`, `STATUTORY_IDENTITY_CLIENT_SECRET`, `STATUTORY_IDENTITY_CA_BUNDLE`
- `PERFORMANCE_SECURITY_BASE_URL`, `PERFORMANCE_SECURITY_CLIENT_ID`, `PERFORMANCE_SECURITY_CLIENT_SECRET`, `PERFORMANCE_SECURITY_CA_BUNDLE`
- `PROCUREMENT_DMS_BASE_URL`, `PROCUREMENT_DMS_CLIENT_ID`, `PROCUREMENT_DMS_CLIENT_SECRET`, `PROCUREMENT_DMS_CA_BUNDLE`
- `NOTIFICATION_PROVIDER_BASE_URL`, `NOTIFICATION_PROVIDER_CLIENT_ID`, `NOTIFICATION_PROVIDER_CLIENT_SECRET`, `NOTIFICATION_PROVIDER_CALLBACK_SECRET`
- `PAYMENT_DISBURSEMENT_BASE_URL`, `PAYMENT_DISBURSEMENT_CLIENT_ID`, `PAYMENT_DISBURSEMENT_CLIENT_SECRET`, `PAYMENT_DISBURSEMENT_CALLBACK_SECRET`
- `FX_RATE_SOURCE_BASE_URL`, `FX_RATE_SOURCE_CLIENT_ID`, `FX_RATE_SOURCE_CLIENT_SECRET`, `FX_RATE_SOURCE_CA_BUNDLE`
- `QUALIFIED_SIGNATURE_TRUST_BUNDLE`, `QUALIFIED_SIGNATURE_REVOCATION_URL`
- `SECURE_ERASURE_VERIFIER_BASE_URL`, `SECURE_ERASURE_VERIFIER_CLIENT_ID`, `SECURE_ERASURE_VERIFIER_CLIENT_SECRET`, `SECURE_ERASURE_VERIFIER_CA_BUNDLE`
- `OBJECT_STORE_ENDPOINT`, `OBJECT_STORE_BUCKET`, `OBJECT_STORE_ACCESS_KEY`, `OBJECT_STORE_SECRET_KEY`, `OBJECT_STORE_VERSION_EXPIRY_POLICY_ID`, `OBJECT_STORE_IMMUTABLE_RETENTION_DAYS`
- `WAL_ARCHIVE_DESTINATION`, `WAL_RETENTION_DAYS`, `POSTGRES_WAL_ARCHIVE_COMMAND`
- `PROCUREMENT_ACCEPTANCE_MANIFEST`, `PROCUREMENT_ACCEPTANCE_SIGNATURE`, `PROCUREMENT_ACCEPTANCE_PUBLIC_KEY`, `PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256`

The detached signature is checked with OpenSSL and the public-key fingerprint is pinned separately to prevent silently replacing the acceptance signer. The manifest is an approval record, not proof that ApexERP itself has executed provider transactions. Each provider adapter must be implemented against its actual published contract and pass sandbox/live connectivity, authentication, callback-signature, idempotency, failure/retry and reconciliation tests before its evidence reference can be accepted. Do not enter placeholder or CI evidence into the production manifest.

CI runs `scripts/test-procurement-deployment-gate.sh`, which proves that a complete signed fixture passes and that missing credentials, disabled RLS and manifest tampering fail closed. This self-test validates the gate logic only; it is not external provider acceptance.

The production Compose profile now provisions a dedicated `apex_app` API role using `scripts/provision-runtime-role.sh`, connects the API as that non-owner/non-superuser/`NOBYPASSRLS` role, forces PostgreSQL RLS on and enables WAL archiving. The role provisioner is idempotent, grants only DML/sequence/function access and sets default privileges for objects subsequently created by the migration owner. Apply migrations and the RLS hardening SQL using the database owner before starting the API; then run the role provisioner (Compose runs it as a one-shot dependency). For an existing database volume, the one-shot service provisions the role on the next `docker compose up`. Configure/test the supplied archive command with the hosting provider. A configured command string or a successful local restore is not proof of immutable off-site retention or point-in-time recovery.

## 4. Backups and recovery

* **Backups:** `scripts/backup.sh` (daily via the `backup` service in `docker-compose.prod.yml`). Compressed, AES-256 encrypted in production, checksummed, and locally pruned after `BACKUP_RETENTION_DAYS`. **Copy backups off the machine** (`BACKUP_COPY_CMD`, for example `rclone copy {} remote:bucket`). Configure `BACKUP_PRUNE_CMD` to expire off-site copies using the same retention window (for example `rclone delete remote:bucket --min-age {}d`; `{}` is replaced with the configured number of days). These commands are trusted operator configuration. For object stores with versioning, retention lock or legal hold, configure and verify version-expiry separately: deleting a current object does not necessarily erase prior versions or immutable copies. A backup on the same disk as the database is not a backup.
* **Prove it restores:** run `scripts/restore-test.sh` at least weekly (CI runs it too). It validates the scratch-database identifier and age limit before database access, requires and verifies the checksum sidecar, restores into an isolated scratch database, confirms the ledger still balances and the audit-log append-only guard survives, reports backup age and restore duration, and removes the scratch database and temporary decrypted dump on success or failure. `scripts/test-restore-test.sh` adds CI regressions for unsafe identifiers, invalid age limits and missing checksum sidecars.
* **Targets** (adjust to the business; the numbers below are what the default setup achieves):
  * RPO (data you can lose): up to 24 hours with the daily backup. For less, run `backup.sh` more often or enable PostgreSQL WAL archiving for point-in-time recovery.
  * RTO (time to be back): the restore time printed by `restore-test.sh` plus start-up; measure it at your real data size and write the figure here: ______.
* **Recovering:** stop the API; `pg_restore --clean --if-exists --no-owner -d apexerp <backup>` (decrypt first with `openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE`); start the API (it applies any newer migrations); run Audit > Control self-tests and the Reconciliation workspace.
* Keep the **backup passphrase and database password in a password manager or secrets vault, not on the server**.

## 5. Row-level security (mandatory in production; optional for development)

The production Compose profile forces RLS on and connects the API as the dedicated non-owner `apex_app` role. The API already filters every query by company. Row-level security makes **PostgreSQL itself** refuse other companies' rows even if code forgot a filter. To enable:

1. Take a backup. Deploy this version with `Security__RowLevelSecurity__Enabled=true` (`RLS_ENABLED=true`).
2. Run `psql -d apexerp -f backend/database/hardening/002_row_level_security.sql` as the table owner. (Undo: `002_row_level_security_disable.sql`.)
3. Confirm sign-in, a few screens, and the nightly jobs. Code that legitimately reads across companies (group consolidation, inter-company postings, the e-mail uniqueness check) runs inside an explicit `CrossTenantScope` and keeps working.
4. The database account the API uses **must not** be a superuser or have `BYPASSRLS`. Use a separate account for backups.

Enable the API flag first, then the policies; disable in the reverse order.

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

Every one of the eleven mandatory controls must include `status`, `evidenceReference`, `evidenceFile` (relative path inside the evidence directory), `evidenceSha256` (SHA-256 of the exact file bytes), `verifiedAtUtc`, `expiresAtUtc`, `verificationMethod` and `testRunReference`. The gate rejects missing or path-escaping files, digest mismatches, malformed/future timestamps, expired evidence, evidence that outlives the manifest, and a manifest bound to a different production environment. The manifest approval and each evidence validity window must be current at gate execution.

Generate the manifest and detached signature only after the independent acceptance reviewer has checked the evidence bundle. Keep the evidence directory read-only for the release operator; any evidence-byte change requires a new digest, manifest signature and approval. CI uses synthetic fixtures solely to test the verifier. A passing CI fixture is not production acceptance, provider connectivity, a PITR drill or secure-erasure certification.
