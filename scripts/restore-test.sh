#!/usr/bin/env bash
# Proves a backup can actually be restored (APEXERP spec 29 / acceptance AR-013).
set -euo pipefail
BACKUP_DIR="${BACKUP_DIR:-./backups}"
SCRATCH="${SCRATCH_DB:-apexerp_restore_test}"
MAX_AGE_H="${MAX_BACKUP_AGE_HOURS:-26}"
[[ "$SCRATCH" =~ ^[A-Za-z_][A-Za-z0-9_]{0,62}$ ]] || { echo "[restore-test] FAIL: SCRATCH_DB must be a simple PostgreSQL identifier" >&2; exit 1; }
[[ "$MAX_AGE_H" =~ ^(0|[1-9][0-9]*)$ ]] || { echo "[restore-test] FAIL: MAX_BACKUP_AGE_HOURS must be a non-negative integer" >&2; exit 1; }
latest="$(ls -1t "$BACKUP_DIR"/apexerp-*.dump "$BACKUP_DIR"/apexerp-*.dump.enc 2>/dev/null | head -n1 || true)"
[[ -n "$latest" ]] || { echo "[restore-test] FAIL: no backups found in $BACKUP_DIR"; exit 1; }
checksum="${latest}.sha256"
[[ -f "$checksum" ]] || { echo "[restore-test] FAIL: checksum sidecar is missing: $checksum"; exit 1; }
age_h=$(( ( $(date +%s) - $(stat -c %Y "$latest") ) / 3600 ))
echo "[restore-test] newest backup: $latest (${age_h} h old)"
[[ $age_h -ge 0 && $age_h -le $MAX_AGE_H ]] || { echo "[restore-test] FAIL: backup age is outside the allowed 0-$MAX_AGE_H h window" >&2; exit 1; }
( cd "$BACKUP_DIR" && sha256sum --check --status "$(basename "$checksum")" ) || { echo "[restore-test] FAIL: checksum mismatch" >&2; exit 1; }
echo "[restore-test] checksum OK"
work="$latest"; tmp=""; scratch_created=0
cleanup() {
  if [[ "$scratch_created" == "1" ]]; then psql -v ON_ERROR_STOP=1 -q -d postgres -c "DROP DATABASE IF EXISTS \"$SCRATCH\"" >/dev/null 2>&1 || true; fi
  if [[ -n "$tmp" ]]; then shred -u "$tmp" 2>/dev/null || rm -f "$tmp"; fi
}
trap cleanup EXIT
if [[ "$latest" == *.enc ]]; then
  : "${BACKUP_PASSPHRASE:?BACKUP_PASSPHRASE is required to restore an encrypted backup}"
  tmp="$(mktemp)"
  openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE -in "$latest" -out "$tmp"
  work="$tmp"
fi
psql -v ON_ERROR_STOP=1 -q -d postgres -c "DROP DATABASE IF EXISTS \"$SCRATCH\""
psql -v ON_ERROR_STOP=1 -q -d postgres -c "CREATE DATABASE \"$SCRATCH\""
scratch_created=1
start=$(date +%s)
pg_restore --no-owner --no-privileges --exit-on-error --dbname "$SCRATCH" "$work"
secs=$(( $(date +%s) - start ))
echo "[restore-test] restored in ${secs} s"
q() { psql -At -v ON_ERROR_STOP=1 -d "$SCRATCH" -c "$1"; }
tables="$(q "select count(*) from information_schema.tables where table_schema='public' and table_type='BASE TABLE'")"
[[ "$tables" =~ ^[0-9]+$ && "$tables" -gt 0 ]] || { echo "[restore-test] FAIL: restored database has no public tables" >&2; exit 1; }
if [[ "$(q "select to_regclass('public.\"JournalLines\"') is not null")" == "t" ]]; then
  diff="$(q "select coalesce(sum(\"BaseDebit\"),0) - coalesce(sum(\"BaseCredit\"),0) from \"JournalLines\"")"
  [[ "$diff" == "0" || "$diff" == "0.000000" ]] || { echo "[restore-test] FAIL: restored ledger is out of balance by $diff" >&2; exit 1; }
  echo "[restore-test] ledger balances ($(q "select count(*) from \"JournalLines\"") lines)"
fi
if [[ "$(q "select to_regclass('public.\"AuditLogs\"') is not null")" == "t" ]]; then
  triggers="$(q "select count(*) from pg_trigger where tgrelid = 'public.\"AuditLogs\"'::regclass and not tgisinternal")"
  [[ "$triggers" =~ ^[0-9]+$ && "$triggers" -ge 1 ]] || { echo "[restore-test] FAIL: audit-log append-only trigger is missing after restore" >&2; exit 1; }
  echo "[restore-test] audit-log append-only guard present"
fi
psql -v ON_ERROR_STOP=1 -q -d postgres -c "DROP DATABASE \"$SCRATCH\""
scratch_created=0
echo "[restore-test] PASS: $tables tables, backup age $age_h h (RPO evidence), restore time $secs s (RTO evidence)"
