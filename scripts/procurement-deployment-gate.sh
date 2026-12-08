#!/usr/bin/env bash
# Production procurement acceptance gate.
# Verifies a detached-signature-approved acceptance manifest AND live provider/deployment
# configuration. It never prints secret values. This is a release gate, not a provider emulator.
set -euo pipefail

fail() { echo "[procurement-gate] BLOCKED: $*" >&2; exit 1; }
need() { local n="$1"; [[ -n "${!n:-}" ]] || fail "required configuration is missing: $n"; }
https() { local n="$1" v="${!1:-}"; [[ "$v" == https://* ]] || fail "$n must be an HTTPS URL"; }

if [[ "${1:-}" == "--help" ]]; then
  echo "Usage: PROCUREMENT_ACCEPTANCE_MANIFEST=... PROCUREMENT_ACCEPTANCE_SIGNATURE=... PROCUREMENT_ACCEPTANCE_PUBLIC_KEY=... PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256=... bash scripts/procurement-deployment-gate.sh"
  exit 0
fi

for tool in jq openssl sha256sum; do command -v "$tool" >/dev/null 2>&1 || fail "required utility is unavailable: $tool"; done
[[ "${ASPNETCORE_ENVIRONMENT:-}" == "Production" ]] || fail "ASPNETCORE_ENVIRONMENT must be Production"
[[ "${RLS_ENABLED:-}" == "true" ]] || fail "RLS_ENABLED must be true"
for n in JWT_SECRET POSTGRES_PASSWORD APEX_RUNTIME_PASSWORD BACKUP_PASSPHRASE FRONTEND_ORIGIN NEXT_PUBLIC_API_URL; do need "$n"; done
[[ "${#JWT_SECRET}" -ge 48 ]] || fail "JWT_SECRET must contain at least 48 characters"
[[ "${#APEX_RUNTIME_PASSWORD}" -ge 32 ]] || fail "APEX_RUNTIME_PASSWORD must contain at least 32 characters"
[[ "$JWT_SECRET" != *change* && "$JWT_SECRET" != *example* && "$JWT_SECRET" != *dev-only* ]] || fail "JWT_SECRET is a placeholder"
[[ "$FRONTEND_ORIGIN" == https://* ]] || fail "FRONTEND_ORIGIN must use HTTPS"
[[ "$NEXT_PUBLIC_API_URL" == https://* ]] || fail "NEXT_PUBLIC_API_URL must use HTTPS"
need BACKUP_COPY_CMD
need BACKUP_PRUNE_CMD
[[ "${BACKUP_RETENTION_DAYS:-}" =~ ^[1-9][0-9]*$ ]] || fail "BACKUP_RETENTION_DAYS must be a positive integer"
need WAL_ARCHIVE_DESTINATION
need POSTGRES_WAL_ARCHIVE_COMMAND
[[ "${WAL_RETENTION_DAYS:-}" =~ ^[1-9][0-9]*$ ]] || fail "WAL_RETENTION_DAYS must be a positive integer"
need OBJECT_STORE_ENDPOINT
https OBJECT_STORE_ENDPOINT
for n in OBJECT_STORE_BUCKET OBJECT_STORE_ACCESS_KEY OBJECT_STORE_SECRET_KEY OBJECT_STORE_VERSION_EXPIRY_POLICY_ID OBJECT_STORE_IMMUTABLE_RETENTION_DAYS; do need "$n"; done
[[ "${OBJECT_STORE_IMMUTABLE_RETENTION_DAYS}" =~ ^[1-9][0-9]*$ ]] || fail "OBJECT_STORE_IMMUTABLE_RETENTION_DAYS must be a positive integer"

# Provider endpoints and credentials are intentionally provider-specific. A generic URL or
# SMTP relay acceptance is not treated as an authenticated statutory/provider integration.
for n in PRAZ_EGP_BASE_URL STATUTORY_IDENTITY_BASE_URL PERFORMANCE_SECURITY_BASE_URL PROCUREMENT_DMS_BASE_URL NOTIFICATION_PROVIDER_BASE_URL PAYMENT_DISBURSEMENT_BASE_URL FX_RATE_SOURCE_BASE_URL SECURE_ERASURE_VERIFIER_BASE_URL; do
  need "$n"; https "$n"
done
for n in PRAZ_EGP_CLIENT_ID PRAZ_EGP_CLIENT_SECRET PRAZ_EGP_CA_BUNDLE \
  STATUTORY_IDENTITY_CLIENT_ID STATUTORY_IDENTITY_CLIENT_SECRET STATUTORY_IDENTITY_CA_BUNDLE \
  PERFORMANCE_SECURITY_CLIENT_ID PERFORMANCE_SECURITY_CLIENT_SECRET PERFORMANCE_SECURITY_CA_BUNDLE \
  PROCUREMENT_DMS_CLIENT_ID PROCUREMENT_DMS_CLIENT_SECRET PROCUREMENT_DMS_CA_BUNDLE \
  NOTIFICATION_PROVIDER_CLIENT_ID NOTIFICATION_PROVIDER_CLIENT_SECRET NOTIFICATION_PROVIDER_CALLBACK_SECRET \
  PAYMENT_DISBURSEMENT_CLIENT_ID PAYMENT_DISBURSEMENT_CLIENT_SECRET PAYMENT_DISBURSEMENT_CALLBACK_SECRET \
  FX_RATE_SOURCE_CLIENT_ID FX_RATE_SOURCE_CLIENT_SECRET FX_RATE_SOURCE_CA_BUNDLE \
  QUALIFIED_SIGNATURE_TRUST_BUNDLE QUALIFIED_SIGNATURE_REVOCATION_URL \
  SECURE_ERASURE_VERIFIER_CLIENT_ID SECURE_ERASURE_VERIFIER_CLIENT_SECRET SECURE_ERASURE_VERIFIER_CA_BUNDLE; do need "$n"; done
[[ -f "$PRAZ_EGP_CA_BUNDLE" && -f "$STATUTORY_IDENTITY_CA_BUNDLE" && -f "$PERFORMANCE_SECURITY_CA_BUNDLE" && -f "$PROCUREMENT_DMS_CA_BUNDLE" && -f "$FX_RATE_SOURCE_CA_BUNDLE" && -f "$SECURE_ERASURE_VERIFIER_CA_BUNDLE" && -f "$QUALIFIED_SIGNATURE_TRUST_BUNDLE" ]] || fail "one or more configured CA/trust bundle files do not exist"
https QUALIFIED_SIGNATURE_REVOCATION_URL

need PROCUREMENT_ACCEPTANCE_MANIFEST
need PROCUREMENT_ACCEPTANCE_SIGNATURE
need PROCUREMENT_ACCEPTANCE_PUBLIC_KEY
need PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256
[[ -f "$PROCUREMENT_ACCEPTANCE_MANIFEST" && -f "$PROCUREMENT_ACCEPTANCE_SIGNATURE" && -f "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY" ]] || fail "acceptance manifest, detached signature, or public key file is missing"
actual_key_hash="$(sha256sum "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY" | awk '{print $1}')"
[[ "$actual_key_hash" == "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY_SHA256" ]] || fail "acceptance public-key fingerprint does not match the pinned SHA-256"
openssl dgst -sha256 -verify "$PROCUREMENT_ACCEPTANCE_PUBLIC_KEY" -signature "$PROCUREMENT_ACCEPTANCE_SIGNATURE" "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null 2>&1 || fail "acceptance manifest signature is invalid"
jq -e '.schemaVersion == 1 and .environment == "production" and (.approvedBy|type=="string" and length>0) and (.approvedAtUtc|type=="string" and length>0) and (.controls|type=="object")' "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null || fail "acceptance manifest schema or approval metadata is invalid"

controls=(prazEgp statutoryIdentity qualifiedSignature performanceSecurity thirdPartyDms notificationDelivery paymentDisbursement fxSource objectStoreRetention walRetention secureErasure)
for c in "${controls[@]}"; do
  jq -e --arg c "$c" '.controls[$c].status == "accepted" and (.controls[$c].evidenceReference|type=="string" and length>0)' "$PROCUREMENT_ACCEPTANCE_MANIFEST" >/dev/null || fail "signed acceptance manifest does not contain accepted evidence for $c"
done

echo "[procurement-gate] PASS: production configuration, external provider endpoints, trust material, retention controls and signed acceptance evidence are present."
echo "[procurement-gate] No provider transaction has been executed by this preflight; live connectivity/contract tests remain a separate deployment verification."
