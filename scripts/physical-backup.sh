#!/usr/bin/env bash
# Creates an encrypted physical PostgreSQL base backup suitable for WAL replay/PITR.
set -euo pipefail
for tool in psql pg_basebackup tar openssl sha256sum; do command -v "$tool" >/dev/null 2>&1 || { echo "[physical-backup] FAIL: missing $tool" >&2; exit 1; }; done
: "${PGHOST:?PGHOST is required}" "${PGUSER:?PGUSER is required}" "${PGPASSWORD:?PGPASSWORD is required}"
: "${BACKUP_PASSPHRASE:?BACKUP_PASSPHRASE is required for physical backups}"
DIR="${PHYSICAL_BACKUP_DIR:-./backups/physical}"
RETENTION="${BACKUP_RETENTION_DAYS:-14}"
[[ "$RETENTION" =~ ^[1-9][0-9]*$ ]] || { echo "[physical-backup] FAIL: BACKUP_RETENTION_DAYS must be a positive integer" >&2; exit 1; }
mkdir -p "$DIR"; chmod 700 "$DIR"
work="$(mktemp -d)"
cleanup() { rm -rf "$work"; }
trap cleanup EXIT
stamp="$(date -u +%Y%m%dT%H%M%SZ)"
plain="$DIR/apexerp-physical-$stamp.tar.gz"
encrypted="$plain.enc"
external_tablespaces="$(psql -h "$PGHOST" -p "${PGPORT:-5432}" -U "$PGUSER" -d "${PGDATABASE:-postgres}" -Atqc "SELECT count(*) FROM pg_tablespace WHERE spcname NOT IN ('pg_default','pg_global')")"
[[ "$external_tablespaces" == "0" ]] || { echo "[physical-backup] FAIL: external tablespaces require explicit backup mapping; refusing an incomplete physical archive" >&2; exit 1; }
echo "[physical-backup] capturing physical base backup from $PGHOST"
pg_basebackup --no-password --verbose --format=plain --wal-method=stream --checkpoint=fast --pgdata="$work/data"
tar -C "$work" -czf "$plain" data
openssl enc -aes-256-cbc -pbkdf2 -iter 200000 -salt -pass env:BACKUP_PASSPHRASE -in "$plain" -out "$encrypted"
shred -u "$plain" 2>/dev/null || rm -f "$plain"
( cd "$DIR" && sha256sum "$(basename "$encrypted")" > "$(basename "$encrypted").sha256" )
chmod 600 "$encrypted" "$encrypted.sha256"
echo "[physical-backup] encrypted base backup created: $encrypted"
if [[ -n "${BACKUP_COPY_CMD:-}" ]]; then
  eval "${BACKUP_COPY_CMD//\{\}/\"$encrypted\"}"
  eval "${BACKUP_COPY_CMD//\{\}/\"$encrypted.sha256\"}"
fi
if [[ -n "${BACKUP_PRUNE_CMD:-}" ]]; then
  eval "${BACKUP_PRUNE_CMD//\{\}/$RETENTION}"
fi
find "$DIR" -type f \( -name 'apexerp-physical-*.tar.gz.enc' -o -name 'apexerp-physical-*.tar.gz.enc.sha256' \) -mtime +"$RETENTION" -delete
echo "[physical-backup] PASS: encrypted, checksummed physical base backup retained for $RETENTION days"
