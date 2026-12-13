#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/bin" "$tmp/out"
cat > "$tmp/bin/pg_dump" <<'SH'
#!/usr/bin/env bash
if [[ "${1:-}" == "--version" ]]; then
  echo "pg_dump (PostgreSQL) ${MOCK_PG_DUMP_MAJOR:-18}.0"
  exit 0
fi
out=""
while (($#)); do
  if [[ "$1" == "--file" ]]; then out="$2"; shift 2; else shift; fi
done
printf 'PGDUMP_TEST_ARCHIVE\n' > "$out"
SH
cat > "$tmp/bin/pg_restore" <<'SH'
#!/usr/bin/env bash
if [[ "${1:-}" == "--version" ]]; then
  echo "pg_restore (PostgreSQL) ${MOCK_PG_RESTORE_MAJOR:-18}.0"
  exit 0
fi
[[ "${1:-}" == "--list" ]] || exit 2
grep -q 'PGDUMP_TEST_ARCHIVE' "$2"
SH
cat > "$tmp/bin/psql" <<'SH'
#!/usr/bin/env bash
if [[ "$*" == *"SHOW server_version_num"* ]]; then
  printf '%s\n' "${MOCK_SERVER_VERSION_NUM:-180007}"
else
  if [[ -n "${MOCK_SOURCE_METADATA:-}" ]]; then
    printf '%s\n' "$MOCK_SOURCE_METADATA"
  else
    printf '{}\n'
  fi
fi
SH
chmod +x "$tmp/bin/pg_dump" "$tmp/bin/pg_restore" "$tmp/bin/psql"
export PATH="$tmp/bin:$PATH" BACKUP_DIR="$tmp/out" BACKUP_PASSPHRASE="test-passphrase-with-adequate-length"
export DATABASE_URL="postgresql://backup:test@ep-test.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
export MOCK_PG_DUMP_MAJOR=18 MOCK_PG_RESTORE_MAJOR=18 MOCK_SERVER_VERSION_NUM=180007
export MOCK_SOURCE_METADATA='{"serverVersion":"18.7","serverVersionNum":180007,"publicTableCount":132,"allTableCount":136,"schemaObjectCounts":{"public":132,"neon_auth":4},"migrationCount":10,"tenantPolicyCount":0,"rlsEnabledTables":0,"rlsForcedTables":0,"tenantKeyTableCount":100,"coreTableCount":7,"extensions":[{"name":"pg_session_jwt","version":"0.5.0"},{"name":"plpgsql","version":"1.0"},{"name":"postgis","version":"3.6.4"}]}'
bash "$ROOT/scripts/neon-free-backup.sh"
archive="$(find "$tmp/out" -name '*.dump.enc' -print -quit)"
metadata="$tmp/out/backup-source-metadata.json"
[[ -n "$archive" && -s "$archive" && -s "$archive.sha256" && -s "$archive.hmac" ]]
[[ -s "$metadata" && -s "$metadata.sha256" && -s "$metadata.hmac" ]]
python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); assert d["schemaObjectCounts"] == {"public":132,"neon_auth":4}' "$metadata"
target_schemas="$tmp/target-schemas.txt"
target_extensions="$tmp/target-extensions.txt"
cleanup_sql="$tmp/cleanup-schemas.sql"
printf '%s\n' public neon_auth tiger topology 'quoted"name' > "$target_schemas"
printf '%s\n' pg_session_jwt plpgsql postgis postgis_tiger_geocoder postgis_topology > "$target_extensions"
python3 "$ROOT/scripts/clean-neon-restore-schemas.py" "$metadata" "$target_schemas" "$target_extensions" > "$cleanup_sql"
grep -Fxq 'DROP EXTENSION IF EXISTS "postgis_tiger_geocoder" CASCADE;' "$cleanup_sql"
grep -Fxq 'DROP EXTENSION IF EXISTS "postgis_topology" CASCADE;' "$cleanup_sql"
grep -Fxq 'DROP SCHEMA IF EXISTS "tiger" CASCADE;' "$cleanup_sql"
grep -Fxq 'DROP SCHEMA IF EXISTS "topology" CASCADE;' "$cleanup_sql"
grep -Fxq 'DROP SCHEMA IF EXISTS "quoted""name" CASCADE;' "$cleanup_sql"
if grep -Eq 'DROP EXTENSION.*"(pg_session_jwt|plpgsql|postgis)"' "$cleanup_sql"; then
  echo "FAIL: source extensions were scheduled for removal" >&2; exit 1
fi
if grep -Eq 'DROP SCHEMA.*"(public|neon_auth)"' "$cleanup_sql"; then
  echo "FAIL: source schemas were scheduled for removal" >&2; exit 1
fi
(cd "$tmp/out" && sha256sum -c "$(basename "$archive").sha256" && sha256sum -c "$(basename "$metadata").sha256")
expected_hmac="$(openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" "$archive" | awk '{print $2}')"
actual_hmac="$(awk '{print $2}' "$archive.hmac")"
[[ "$expected_hmac" == "$actual_hmac" ]]
expected_metadata_hmac="$(openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" "$metadata" | awk '{print $2}')"
actual_metadata_hmac="$(awk '{print $2}' "$metadata.hmac")"
[[ "$expected_metadata_hmac" == "$actual_metadata_hmac" ]]
cp "$archive" "$tmp/tampered.dump.enc"
printf 'tamper' >> "$tmp/tampered.dump.enc"
tampered_hmac="$(openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" "$tmp/tampered.dump.enc" | awk '{print $2}')"
[[ "$tampered_hmac" != "$actual_hmac" ]]
openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE -in "$archive" -out "$tmp/restored.dump"
grep -q 'PGDUMP_TEST_ARCHIVE' "$tmp/restored.dump"
if MOCK_PG_DUMP_MAJOR=17 bash "$ROOT/scripts/neon-free-backup.sh" >/dev/null 2>&1; then
  echo "FAIL: PostgreSQL 17 pg_dump was accepted for PostgreSQL 18 source" >&2; exit 1
fi
if MOCK_PG_RESTORE_MAJOR=17 bash "$ROOT/scripts/neon-free-backup.sh" >/dev/null 2>&1; then
  echo "FAIL: PostgreSQL 17 pg_restore was accepted for PostgreSQL 18 source" >&2; exit 1
fi
if DATABASE_URL="postgresql://backup:test@ep-test-pooler.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require" bash "$ROOT/scripts/neon-free-backup.sh" >/dev/null 2>&1; then
  echo "FAIL: pooled Neon endpoint was accepted" >&2; exit 1
fi
echo "PASS: direct-host enforcement, exact PostgreSQL 18 client/server compatibility, encrypted dump, authenticated source metadata, checksum, HMAC tamper detection and decryptability."
