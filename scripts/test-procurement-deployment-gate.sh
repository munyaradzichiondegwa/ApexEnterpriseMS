#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GATE="$ROOT/scripts/procurement-deployment-gate.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key.pem" >/dev/null 2>&1
openssl pkey -in "$tmp/key.pem" -pubout -out "$tmp/pub.pem" >/dev/null 2>&1
mkdir -p "$tmp/evidence"
now="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
expiry="$(date -u -d '+30 days' +%Y-%m-%dT%H:%M:%SZ)"
jq -n --arg now "$now" --arg expiry "$expiry" '{
  schemaVersion:2, environment:"production", targetEnvironmentId:"ci-production",
  approvedBy:"CI acceptance fixture", approvedAtUtc:$now, expiresAtUtc:$expiry, controls:{}
}' > "$tmp/manifest.json"

controls=(prazEgp statutoryIdentity qualifiedSignature performanceSecurity thirdPartyDms notificationDelivery paymentDisbursement fxSource objectStoreRetention walRetention secureErasure)
for c in "${controls[@]}"; do
  printf '{"control":"%s","fixture":"synthetic-ci-only"}\n' "$c" > "$tmp/evidence/$c.json"
  digest="$(sha256sum "$tmp/evidence/$c.json" | awk '{print $1}')"
  jq --arg c "$c" --arg now "$now" --arg expiry "$expiry" --arg digest "$digest" '
    .controls[$c] = {
      status:"accepted", evidenceReference:("ci:" + $c), evidenceFile:($c + ".json"),
      evidenceSha256:$digest, verifiedAtUtc:$now, expiresAtUtc:$expiry,
      verificationMethod:"synthetic-ci-fixture", testRunReference:"ci:deployment-gate-self-test"
    }
  ' "$tmp/manifest.json" > "$tmp/manifest.next.json"
  mv "$tmp/manifest.next.json" "$tmp/manifest.json"
