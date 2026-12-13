#!/usr/bin/env bash
# Neon Free-compatible daily logical backup. Neon-managed WAL/physical backups are not accessible here.
set -euo pipefail
fail() { echo "[neon-backup] FAIL: $*" >&2; exit 1; }
for tool in psql pg_dump pg_restore openssl sha256sum python3; do command -v "$tool" >/dev/null 2>&1 || fail "missing required utility: $tool"; done
: "${DATABASE_URL:?DATABASE_URL must contain the direct, unpooled Neon connection URI}"
: "${BACKUP_PASSPHRASE:?BACKUP_PASSPHRASE is required}"
[[ "${#BACKUP_PASSPHRASE}" -ge 24 ]] || fail "BACKUP_PASSPHRASE must contain at least 24 characters"
[[ "$DATABASE_URL" == postgresql://* || "$DATABASE_URL" == postgres://* ]] || fail "DATABASE_URL must be a PostgreSQL URI"
if [[ "$DATABASE_URL" =~ @([^:/?]+) ]]; then host="${BASH_REMATCH[1]}"; else fail "DATABASE_URL host could not be parsed"; fi
[[ "$host" != *-pooler* ]] || fail "use Neon's direct (unpooled) hostname for pg_dump, not the -pooler hostname"
export PGSSLMODE=require PGCONNECT_TIMEOUT="${PGCONNECT_TIMEOUT:-15}"

server_version_num="$(psql "$DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --command 'SHOW server_version_num')"
[[ "$server_version_num" =~ ^[0-9]+$ ]] || fail "could not determine PostgreSQL server_version_num"
server_major="$((server_version_num / 10000))"
dump_version="$(pg_dump --version)"
restore_version="$(pg_restore --version)"
dump_major="$(sed -E 's/^pg_dump \(PostgreSQL\) ([0-9]+).*/\1/' <<<"$dump_version")"
restore_major="$(sed -E 's/^pg_restore \(PostgreSQL\) ([0-9]+).*/\1/' <<<"$restore_version")"
[[ "$dump_major" == "$server_major" ]] || fail "pg_dump major $dump_major must match source server major $server_major"
[[ "$restore_major" == "$server_major" ]] || fail "pg_restore major $restore_major must match source server major $server_major"
echo "[neon-backup] source server major $server_major; $dump_version; $restore_version"

out="${BACKUP_DIR:-./backups}"
mkdir -p "$out"
chmod 700 "$out"
stamp="$(date -u +%Y%m%dT%H%M%SZ)"
plain="$out/apexerp-neon-$stamp.dump"
encrypted="$plain.enc"
tmp="$plain.tmp"
metadata="$out/backup-source-metadata.json"
trap 'rm -f "$plain" "$tmp"' EXIT

echo "[neon-backup] recording source catalog metadata"
psql "$DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --command "
SELECT jsonb_build_object(
  'serverVersion', current_setting('server_version'),
  'serverVersionNum', current_setting('server_version_num')::integer,
  'publicTableCount', (SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'),
  'allTableCount', (SELECT count(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema')),
  'schemaObjectCounts', (SELECT coalesce(jsonb_object_agg(schema_name, object_count ORDER BY schema_name), '{}'::jsonb) FROM (SELECT table_schema AS schema_name, count(*)::integer AS object_count FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') GROUP BY table_schema) schema_counts),
  'migrationCount', (SELECT count(*) FROM public.\"__EFMigrationsHistory\"),
  'tenantPolicyCount', (SELECT count(*) FROM pg_policies WHERE schemaname = 'public'),
  'rlsEnabledTables', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relrowsecurity),
  'rlsForcedTables', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relforcerowsecurity),
  'tenantKeyTableCount', (SELECT count(DISTINCT c.table_name) FROM information_schema.columns c JOIN information_schema.tables t ON t.table_schema=c.table_schema AND t.table_name=c.table_name AND t.table_type='BASE TABLE' WHERE c.table_schema='public' AND c.data_type='uuid' AND c.column_name IN ('CompanyId','TenantId')),
  'coreTableCount', (SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ('Companies','CustomerOrganisations','Users','JournalEntries','JournalLines','AuditLogs','PurchaseOrders')),
  'extensions', (SELECT coalesce(jsonb_agg(jsonb_build_object('name', extname, 'version', extversion) ORDER BY extname), '[]'::jsonb) FROM pg_extension)
)::text;" > "$metadata"
[[ -s "$metadata" ]] || fail "source catalog metadata was empty"
python3 -m json.tool "$metadata" >/dev/null || fail "source catalog metadata was not valid JSON"
chmod 600 "$metadata"
( cd "$out" && sha256sum "$(basename "$metadata")" > "$(basename "$metadata").sha256" )
openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" -out "$metadata.hmac" "$metadata" >/dev/null
chmod 600 "$metadata.sha256" "$metadata.hmac"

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
echo "[neon-backup] PASS: encrypted logical backup, source metadata, checksums and keyed authentication sidecars created: $encrypted"
