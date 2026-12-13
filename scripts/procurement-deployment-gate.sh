#!/usr/bin/env bash
# Production procurement acceptance gate.
# Verifies deployment configuration, a detached-signature-approved manifest and
# separately digest-pinned evidence files. It does not emulate provider acceptance.
set -euo pipefail
repo_root="$(cd "$(dirname "$0")/.." && pwd)"

fail() { echo "[procurement-gate] BLOCKED: $*" >&2; exit 1; }
need() { local n="$1"; [[ -n "${!n:-}" ]] || fail "required configuration is missing: $n"; }
https() { local n="$1" v="${!1:-}"; [[ "$v" == https://* ]] || fail "$n must be an HTTPS URL"; }
utc_epoch() {
  local value="$1" label="$2" epoch
  [[ "$value" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || fail "$label must be an ISO-8601 UTC timestamp ending in Z (received <$value>)"
  epoch="$(date -u -d "$value" +%s 2>/dev/null)" || fail "$label is not a valid UTC timestamp"
  printf '%s' "$epoch"
}

if [[ "${1:-}" == "--help" ]]; then
  echo "Usage: configure production secrets, PRODUCTION_ENVIRONMENT_ID, PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR and signed manifest v2, then run scripts/procurement-deployment-gate.sh"
  exit 0
fi

for tool in jq openssl sha256sum date realpath; do command -v "$tool" >/dev/null 2>&1 || fail "required utility is unavailable: $tool"; done
[[ "${ASPNETCORE_ENVIRONMENT:-}" == "Production" ]] || fail "ASPNETCORE_ENVIRONMENT must be Production"
[[ "${RLS_ENABLED:-}" == "true" ]] || fail "RLS_ENABLED must be true"
recovery_mode="${PRODUCTION_DATABASE_RECOVERY_MODE:-}"
case "$recovery_mode" in
  managed_neon|self_hosted_postgres) ;;
  *) fail "PRODUCTION_DATABASE_RECOVERY_MODE must be managed_neon or self_hosted_postgres" ;;
esac
for n in JWT_SECRET FRONTEND_ORIGIN NEXT_PUBLIC_API_URL; do need "$n"; done
[[ "${#JWT_SECRET}" -ge 48 ]] || fail "JWT_SECRET must contain at least 48 characters"
if [[ "$recovery_mode" == "self_hosted_postgres" ]]; then
  need APEX_RUNTIME_PASSWORD
  [[ "${#APEX_RUNTIME_PASSWORD}" -ge 32 ]] || fail "APEX_RUNTIME_PASSWORD must contain at least 32 characters"
fi
[[ "$JWT_SECRET" != *change* && "$JWT_SECRET" != *example* && "$JWT_SECRET" != *dev-only* ]] || fail "JWT_SECRET is a placeholder"
[[ "$FRONTEND_ORIGIN" == https://* ]] || fail "FRONTEND_ORIGIN must use HTTPS"
[[ "$NEXT_PUBLIC_API_URL" == https://* ]] || fail "NEXT_PUBLIC_API_URL must use HTTPS"
if [[ "$recovery_mode" == "managed_neon" ]]; then
  need NEON_DIRECT_DATABASE_URL
  need APEXERP_BACKUP_PASSPHRASE
  [[ "$NEON_DIRECT_DATABASE_URL" == *neon.tech* && "$NEON_DIRECT_DATABASE_URL" != *-pooler* ]] || fail "NEON_DIRECT_DATABASE_URL must use the direct, unpooled Neon hostname"
  [[ "$NEON_DIRECT_DATABASE_URL" == *sslmode=require* || "$NEON_DIRECT_DATABASE_URL" == *ssl=true* ]] || fail "NEON_DIRECT_DATABASE_URL must require TLS"
  [[ "${NEON_HISTORY_WINDOW_HOURS:-}" =~ ^[1-6]$ ]] || fail "NEON_HISTORY_WINDOW_HOURS must be between 1 and 6 on the Neon Free plan"
else
  for n in POSTGRES_PASSWORD BACKUP_PASSPHRASE BACKUP_COPY_CMD BACKUP_PRUNE_CMD WAL_ARCHIVE_DESTINATION POSTGRES_WAL_ARCHIVE_COMMAND POSTGRES_WAL_RESTORE_COMMAND PHYSICAL_BACKUP_FETCH_CMD; do need "$n"; done
  [[ "${BACKUP_RETENTION_DAYS:-}" =~ ^[1-9][0-9]*$ ]] || fail "BACKUP_RETENTION_DAYS must be a positive integer"
  [[ "$POSTGRES_WAL_ARCHIVE_COMMAND" == *"%p"* && "$POSTGRES_WAL_ARCHIVE_COMMAND" == *"%f"* ]] || fail "POSTGRES_WAL_ARCHIVE_COMMAND must use PostgreSQL %p and %f placeholders"
  [[ "$POSTGRES_WAL_RESTORE_COMMAND" == *"%f"* && "$POSTGRES_WAL_RESTORE_COMMAND" == *"%p"* ]] || fail "POSTGRES_WAL_RESTORE_COMMAND must use PostgreSQL %f and %p placeholders"
  [[ "$POSTGRES_WAL_RESTORE_COMMAND" != *"'"* ]] || fail "POSTGRES_WAL_RESTORE_COMMAND must not contain single quotes"
  [[ "${WAL_RETENTION_DAYS:-}" =~ ^[1-9][0-9]*$ ]] || fail "WAL_RETENTION_DAYS must be a positive integer"
fi
for n in PRODUCTION_RPO_TARGET_SECONDS PRODUCTION_RTO_TARGET_SECONDS; do
  need "$n"
  [[ "${!n}" =~ ^[1-9][0-9]*$ ]] || fail "$n must be a positive integer"
done

integration_enabled() {
  local name="$1" value="${!1:-false}"
  [[ "$value" == "true" || "$value" == "false" ]] || fail "$name must be exactly true or false"
  [[ "$value" == "true" ]]
}
require_provider() {
  local endpoint="$1"; shift
  need "$endpoint"; https "$endpoint"
  local n
  for n in "$@"; do need "$n"; done
}
require_file() { [[ -f "${!1:-}" ]] || fail "$1 must point to an existing trust bundle file"; }

if integration_enabled PRAZ_EGP_ACCEPTANCE_REQUIRED; then
  require_provider PRAZ_EGP_BASE_URL PRAZ_EGP_CLIENT_ID PRAZ_EGP_CLIENT_SECRET PRAZ_EGP_CA_BUNDLE; require_file PRAZ_EGP_CA_BUNDLE
fi
if integration_enabled STATUTORY_IDENTITY_ACCEPTANCE_REQUIRED; then
  require_provider STATUTORY_IDENTITY_BASE_URL STATUTORY_IDENTITY_CLIENT_ID STATUTORY_IDENTITY_CLIENT_SECRET STATUTORY_IDENTITY_CA_BUNDLE; require_file STATUTORY_IDENTITY_CA_BUNDLE
fi
if integration_enabled QUALIFIED_SIGNATURE_ACCEPTANCE_REQUIRED; then
  need QUALIFIED_SIGNATURE_TRUST_BUNDLE; require_file QUALIFIED_SIGNATURE_TRUST_BUNDLE
  need QUALIFIED_SIGNATURE_REVOCATION_URL; https QUALIFIED_SIGNATURE_REVOCATION_URL
fi
if integration_enabled PERFORMANCE_SECURITY_ACCEPTANCE_REQUIRED; then
  require_provider PERFORMANCE_SECURITY_BASE_URL PERFORMANCE_SECURITY_CLIENT_ID PERFORMANCE_SECURITY_CLIENT_SECRET PERFORMANCE_SECURITY_CA_BUNDLE; require_file PERFORMANCE_SECURITY_CA_BUNDLE
fi
if integration_enabled THIRD_PARTY_DMS_ACCEPTANCE_REQUIRED; then
  require_provider PROCUREMENT_DMS_BASE_URL PROCUREMENT_DMS_CLIENT_ID PROCUREMENT_DMS_CLIENT_SECRET PROCUREMENT_DMS_CA_BUNDLE; require_file PROCUREMENT_DMS_CA_BUNDLE
fi
if integration_enabled NOTIFICATION_DELIVERY_ACCEPTANCE_REQUIRED; then
  require_provider NOTIFICATION_PROVIDER_BASE_URL NOTIFICATION_PROVIDER_CLIENT_ID NOTIFICATION_PROVIDER_CLIENT_SECRET NOTIFICATION_PROVIDER_CALLBACK_SECRET
fi
if integration_enabled PAYMENT_DISBURSEMENT_ACCEPTANCE_REQUIRED; then
  require_provider PAYMENT_DISBURSEMENT_BASE_URL PAYMENT_DISBURSEMENT_CLIENT_ID PAYMENT_DISBURSEMENT_CLIENT_SECRET PAYMENT_DISBURSEMENT_CALLBACK_SECRET
fi
if integration_enabled AUTHORITATIVE_FX_ACCEPTANCE_REQUIRED; then
  require_provider FX_RATE_SOURCE_BASE_URL FX_RATE_SOURCE_CLIENT_ID FX_RATE_SOURCE_CLIENT_SECRET FX_RATE_SOURCE_CA_BUNDLE; require_file FX_RATE_SOURCE_CA_BUNDLE
fi
if integration_enabled OBJECT_STORE_RETENTION_ACCEPTANCE_REQUIRED; then
  require_provider OBJECT_STORE_ENDPOINT OBJECT_STORE_BUCKET OBJECT_STORE_ACCESS_KEY OBJECT_STORE_SECRET_KEY OBJECT_STORE_VERSION_EXPIRY_POLICY_ID OBJECT_STORE_IMMUTABLE_RETENTION_DAYS
  [[ "${OBJECT_STORE_IMMUTABLE_RETENTION_DAYS}" =~ ^[1-9][0-9]*$ ]] || fail "OBJECT_STORE_IMMUTABLE_RETENTION_DAYS must be a positive integer"
fi
if integration_enabled SECURE_ERASURE_ACCEPTANCE_REQUIRED; then
  require_provider SECURE_ERASURE_VERIFIER_BASE_URL SECURE_ERASURE_VERIFIER_CLIENT_ID SECURE_ERASURE_VERIFIER_CLIENT_SECRET SECURE_ERASURE_VERIFIER_CA_BUNDLE; require_file SECURE_ERASURE_VERIFIER_CA_BUNDLE
fi

need PROCUREMENT_ACCEPTANCE_MANIFEST
need PROCUREMENT_ACCEPTANCE_SIGNATURE
need PROCUREMENT_ACCEPTANCE_PUBLIC_KEY
need PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256
need PRODUCTION_ENVIRONMENT_ID
need PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR
[[ -f "$PROCUREMENT_ACCEPTANCE_MANIFEST" && -f "$PROCUREMENT_ACCEPTANCE_SIGNATURE" && -f "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY" ]] || fail "acceptance manifest, detached signature, or public key file is missing"
[[ -d "$PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR" ]] || fail "acceptance evidence directory does not exist"
evidence_root="$(realpath -e "$PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR")"
actual_key_hash="$(sha256sum "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY" | awk '{print $1}')"
[[ "$actual_key_hash" == "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256" ]] || fail "acceptance public-key fingerprint does not match the pinned SHA-256"
openssl dgst -sha256 -verify "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY" -signature "$PROCUREMENT_ACCEPTANCE_SIGNATURE" "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null 2>&1 || fail "acceptance manifest signature is invalid"

jq -e --arg target "$PRODUCTION_ENVIRONMENT_ID" '.schemaVersion == 2 and .environment == "production" and .targetEnvironmentId == $target and (.approvedBy|type=="string" and length>0) and (.approvedAtUtc|type=="string" and length>0) and (.expiresAtUtc|type=="string" and length>0) and (.controls|type=="object")' "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null || fail "manifest schema, target environment or approval metadata is invalid"

now_epoch="$(date -u +%s)"
approved_epoch="$(utc_epoch "$(jq -r '.approvedAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" approvedAtUtc)"
manifest_expiry_epoch="$(utc_epoch "$(jq -r '.expiresAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" expiresAtUtc)"
(( approved_epoch <= now_epoch )) || fail "manifest approval time is in the future"
(( manifest_expiry_epoch > now_epoch && manifest_expiry_epoch > approved_epoch )) || fail "signed acceptance manifest has expired or has an invalid validity window"

verify_accepted_control() {
  local c="$1" evidence_file evidence_path expected_digest actual_digest verified_epoch expiry_epoch
  jq -e --arg c "$c" '
    .controls[$c].status == "accepted" and
    (.controls[$c].evidenceReference|type=="string" and length>0) and
    (.controls[$c].evidenceFile|type=="string" and length>0) and
    (.controls[$c].evidenceSha256|type=="string" and test("^[a-f0-9]{64}$")) and
    (.controls[$c].verifiedAtUtc|type=="string" and length>0) and
    (.controls[$c].expiresAtUtc|type=="string" and length>0) and
    (.controls[$c].verificationMethod|type=="string" and length>0) and
    (.controls[$c].testRunReference|type=="string" and length>0)
  ' "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null || fail "enabled/mandatory control $c lacks complete accepted evidence metadata"
  evidence_file="$(jq -r --arg c "$c" '.controls[$c].evidenceFile' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  [[ "$evidence_file" != /* && "$evidence_file" != *".."* ]] || fail "evidence path for $c must be a safe relative path"
  evidence_path="$(realpath -e "$evidence_root/$evidence_file" 2>/dev/null)" || fail "evidence file for $c is missing"
  [[ "$evidence_path" == "$evidence_root/"* && -f "$evidence_path" ]] || fail "evidence file for $c escapes the configured evidence directory"
  expected_digest="$(jq -r --arg c "$c" '.controls[$c].evidenceSha256' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  actual_digest="$(sha256sum "$evidence_path" | awk '{print $1}')"
  [[ "$actual_digest" == "$expected_digest" ]] || fail "evidence digest mismatch for $c"
  verified_epoch="$(utc_epoch "$(jq -r --arg c "$c" '.controls[$c].verifiedAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" "$c verifiedAtUtc")"
  expiry_epoch="$(utc_epoch "$(jq -r --arg c "$c" '.controls[$c].expiresAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" "$c expiresAtUtc")"
  (( verified_epoch <= now_epoch )) || fail "verification time for $c is in the future"
  (( expiry_epoch > now_epoch && expiry_epoch > verified_epoch && expiry_epoch <= manifest_expiry_epoch )) || fail "acceptance evidence for $c is expired or outlives the signed manifest"
}
# Select recovery evidence by the actual production database service. Neon is managed:
# it does not expose PostgreSQL server-side WAL archiving or physical base-backup commands.
if [[ "$recovery_mode" == "managed_neon" ]]; then
  verify_accepted_control neonBackupRestore
  verify_accepted_control neonHistoryWindow
  verify_accepted_control neonMigrationRehearsal
  history_hours="$(jq -r '.controls.neonHistoryWindow.historyWindowHours // empty' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  [[ "$history_hours" == "$NEON_HISTORY_WINDOW_HOURS" ]] || fail "signed Neon history-window evidence does not match configured hours"
  jq -e '.controls.neonBackupRestore.backupSucceeded == true and
    .controls.neonBackupRestore.restoreSucceeded == true and
    (.controls.neonBackupRestore.workflowRunUrl|type=="string" and test("^https://github\\.com/.+/actions/runs/[0-9]+$")) and
    (.controls.neonBackupRestore.artifactDigest|type=="string" and test("^[a-f0-9]{64}$")) and
    (.controls.neonBackupRestore.backupCompletedAtUtc|type=="string" and length>0)' "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null || fail "Neon backup/restore evidence must include successful backup and restore, real workflow run, artifact digest and backup timestamp"
  neon_evidence_file="$(jq -r '.controls.neonBackupRestore.evidenceFile' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  neon_evidence_path="$(realpath -e "$evidence_root/$neon_evidence_file")"
  jq -e --arg run "$(jq -r '.controls.neonBackupRestore.workflowRunUrl' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" \
    --arg artifact "$(jq -r '.controls.neonBackupRestore.artifactDigest' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" \
    --arg backup "$(jq -r '.controls.neonBackupRestore.backupCompletedAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" \
    --argjson rpo "$(jq -r '.controls.neonBackupRestore.measuredRpoSeconds' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" \
    --argjson rto "$(jq -r '.controls.neonBackupRestore.measuredRtoSeconds' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" \
    '.databaseService == "neon-managed" and .backupSucceeded == true and .restoreSucceeded == true and
     .restoredTableCount > 0 and .migrationCount > 0 and .tenantKeyTableCount > 0 and
     .extensionsMatched == true and .requiredCoreTableCount == 7 and
     .workflowRunUrl == $run and .backupArtifactDigest == $artifact and
     .backupCompletedAtUtc == $backup and .measuredRpoSeconds == $rpo and .measuredRtoSeconds == $rto and
     (.restoreStartedAtUtc|type=="string" and length>0) and
     (.restoreCompletedAtUtc|type=="string" and length>0)' \
    "$neon_evidence_path" >/dev/null || fail "signed Neon backup/restore manifest fields do not match the measured recovery-evidence artifact"

  jq -e '
    .controls.neonMigrationRehearsal.workflowRunUrl == .controls.neonBackupRestore.workflowRunUrl and
    .controls.neonMigrationRehearsal.backupArtifactDigest == .controls.neonBackupRestore.artifactDigest and
    .controls.neonMigrationRehearsal.backupCompletedAtUtc == .controls.neonBackupRestore.backupCompletedAtUtc and
    .controls.neonMigrationRehearsal.measuredRpoSeconds == .controls.neonBackupRestore.measuredRpoSeconds and
    .controls.neonMigrationRehearsal.measuredRtoSeconds == .controls.neonBackupRestore.measuredRtoSeconds and
    .controls.neonMigrationRehearsal.migrationCount > 0 and
    .controls.neonMigrationRehearsal.reconciledMigrationCount == 9
  ' "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null || fail "signed migration-rehearsal metadata must match the same backup, restore and nine-migration reconciliation run"

  neon_migration_evidence_file="$(jq -r '.controls.neonMigrationRehearsal.evidenceFile' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  neon_migration_evidence_path="$(realpath -e "$evidence_root/$neon_migration_evidence_file")"
  expected_migration_count="$(jq -r '.migrationIdCount' "$repo_root/docs/release-evidence/migration-operation-inventory-2026-12-11.json")"
  migration_rpo="$(jq -r '.controls.neonMigrationRehearsal.measuredRpoSeconds' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  migration_rto="$(jq -r '.controls.neonMigrationRehearsal.measuredRtoSeconds' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  migration_run="$(jq -r '.controls.neonMigrationRehearsal.workflowRunUrl' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  migration_artifact="$(jq -r '.controls.neonMigrationRehearsal.backupArtifactDigest' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  migration_backup="$(jq -r '.controls.neonMigrationRehearsal.backupCompletedAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  migration_count="$(jq -r '.controls.neonMigrationRehearsal.migrationCount' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  reconciled_count="$(jq -r '.controls.neonMigrationRehearsal.reconciledMigrationCount' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  [[ "$migration_count" =~ ^[1-9][0-9]*$ && "$migration_count" == "$expected_migration_count" ]] || fail "Neon migration rehearsal must verify the exact repository migration inventory"
  [[ "$reconciled_count" == "9" ]] || fail "Neon migration rehearsal must reconcile exactly nine effect-present migrations"
  [[ "$migration_rpo" =~ ^(0|[1-9][0-9]*)$ && "$migration_rto" =~ ^(0|[1-9][0-9]*)$ ]] || fail "migration rehearsal RPO/RTO values must be non-negative integers"
  jq -e --arg run "$migration_run" --arg artifact "$migration_artifact" --arg backup "$migration_backup" \
    --argjson rpo "$migration_rpo" --argjson rto "$migration_rto" \
    --argjson expected "$expected_migration_count" --argjson reconciled "$reconciled_count" \
    --argjson source_history "$(jq -r '.migrationCount' "$neon_evidence_path")" '
      .migrationRehearsalSucceeded == true and .productionDatabaseModified == false and
      .sourceRestoreSucceeded == true and .sourceExtensionsMatched == true and
      .sourceMigrationHistoryCount == $source_history and .sourceMigrationHistoryCount == 10 and
      .reconciledMigrationCount == $reconciled and .reconciledMigrationCount == 9 and
      .migrationCount == $expected and .expectedMigrationCount == $expected and
      .payrollRowsBeforeMigration == 0 and .invoiceCompanyReferenceMismatches == 0 and
      .companyTenantAssignmentsComplete == true and .missingTenantAssignments == 0 and
      .crossTenantParentLinks == 0 and .tenantKeyTableCount > 0 and
      .rlsEnabledTables >= .tenantKeyTableCount and .rlsForcedTables >= .tenantKeyTableCount and
      .tenantPolicyCount > 0 and .postgisInstalled == true and
      .runtimeRoleVerified == true and .signedRlsContextValid == true and
      .forgedBypassRejected == true and .apiHealthStatus == 200 and
      .workflowRunUrl == $run and .backupArtifactDigest == $artifact and
      .backupCompletedAtUtc == $backup and .measuredRpoSeconds == $rpo and
      .measuredRtoSeconds == $rto
    ' "$neon_migration_evidence_path" >/dev/null || fail "Neon production-derived migration/RLS rehearsal evidence is incomplete or does not match the accepted backup/restore"

  measured_rpo="$(jq -r '.controls.neonBackupRestore.measuredRpoSeconds // empty' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  measured_rto="$(jq -r '.controls.neonBackupRestore.measuredRtoSeconds // empty' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  [[ "$measured_rpo" =~ ^(0|[1-9][0-9]*)$ ]] || fail "neonBackupRestore.measuredRpoSeconds must be a non-negative integer"
  [[ "$measured_rto" =~ ^(0|[1-9][0-9]*)$ ]] || fail "neonBackupRestore.measuredRtoSeconds must be a non-negative integer"
  (( measured_rpo <= PRODUCTION_RPO_TARGET_SECONDS )) || fail "measured Neon backup RPO ${measured_rpo}s exceeds target ${PRODUCTION_RPO_TARGET_SECONDS}s"
  (( measured_rto <= PRODUCTION_RTO_TARGET_SECONDS )) || fail "measured Neon restore RTO ${measured_rto}s exceeds target ${PRODUCTION_RTO_TARGET_SECONDS}s"
  backup_epoch="$(utc_epoch "$(jq -r '.controls.neonBackupRestore.backupCompletedAtUtc' "$PROCUREMENT_ACCEPTANCE_MANIFEST")" neonBackupRestore.backupCompletedAtUtc)"
  restore_started_epoch="$(utc_epoch "$(jq -r '.restoreStartedAtUtc' "$neon_evidence_path")" neon restoreStartedAtUtc)"
  restore_completed_epoch="$(utc_epoch "$(jq -r '.restoreCompletedAtUtc' "$neon_evidence_path")" neon restoreCompletedAtUtc)"
  (( backup_epoch <= restore_started_epoch )) || fail "Neon restore cannot start before the recorded backup completes"
  (( restore_started_epoch <= restore_completed_epoch && restore_completed_epoch <= now_epoch )) || fail "Neon restore timestamps are out of order or in the future"
  calculated_rpo=$((restore_started_epoch - backup_epoch))
  calculated_rto=$((restore_completed_epoch - restore_started_epoch))
  (( calculated_rpo == measured_rpo )) || fail "Neon measured RPO does not match backup and restore timestamps"
  (( calculated_rto == measured_rto )) || fail "Neon measured RTO does not match restore timestamps"
  current_backup_age=$((now_epoch - backup_epoch))
  (( current_backup_age <= PRODUCTION_RPO_TARGET_SECONDS )) || fail "latest accepted Neon backup is stale (${current_backup_age}s old; target ${PRODUCTION_RPO_TARGET_SECONDS}s)"
else
  verify_accepted_control walRetention
  verify_accepted_control pitrRecovery
  measured_rpo="$(jq -r '.controls.pitrRecovery.measuredRpoSeconds // empty' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  measured_rto="$(jq -r '.controls.pitrRecovery.measuredRtoSeconds // empty' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  [[ "$measured_rpo" =~ ^(0|[1-9][0-9]*)$ ]] || fail "pitrRecovery.measuredRpoSeconds must be a non-negative integer"
  [[ "$measured_rto" =~ ^(0|[1-9][0-9]*)$ ]] || fail "pitrRecovery.measuredRtoSeconds must be a non-negative integer"
  (( measured_rpo <= PRODUCTION_RPO_TARGET_SECONDS )) || fail "measured PITR RPO ${measured_rpo}s exceeds target ${PRODUCTION_RPO_TARGET_SECONDS}s"
  (( measured_rto <= PRODUCTION_RTO_TARGET_SECONDS )) || fail "measured PITR RTO ${measured_rto}s exceeds target ${PRODUCTION_RTO_TARGET_SECONDS}s"
  drill_completed="$(jq -r '.controls.pitrRecovery.drillCompletedAtUtc // empty' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
  drill_epoch="$(utc_epoch "$drill_completed" pitrRecovery.drillCompletedAtUtc)"
  (( drill_epoch <= now_epoch && drill_epoch >= approved_epoch )) || fail "PITR drill completion must be within the signed manifest approval window"
fi
optional_controls=(prazEgp statutoryIdentity qualifiedSignature performanceSecurity thirdPartyDms notificationDelivery paymentDisbursement fxSource objectStoreRetention secureErasure)
optional_flags=(PRAZ_EGP_ACCEPTANCE_REQUIRED STATUTORY_IDENTITY_ACCEPTANCE_REQUIRED QUALIFIED_SIGNATURE_ACCEPTANCE_REQUIRED PERFORMANCE_SECURITY_ACCEPTANCE_REQUIRED THIRD_PARTY_DMS_ACCEPTANCE_REQUIRED NOTIFICATION_DELIVERY_ACCEPTANCE_REQUIRED PAYMENT_DISBURSEMENT_ACCEPTANCE_REQUIRED AUTHORITATIVE_FX_ACCEPTANCE_REQUIRED OBJECT_STORE_RETENTION_ACCEPTANCE_REQUIRED SECURE_ERASURE_ACCEPTANCE_REQUIRED)
for i in "${!optional_controls[@]}"; do
  c="${optional_controls[$i]}"; flag="${optional_flags[$i]}"
  if integration_enabled "$flag"; then verify_accepted_control "$c"; else
    status="$(jq -r --arg c "$c" '.controls[$c].status // "missing"' "$PROCUREMENT_ACCEPTANCE_MANIFEST")"
    [[ "$status" == "deferred" || "$status" == "disabled" ]] || fail "disabled integration $c must be explicitly marked deferred or disabled"
  fi
done

echo "[procurement-gate] PASS: core controls and ${recovery_mode} recovery evidence are valid; measured RPO/RTO are within deployment targets; deferred integrations remain disabled."
echo "[procurement-gate] Deferred integrations are not release blockers for core ERP operation. Their dependent actions remain unavailable until explicitly enabled with provider configuration and accepted evidence."