done
sign_manifest() { openssl dgst -sha256 -sign "$tmp/key.pem" -out "$tmp/manifest.sig" "$tmp/manifest.json"; }
sign_manifest
export ASPNETCORE_ENVIRONMENT=Production RLS_ENABLED=true
export JWT_SECRET="$(openssl rand -hex 32)" POSTGRES_PASSWORD=ci-password APEX_RUNTIME_PASSWORD=ci-runtime-password-0123456789-abcdef BACKUP_PASSPHRASE=ci-pass
export FRONTEND_ORIGIN=https://erp.example.test NEXT_PUBLIC_API_URL=https://api.example.test
export BACKUP_COPY_CMD='echo {}' BACKUP_PRUNE_CMD='echo {}' BACKUP_RETENTION_DAYS=30
export WAL_ARCHIVE_DESTINATION=s3://ci/wal WAL_RETENTION_DAYS=35 POSTGRES_WAL_ARCHIVE_COMMAND='test -f "$1"'
export OBJECT_STORE_ENDPOINT=https://s3.example.test OBJECT_STORE_BUCKET=ci OBJECT_STORE_ACCESS_KEY=ci OBJECT_STORE_SECRET_KEY=ci OBJECT_STORE_VERSION_EXPIRY_POLICY_ID=ci OBJECT_STORE_IMMUTABLE_RETENTION_DAYS=35
export PRAZ_EGP_BASE_URL=https://praz.example.test PRAZ_EGP_CLIENT_ID=ci PRAZ_EGP_CLIENT_SECRET=ci PRAZ_EGP_CA_BUNDLE="$tmp/ca.pem"
export STATUTORY_IDENTITY_BASE_URL=https://identity.example.test STATUTORY_IDENTITY_CLIENT_ID=ci STATUTORY_IDENTITY_CLIENT_SECRET=ci STATUTORY_IDENTITY_CA_BUNDLE="$tmp/ca.pem"
export PERFORMANCE_SECURITY_BASE_URL=https://security.example.test PERFORMANCE_SECURITY_CLIENT_ID=ci PERFORMANCE_SECURITY_CLIENT_SECRET=ci PERFORMANCE_SECURITY_CA_BUNDLE="$tmp/ca.pem"
export PROCUREMENT_DMS_BASE_URL=https://dms.example.test PROCUREMENT_DMS_CLIENT_ID=ci PROCUREMENT_DMS_CLIENT_SECRET=ci PROCUREMENT_DMS_CA_BUNDLE="$tmp/ca.pem"
export NOTIFICATION_PROVIDER_BASE_URL=https://notify.example.test NOTIFICATION_PROVIDER_CLIENT_ID=ci NOTIFICATION_PROVIDER_CLIENT_SECRET=ci NOTIFICATION_PROVIDER_CALLBACK_SECRET=ci
export PAYMENT_DISBURSEMENT_BASE_URL=https://payments.example.test PAYMENT_DISBURSEMENT_CLIENT_ID=ci PAYMENT_DISBURSEMENT_CLIENT_SECRET=ci PAYMENT_DISBURSEMENT_CALLBACK_SECRET=ci
export FX_RATE_SOURCE_BASE_URL=https://fx.example.test FX_RATE_SOURCE_CLIENT_ID=ci FX_RATE_SOURCE_CLIENT_SECRET=ci FX_RATE_SOURCE_CA_BUNDLE="$tmp/ca.pem"
export QUALIFIED_SIGNATURE_TRUST_BUNDLE="$tmp/ca.pem" QUALIFIED_SIGNATURE_REVOCATION_URL=https://revocation.example.test
export SECURE_ERASURE_VERIFIER_BASE_URL=https://erase.example.test SECURE_ERASURE_VERIFIER_CLIENT_ID=ci SECURE_ERASURE_VERIFIER_CLIENT_SECRET=ci SECURE_ERASURE_VERIFIER_CA_BUNDLE="$tmp/ca.pem"
touch "$tmp/ca.pem"
export PROCUREMENT_ACCEPTANCE_MANIFEST="$tmp/manifest.json" PROCUREMENT_ACCEPTANCE_SIGNATURE="$tmp/manifest.sig" PROCUREMENT_ACCEPTANCE_PUBLIC_KEY="$tmp/pub.pem"
export PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256="$(sha256sum "$tmp/pub.pem" | awk '{print $1}')"
export PRODUCTION_ENVIRONMENT_ID=ci-production PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR="$tmp/evidence"

bash "$GATE" >/dev/null
if env -u PRAZ_EGP_CLIENT_SECRET bash "$GATE" >/dev/null 2>&1; then echo "FAIL: missing provider secret was accepted" >&2; exit 1; fi
export RLS_ENABLED=false
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: disabled RLS was accepted" >&2; exit 1; fi
export RLS_ENABLED=true

printf 'tampered\n' >> "$tmp/evidence/prazEgp.json"
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: modified evidence bytes were accepted" >&2; exit 1; fi
printf '{"control":"prazEgp","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/prazEgp.json"
rm "$tmp/evidence/walRetention.json"
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: missing evidence file was accepted" >&2; exit 1; fi
printf '{"control":"walRetention","fixture":"synthetic-ci-only"}\n' > "$tmp/evidence/walRetention.json"

export PRODUCTION_ENVIRONMENT_ID=wrong-production
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: manifest for another production environment was accepted" >&2; exit 1; fi
export PRODUCTION_ENVIRONMENT_ID=ci-production

jq '.controls.fxSource.expiresAtUtc = "2000-01-01T00:00:00Z"' "$tmp/manifest.json" > "$tmp/manifest.next.json"
mv "$tmp/manifest.next.json" "$tmp/manifest.json"
sign_manifest
if bash "$GATE" >/dev/null 2>&1; then echo "FAIL: expired provider evidence was accepted" >&2; exit 1; fi

echo "PASS: gate accepts a valid signed evidence bundle and rejects missing secrets, disabled RLS, changed/missing evidence, wrong environment and expired evidence."
