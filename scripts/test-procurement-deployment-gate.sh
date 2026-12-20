#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GATE="$ROOT/scripts/procurement-deployment-gate.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:1024 -out "$tmp/key.pem" >/dev/null 2>&1
openssl pkey -in "$tmp/key.pem" -pubout -out "$tmp/pub.pem" >/dev/null 2>&1
mkdir -p "$tmp/evidence"
now="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
expiry="$(date -u -d '+30 days' +%Y-%m-%dT%H:%M:%SZ)"
printf '{"control":"walRetention","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/walRetention.json"
wal_digest="$(sha256sum "$tmp/evidence/walRetention.json" | awk '{print $1}')"
printf '{"control":"pitrRecovery","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/pitrRecovery.json"
pitr_digest="$(sha256sum "$tmp/evidence/pitrRecovery.json" | awk '{print $1}')"
jq -n --arg now "$now" --arg expiry "$expiry" --arg digest "$wal_digest" --arg pitr_digest "$pitr_digest" '{
  schemaVersion:2, environment:"production", targetEnvironmentId:"ci-production",
  approvedBy:"CI acceptance fixture", approvedAtUtc:$now, expiresAtUtc:$expiry,
  controls:{
    walRetention:{status:"accepted",evidenceReference:"ci:wal",evidenceFile:"walRetention.json",
      evidenceSha256:$digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
      verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test"},
    pitrRecovery:{status:"accepted",evidenceReference:"ci:pitr",evidenceFile:"pitrRecovery.json",
      evidenceSha256:$pitr_digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
      verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test",
      drillCompletedAtUtc:$now,measuredRpoSeconds:60,measuredRtoSeconds:300},
    prazEgp:{status:"deferred"}, statutoryIdentity:{status:"deferred"},
    qualifiedSignature:{status:"deferred"}, performanceSecurity:{status:"deferred"},
    thirdPartyDms:{status:"deferred"}, notificationDelivery:{status:"deferred"},
    paymentDisbursement:{status:"deferred"}, fxSource:{status:"deferred"},
    objectStoreRetention:{status:"deferred"}, secureErasure:{status:"deferred"}
  }
}' > "$tmp/manifest.json"
sign_manifest() { openssl dgst -sha256 -sign "$tmp/key.pem" -out "$tmp/manifest.sig" "$tmp/manifest.json"; }
sign_manifest
export ASPNETCORE_ENVIRONMENT=Production RLS_ENABLED=true PRODUCTION_DATABASE_RECOVERY_MODE=self_hosted_postgres
export JWT_SECRET="$(openssl rand -hex 32)" POSTGRES_PASSWORD=ci-password APEX_RUNTIME_PASSWORD=ci-runtime-password-0123456789-abcdef BACKUP_PASSPHRASE=ci-pass
export FRONTEND_ORIGIN=https://erp.example.test NEXT_PUBLIC_API_URL=https://api.example.test
export BACKUP_COPY_CMD="echo {}" BACKUP_PRUNE_CMD="echo {}" BACKUP_RETENTION_DAYS=30
export BACKUP_COPY_CMD='echo {}' BACKUP_PRUNE_CMD='echo {}' BACKUP_RETENTION_DAYS=30
export WAL_ARCHIVE_DESTINATION=s3://ci/wal WAL_RETENTION_DAYS=35 POSTGRES_WAL_ARCHIVE_COMMAND='test -f %p && test -n %f' POSTGRES_WAL_RESTORE_COMMAND='test -f %p && test -n %f' PHYSICAL_BACKUP_FETCH_CMD=true
export PRODUCTION_RPO_TARGET_SECONDS=300 PRODUCTION_RTO_TARGET_SECONDS=900
export PROCUREMENT_ACCEPTANCE_MANIFEST="$tmp/manifest.json" PROCUREMENT_ACCEPTANCE_SIGNATURE="$tmp/manifest.sig" PROCUREMENT_ACCEPTANCE_PUBLIC_KEY="$tmp/pub.pem"
export PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256="$(sha256sum "$tmp/pub.pem" | awk '{print $1}')"
export PRODUCTION_ENVIRONMENT_ID=ci-production PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR="$tmp/evidence"
# Core ERP passes with optional integrations deferred and synthetic CI-only recovery evidence.
fixture_approved_at="$(jq -r '.approvedAtUtc' "$tmp/manifest.json")"
[[ "$fixture_approved_at" == "$now" ]] || { echo "FAIL: acceptance fixture timestamp mismatch" >&2; exit 1; }
[[ "$fixture_approved_at" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || { echo "FAIL: acceptance fixture timestamp is not UTC: $fixture_approved_at" >&2; exit 1; }
echo "TEST: initial self-hosted recovery profile"
bash "$GATE" >/dev/null
jq 'del(.controls.pitrRecovery)' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: missing PITR drill was accepted" >&2; exit 1; fi
jq --arg now "$now" --arg expiry "$expiry" --arg digest "$pitr_digest" '
  .controls.pitrRecovery={status:"accepted",evidenceReference:"ci:pitr",evidenceFile:"pitrRecovery.json",
    evidenceSha256:$digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
    verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test",
    drillCompletedAtUtc:$now,measuredRpoSeconds:60,measuredRtoSeconds:300}
' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
echo "TEST: self-hosted profile with restored PITR evidence"
bash "$GATE" >/dev/null
jq '.controls.pitrRecovery.measuredRpoSeconds=301' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: RPO over target was accepted" >&2; exit 1; fi
jq '.controls.pitrRecovery.measuredRpoSeconds=60 | .controls.pitrRecovery.measuredRtoSeconds=901' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: RTO over target was accepted" >&2; exit 1; fi
jq '.controls.pitrRecovery.measuredRpoSeconds=60 | .controls.pitrRecovery.measuredRtoSeconds=300' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
# Enabling a connector requires its credentials and accepted, digest-pinned evidence.
export PRAZ_EGP_ACCEPTANCE_REQUIRED=true
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: enabled PRAZ without credentials was accepted" >&2; exit 1; fi
export PRAZ_EGP_ACCEPTANCE_REQUIRED=false PRAZ_EGP_BASE_URL=https://praz.example.test PRAZ_EGP_CLIENT_ID=ci PRAZ_EGP_CLIENT_SECRET=ci PRAZ_EGP_CA_BUNDLE="$tmp/ca.pem"
touch "$tmp/ca.pem"
export PRAZ_EGP_ACCEPTANCE_REQUIRED=true
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: enabled PRAZ with deferred acceptance was accepted" >&2; exit 1; fi
printf '{"control":"prazEgp","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/prazEgp.json"
praz_digest="$(sha256sum "$tmp/evidence/prazEgp.json" | awk '{print $1}')"
jq --arg now "$now" --arg expiry "$expiry" --arg digest "$praz_digest" '
  .controls.prazEgp={status:"accepted",evidenceReference:"ci:praz",evidenceFile:"prazEgp.json",
    evidenceSha256:$digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
    verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test"}
' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
echo "TEST: self-hosted profile with accepted PRAZ evidence"
bash "$GATE" >/dev/null
# Production security controls continue to fail closed.
unset PRAZ_EGP_ACCEPTANCE_REQUIRED
export RLS_ENABLED=false
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: disabled RLS was accepted" >&2; exit 1; fi
export RLS_ENABLED=true
printf 'tampered\n' >> "$tmp/evidence/walRetention.json"
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: modified WAL evidence was accepted" >&2; exit 1; fi
printf '{"control":"walRetention","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/walRetention.json"
rm "$tmp/evidence/walRetention.json"
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: missing WAL evidence was accepted" >&2; exit 1; fi
printf '{"control":"walRetention","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/walRetention.json"
export PRODUCTION_ENVIRONMENT_ID=wrong-production
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: wrong target environment was accepted" >&2; exit 1; fi
export PRODUCTION_ENVIRONMENT_ID=ci-production
jq '.controls.walRetention.expiresAtUtc = "2000-01-01T00:00:00Z"' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: expired WAL evidence was accepted" >&2; exit 1; fi
# Managed Neon must pass with managed backup/restore evidence and no self-hosted WAL settings.
jq '.controls.prazEgp.status="deferred"' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
backup_ago="$(date -u -d "$now - 62 minutes" +%Y-%m-%dT%H:%M:%SZ)"
restore_started="$(date -u -d "$now - 2 minutes" +%Y-%m-%dT%H:%M:%SZ)"
jq -n --arg now "$now" --arg backup_ago "$backup_ago" --arg restore_started "$restore_started" '{
  databaseService:"neon-managed",backupSucceeded:true,restoreSucceeded:true,
  backupCompletedAtUtc:$backup_ago,restoreStartedAtUtc:$restore_started,restoreCompletedAtUtc:$now,
  measuredRpoSeconds:3600,measuredRtoSeconds:120,restoredTableCount:162,
  migrationCount:10,tenantPolicyCount:0,tenantKeyTableCount:139,
  rlsEnabledTables:0,rlsForcedTables:0,extensionsMatched:true,
  postgisInstalled:false,requiredCoreTableCount:7,sourceServerVersion:"18.7",restoreTargetServerVersion:"18.7",
  workflowRunUrl:"https://github.com/example/apexerp/actions/runs/12345",
  backupArtifactDigest:"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
}' > "$tmp/evidence/neonBackupRestore.json"
migration_count="$(jq -r '.migrationIdCount' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")"
[[ "$migration_count" =~ ^[0-9]+$ ]] && (( migration_count > 0 )) || {
  echo "FAIL: repository migration inventory has no valid migration ID count" >&2; exit 1;
}
jq -n --arg backup_ago "$backup_ago" --argjson migration_count "$migration_count" '{
  migrationRehearsalSucceeded:true,productionDatabaseModified:false,restoredCloneModified:true,
  sourceRestoreSucceeded:true,sourceExtensionsMatched:true,sourceMigrationHistoryCount:10,
  reconciledMigrationCount:9,expectedMigrationCount:$migration_count,migrationCount:$migration_count,
  payrollRowsBeforeMigration:0,invoiceCompanyReferenceMismatches:0,
  companyCount:4,distinctTenantCount:4,missingTenantAssignments:0,crossTenantParentLinks:0,
  companyTenantAssignmentsComplete:true,tenantKeyTableCount:139,rlsEnabledTables:163,
  rlsForcedTables:163,tenantPolicyCount:161,postgisInstalled:true,postgisVersion:"3.6.4",
  runtimeRoleVerified:true,signedRlsContextValid:true,forgedBypassRejected:true,apiHealthStatus:200,
  workflowRunUrl:"https://github.com/example/apexerp/actions/runs/12345",
  backupArtifactDigest:"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  backupCompletedAtUtc:$backup_ago,measuredRpoSeconds:3600,measuredRtoSeconds:120
}' > "$tmp/evidence/neonMigrationRehearsal.json"
neon_digest="$(sha256sum "$tmp/evidence/neonBackupRestore.json" | awk '{print $1}')"
migration_digest="$(sha256sum "$tmp/evidence/neonMigrationRehearsal.json" | awk '{print $1}')"
printf '%s\n' '{"control":"neonHistoryWindow","fixture":"synthetic-ci-only"}' > "$tmp/evidence/neonHistoryWindow.json"
history_digest="$(sha256sum "$tmp/evidence/neonHistoryWindow.json" | awk '{print $1}')"
jq --arg now "$now" --arg backup_ago "$backup_ago" --arg expiry "$expiry" --arg neon_digest "$neon_digest" --arg migration_digest "$migration_digest" --arg history_digest "$history_digest" --argjson migration_count "$migration_count" '
  .controls.neonBackupRestore={status:"accepted",evidenceReference:"ci:neon-backup",evidenceFile:"neonBackupRestore.json",
    evidenceSha256:$neon_digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
    verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test",
    backupSucceeded:true,restoreSucceeded:true,workflowRunUrl:"https://github.com/example/apexerp/actions/runs/12345",
    artifactDigest:"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    backupCompletedAtUtc:$backup_ago,measuredRpoSeconds:3600,measuredRtoSeconds:120} |
  .controls.neonMigrationRehearsal={status:"accepted",evidenceReference:"ci:neon-migration-rehearsal",evidenceFile:"neonMigrationRehearsal.json",
    evidenceSha256:$migration_digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
    verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test",
    workflowRunUrl:"https://github.com/example/apexerp/actions/runs/12345",
    backupArtifactDigest:"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    backupCompletedAtUtc:$backup_ago,measuredRpoSeconds:3600,measuredRtoSeconds:120,
    migrationCount:$migration_count,reconciledMigrationCount:9} |
  .controls.neonHistoryWindow={status:"accepted",evidenceReference:"ci:neon-history",evidenceFile:"neonHistoryWindow.json",
    evidenceSha256:$history_digest,verifiedAtUtc:$now,expiresAtUtc:$expiry,
    verificationMethod:"synthetic-ci-fixture",testRunReference:"ci:deployment-gate-self-test",historyWindowHours:6}
' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
cp "$tmp/manifest.json" "$tmp/managed-neon-manifest.baseline.json"
echo "TEST: switch fixture to managed Neon recovery profile"
export PRODUCTION_DATABASE_RECOVERY_MODE=managed_neon
export NEON_DIRECT_DATABASE_URL='postgresql://ci:ci@ep-example.c-2.us-east-1.aws.neon.tech/apex?sslmode=require'
export APEXERP_BACKUP_PASSPHRASE=ci-neon-backup-pass NEON_HISTORY_WINDOW_HOURS=6
export PRODUCTION_RPO_TARGET_SECONDS=86400 PRODUCTION_RTO_TARGET_SECONDS=900
unset POSTGRES_PASSWORD BACKUP_PASSPHRASE BACKUP_COPY_CMD BACKUP_PRUNE_CMD BACKUP_RETENTION_DAYS
unset WAL_ARCHIVE_DESTINATION WAL_RETENTION_DAYS POSTGRES_WAL_ARCHIVE_COMMAND POSTGRES_WAL_RESTORE_COMMAND PHYSICAL_BACKUP_FETCH_CMD
echo "TEST: managed Neon profile without self-hosted WAL configuration"
bash "$GATE" >/dev/null
cp "$tmp/evidence/neonBackupRestore.json" "$tmp/neonBackupRestore.baseline.json"
cp "$tmp/evidence/neonMigrationRehearsal.json" "$tmp/neonMigrationRehearsal.baseline.json"
refresh_neon_evidence_digest() {
  local digest
  digest="$(sha256sum "$tmp/evidence/neonBackupRestore.json" | awk '{print $1}')"
  jq --arg digest "$digest" '.controls.neonBackupRestore.evidenceSha256=$digest' "$tmp/manifest.json" > "$tmp/manifest.next.json"
  mv "$tmp/manifest.next.json" "$tmp/manifest.json"
  sign_manifest
}
refresh_migration_evidence_digest() {
  local digest
  digest="$(sha256sum "$tmp/evidence/neonMigrationRehearsal.json" | awk '{print $1}')"
  jq --arg digest "$digest" '.controls.neonMigrationRehearsal.evidenceSha256=$digest' "$tmp/manifest.json" > "$tmp/manifest.next.json"
  mv "$tmp/manifest.next.json" "$tmp/manifest.json"
  sign_manifest
}
jq '.rlsEnabledTables=138' "$tmp/neonMigrationRehearsal.baseline.json" > "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: incomplete tenant-table RLS enablement was accepted" >&2; exit 1; fi
cp "$tmp/neonMigrationRehearsal.baseline.json" "$tmp/evidence/neonMigrationRehearsal.json"
jq '.rlsForcedTables=138' "$tmp/neonMigrationRehearsal.baseline.json" > "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: incomplete tenant-table FORCE RLS coverage was accepted" >&2; exit 1; fi
cp "$tmp/neonMigrationRehearsal.baseline.json" "$tmp/evidence/neonMigrationRehearsal.json"
jq '.postgisInstalled=false' "$tmp/neonMigrationRehearsal.baseline.json" > "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: migration rehearsal without PostGIS was accepted" >&2; exit 1; fi
cp "$tmp/neonMigrationRehearsal.baseline.json" "$tmp/evidence/neonMigrationRehearsal.json"
jq '.signedRlsContextValid=false' "$tmp/neonMigrationRehearsal.baseline.json" > "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: migration rehearsal with invalid signed RLS context was accepted" >&2; exit 1; fi
cp "$tmp/neonMigrationRehearsal.baseline.json" "$tmp/evidence/neonMigrationRehearsal.json"
jq '.migrationCount=65' "$tmp/neonMigrationRehearsal.baseline.json" > "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: incomplete migration chain was accepted" >&2; exit 1; fi
cp "$tmp/neonMigrationRehearsal.baseline.json" "$tmp/evidence/neonMigrationRehearsal.json"
jq '.productionDatabaseModified=true' "$tmp/neonMigrationRehearsal.baseline.json" > "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: rehearsal that modified production was accepted" >&2; exit 1; fi
cp "$tmp/neonMigrationRehearsal.baseline.json" "$tmp/evidence/neonMigrationRehearsal.json"
refresh_migration_evidence_digest
jq '.extensionsMatched=false' "$tmp/neonBackupRestore.baseline.json" > "$tmp/evidence/neonBackupRestore.json"
refresh_neon_evidence_digest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: restore with extension drift was accepted" >&2; exit 1; fi
cp "$tmp/neonBackupRestore.baseline.json" "$tmp/evidence/neonBackupRestore.json"
refresh_neon_evidence_digest
# A backup can become stale between its restore drill and a later deployment.
export PRODUCTION_RPO_TARGET_SECONDS=3600
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: stale Neon backup was accepted at deployment time" >&2; exit 1; fi
export PRODUCTION_RPO_TARGET_SECONDS=86400
# The managed-Neon profile must reject a pooled endpoint, zero history, and missing restore evidence.
export NEON_DIRECT_DATABASE_URL='postgresql://ci:ci@ep-example-pooler.c-2.us-east-1.aws.neon.tech/apex?sslmode=require'
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: pooled Neon endpoint was accepted" >&2; exit 1; fi
export NEON_DIRECT_DATABASE_URL='postgresql://ci:ci@ep-example.c-2.us-east-1.aws.neon.tech/apex?sslmode=require' NEON_HISTORY_WINDOW_HOURS=0
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: zero-hour Neon history window was accepted" >&2; exit 1; fi
export NEON_HISTORY_WINDOW_HOURS=6
cp "$tmp/managed-neon-manifest.baseline.json" "$tmp/manifest.json"
jq 'del(.controls.neonMigrationRehearsal)' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: missing Neon migration rehearsal evidence was accepted" >&2; exit 1; fi
cp "$tmp/managed-neon-manifest.baseline.json" "$tmp/manifest.json"; sign_manifest
jq 'del(.controls.neonBackupRestore)' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"; sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: missing Neon backup/restore evidence was accepted" >&2; exit 1; fi
echo "PASS: deferred integrations do not block core ERP; enabled connectors require provider credentials and signed evidence; RLS/WAL/environment/evidence controls remain fail-closed."
