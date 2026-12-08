#!/usr/bin/env bash
# Neon Free-compatible daily logical backup. Neon-managed WAL/physical backups are not accessible here.
set -euo pipefail
fail() { echo "[neon-backup] FAIL: $*" >&2; exit 1; }
for tool in pg_dump pg_restore openssl sha256sum; do command -v "$tool" >/dev/null 2>&1 || fail "missing required utility: $tool"; done
: "${DATABASE_URL:?DATABASE_URL must contain the direct, unpooled Neon connection URI}"
: "${BACKUP_PASSPHRASE:?BACKUP_PASSPHRASE is required}"
[[ "${#BACKUP_PASSPHRASE}" -ge 24 ]] || fail "BACKUP_PASSPHRASE must contain at least 24 characters"
[[ "$DATABASE_URL" == postgresql://* || "$DATABASE_URL" == postgres://* ]] || fail "DATABASE_URL must be a PostgreSQL URI"
if [[ "$DATABASE_URL" =~ @([^:/?]+) ]]; then host="${BASH_REMATCH[1]}"; else fail "DATABASE_URL host could not be parsed"; fi
[[ "$host" != *-pooler* ]] || fail "use Neon's direct (unpooled) hostname for pg_dump, not the -pooler hostname"
export PGSSLMODE=require PGCONNECT_TIMEOUT="${PGCONNECT_TIMEOUT:-15}"
out="${BACKUP_DIR:-./backups}"
mkdir -p "$out"
chmod 700 "$out"
stamp="$(date -u +%Y%m%dT%H%M%SZ)"
plain="$out/apexerp-neon-$stamp.dump"
encrypted="$plain.enc"
tmp="$plain.tmp"
trap 'rm -f "$plain" "$tmp"' EXIT
echo "[neon-backup] creating consistent logical dump from direct Neon connection"
pg_dump --format=custom --compress=6 --no-owner --no-privileges --file "$tmp" "$DATABASE_URL"
[[ -s "$tmp" ]] || fail "pg_dump produced an empty archive"
pg_restore --list "$tmp" >/dev/null || fail "pg_dump archive failed its structural integrity check"
openssl enc -aes-256-cbc -pbkdf2 -iter 200000 -salt -pass env:BACKUP_PASSPHRASE -in "$tmp" -out "$encrypted"
rm -f "$tmp"
chmod 600 "$encrypted"
( cd "$out" && sha256sum "$(basename "$encrypted")" > "$(basename "$encrypted").sha256" )
openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" -out "$encrypted.hmac" "$encrypted" >/dev/null
chmod 600 "$encrypted.sha256" "$encrypted.hmac"
echo "[neon-backup] PASS: encrypted logical backup, checksum and keyed authentication sidecars created: $encrypted"
