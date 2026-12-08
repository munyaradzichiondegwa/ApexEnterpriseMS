#!/usr/bin/env bash
# Isolated point-in-time restore drill from a physical base backup plus archived WAL.
# This script never connects to or modifies the source database except to request a WAL switch.
set -euo pipefail
for tool in psql pg_ctl pg_isready openssl sha256sum tar jq date su-exec; do
  command -v "$tool" >/dev/null 2>&1 || { echo "[pitr-test] FAIL: missing $tool" >&2; exit 1; }
done
: "${PGUSER:?PGUSER is required}" "${PGPASSWORD:?PGPASSWORD is required}"
: "${PGDATABASE:?PGDATABASE is required}" "${BACKUP_PASSPHRASE:?BACKUP_PASSPHRASE is required}"
source_available="${PITR_SOURCE_AVAILABLE:-true}"
recovery_started_utc="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
recovery_started_epoch="$(date -u +%s)"
[[ "$source_available" == "true" || "$source_available" == "false" ]] || { echo "[pitr-test] FAIL: PITR_SOURCE_AVAILABLE must be true or false" >&2; exit 1; }
if [[ "$source_available" == "true" ]]; then : "${PGHOST:?source PGHOST is required}"; fi
: "${PITR_RESTORE_COMMAND:?PITR_RESTORE_COMMAND must fetch archived WAL using %f and %p}"
: "${PHYSICAL_BACKUP_FETCH_CMD:?PHYSICAL_BACKUP_FETCH_CMD must fetch encrypted physical backups from off-host storage}"
: "${PITR_TARGET_TIME_UTC:?set PITR_TARGET_TIME_UTC to an explicit UTC recovery target}"
: "${PRODUCTION_RPO_TARGET_SECONDS:?set the approved RPO target}" "${PRODUCTION_RTO_TARGET_SECONDS:?set the approved RTO target}"
[[ "$PRODUCTION_RPO_TARGET_SECONDS" =~ ^[1-9][0-9]*$ && "$PRODUCTION_RTO_TARGET_SECONDS" =~ ^[1-9][0-9]*$ ]] || { echo "[pitr-test] FAIL: RPO/RTO targets must be positive integers" >&2; exit 1; }
[[ "$PITR_TARGET_TIME_UTC" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || { echo "[pitr-test] FAIL: target must be ISO-8601 UTC ending in Z" >&2; exit 1; }
[[ "$(date -u -d "$PITR_TARGET_TIME_UTC" +%Y-%m-%dT%H:%M:%SZ)" == "$PITR_TARGET_TIME_UTC" ]] || { echo "[pitr-test] FAIL: target is not a valid UTC calendar timestamp" >&2; exit 1; }
TARGET_EPOCH="$(date -u -d "$PITR_TARGET_TIME_UTC" +%s)"
POSTGRES_RECOVERY_TARGET="$(date -u -d "$PITR_TARGET_TIME_UTC" '+%Y-%m-%d %H:%M:%S+00')"
NOW_EPOCH="$(date -u +%s)"
(( TARGET_EPOCH < NOW_EPOCH )) || { echo "[pitr-test] FAIL: recovery target must be in the past" >&2; exit 1; }
if [[ "$source_available" == "true" ]]; then
  # When the source is available, force its active WAL segment into the archive
  # so the drill also verifies the archive_command and restore_command pair.
  wal_to_archive="$(psql -h "$PGHOST" -p "${PGPORT:-5432}" -U "$PGUSER" -d "$PGDATABASE" -Atqc 'SELECT pg_walfile_name(pg_switch_wal() - 1)')"
  wait_seconds="${PITR_ARCHIVE_WAIT_SECONDS:-120}"
  [[ "$wait_seconds" =~ ^[1-9][0-9]*$ ]] || { echo "[pitr-test] FAIL: PITR_ARCHIVE_WAIT_SECONDS must be positive" >&2; exit 1; }
  archived=false
  for _ in $(seq 1 "$wait_seconds"); do
    last_archived="$(psql -h "$PGHOST" -p "${PGPORT:-5432}" -U "$PGUSER" -d "$PGDATABASE" -Atqc "SELECT coalesce(last_archived_wal,'') FROM pg_stat_archiver")"
    if [[ -n "$last_archived" && "$last_archived" == "$wal_to_archive" || "$last_archived" > "$wal_to_archive" ]]; then archived=true; break; fi
    sleep 1
  done
  [[ "$archived" == true ]] || { echo "[pitr-test] FAIL: source WAL segment $wal_to_archive was not confirmed archived" >&2; exit 1; }
else
  echo "[pitr-test] source is unavailable; using only retained physical backup and off-host WAL archive"
fi
DIR="${PHYSICAL_BACKUP_DIR:-./backups/physical}"
mkdir -p "$DIR"
echo "[pitr-test] retrieving encrypted physical base backups from off-host storage"
eval "$PHYSICAL_BACKUP_FETCH_CMD"
latest="$(ls -1t "$DIR"/apexerp-physical-*.tar.gz.enc 2>/dev/null | head -n1 || true)"
[[ -n "$latest" ]] || { echo "[pitr-test] FAIL: no encrypted physical base backup found" >&2; exit 1; }
checksum="${latest}.sha256"
[[ -f "$checksum" ]] || { echo "[pitr-test] FAIL: physical backup checksum sidecar missing" >&2; exit 1; }
( cd "$(dirname "$latest")" && sha256sum --check --status "$(basename "$checksum")" ) || { echo "[pitr-test] FAIL: physical backup checksum mismatch" >&2; exit 1; }
work="$(mktemp -d)"
port="${PITR_RESTORE_PORT:-55439}"
timeout="${PITR_START_TIMEOUT_SECONDS:-900}"
[[ "$port" =~ ^[1-9][0-9]{3,4}$ && "$port" -le 65535 ]] || { echo "[pitr-test] FAIL: PITR_RESTORE_PORT must be 1000-65535" >&2; exit 1; }
[[ "$timeout" =~ ^[1-9][0-9]*$ ]] || { echo "[pitr-test] FAIL: PITR_START_TIMEOUT_SECONDS must be positive" >&2; exit 1; }
started=0
cleanup() {
  if [[ -d "$work/data" ]] && su-exec postgres pg_ctl -D "$work/data" status >/dev/null 2>&1; then
    su-exec postgres pg_ctl -D "$work/data" stop -m fast >/dev/null 2>&1 || true
  fi
  rm -rf "$work"
}
trap cleanup EXIT
# RTO includes checksum verification, decrypt, extraction, WAL replay and promotion.
start_epoch="$recovery_started_epoch"
openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE -in "$latest" -out "$work/base.tar.gz"
tar -xzf "$work/base.tar.gz" -C "$work"
data="$work/data"
[[ -s "$data/backup_label" ]] || { echo "[pitr-test] FAIL: base backup label is missing" >&2; exit 1; }
backup_start="$(sed -n 's/^START TIME: //p' "$data/backup_label" | head -n1)"
backup_epoch="$(date -u -d "$backup_start" +%s)"
(( TARGET_EPOCH > backup_epoch )) || { echo "[pitr-test] FAIL: recovery target predates the physical base backup" >&2; exit 1; }
[[ "$PITR_RESTORE_COMMAND" == *"%f"* && "$PITR_RESTORE_COMMAND" == *"%p"* ]] || { echo "[pitr-test] FAIL: PITR_RESTORE_COMMAND must contain PostgreSQL %f and %p placeholders" >&2; exit 1; }
[[ "$PITR_RESTORE_COMMAND" != *"'"* ]] || { echo "[pitr-test] FAIL: PITR_RESTORE_COMMAND must not contain single quotes" >&2; exit 1; }
escaped_restore="$PITR_RESTORE_COMMAND"
{
  printf "restore_command = '%s'\n" "$escaped_restore"
  printf "recovery_target_time = '%s'\\n" "$POSTGRES_RECOVERY_TARGET"
  printf "recovery_target_action = 'promote'\n"
  printf "recovery_target_inclusive = 'true'\n"
} >> "$data/postgresql.auto.conf"
touch "$data/recovery.signal"
mkdir -p "$work/socket"
chown -R postgres:postgres "$work"
if ! su-exec postgres pg_ctl -D "$data" -o "-p $port -h 127.0.0.1 -c listen_addresses=127.0.0.1 -c unix_socket_directories=$work/socket -c archive_mode=off" -l "$work/postgres.log" start -w -t "$timeout"; then
  cat "$work/postgres.log" >&2 || true
  echo "[pitr-test] FAIL: isolated PostgreSQL could not start from the physical base backup" >&2
  exit 1
fi
started=1
for _ in $(seq 1 "$timeout"); do
  recovering="$(PGPASSWORD="$PGPASSWORD" psql -h 127.0.0.1 -p "$port" -U "$PGUSER" -d "$PGDATABASE" -Atqc 'SELECT pg_is_in_recovery()' 2>/dev/null || true)"
  [[ "$recovering" == "f" ]] && break
  sleep 1
done
[[ "$recovering" == "f" ]] || { cat "$work/postgres.log" >&2; echo "[pitr-test] FAIL: restore did not reach the target and promote" >&2; exit 1; }
replay_time="$(PGPASSWORD="$PGPASSWORD" psql -h 127.0.0.1 -p "$port" -U "$PGUSER" -d "$PGDATABASE" -Atqc 'SELECT pg_last_xact_replay_timestamp()' | tr -d '\r')"
[[ -n "$replay_time" && "$replay_time" != " " ]] || { echo "[pitr-test] FAIL: PostgreSQL did not expose a replay timestamp; RPO cannot be measured" >&2; exit 1; }
replay_epoch="$(date -u -d "$replay_time" +%s)"
# A replay timestamp later than the requested recovery target indicates that
# PostgreSQL did not honour the PITR boundary. A timestamp later than the
# declared incident boundary indicates clock skew or invalid evidence. Never
# clamp either condition to zero: both must fail closed.
(( replay_epoch <= TARGET_EPOCH )) || { echo "[pitr-test] FAIL: last replayed transaction is later than the requested PITR target" >&2; exit 1; }
(( replay_epoch <= recovery_started_epoch )) || { echo "[pitr-test] FAIL: replay timestamp is later than the declared incident boundary; check clock synchronisation" >&2; exit 1; }
# RPO is data loss at the declared incident boundary, not elapsed time after
# recovery. RTO is measured separately through promotion and data validation.
measured_rpo=$((recovery_started_epoch - replay_epoch))
(( measured_rpo <= PRODUCTION_RPO_TARGET_SECONDS )) || { echo "[pitr-test] FAIL: measured RPO ${measured_rpo}s exceeds target ${PRODUCTION_RPO_TARGET_SECONDS}s" >&2; exit 1; }
table_count="$(PGPASSWORD="$PGPASSWORD" psql -h 127.0.0.1 -p "$port" -U "$PGUSER" -d "$PGDATABASE" -Atqc "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE'")"
[[ "$table_count" =~ ^[1-9][0-9]*$ ]] || { echo "[pitr-test] FAIL: restored database has no public tables" >&2; exit 1; }
if [[ -n "${PITR_VERIFY_SQL:-}" ]]; then
  expected="${PITR_VERIFY_EXPECTED:-}"
  actual="$(PGPASSWORD="$PGPASSWORD" psql -h 127.0.0.1 -p "$port" -U "$PGUSER" -d "$PGDATABASE" -Atqc "$PITR_VERIFY_SQL")"
  [[ "$actual" == "$expected" ]] || { echo "[pitr-test] FAIL: recovered data assertion expected '$expected' but got '$actual'" >&2; exit 1; }
fi
# RTO ends only after the isolated instance is promoted and all recovery/data
# assertions pass, so the reported duration includes validation.
end_epoch="$(date -u +%s)"
measured_rto=$((end_epoch - start_epoch))
(( measured_rto <= PRODUCTION_RTO_TARGET_SECONDS )) || { echo "[pitr-test] FAIL: measured RTO ${measured_rto}s exceeds target ${PRODUCTION_RTO_TARGET_SECONDS}s" >&2; exit 1; }
report="${PITR_REPORT_FILE:-./pitr-recovery-report.json}"
mkdir -p "$(dirname "$report")"
jq -n --arg started "$recovery_started_utc" --argjson incidentEpoch "$recovery_started_epoch" --arg completed "$(date -u +%Y-%m-%dT%H:%M:%SZ)" --arg target "$PITR_TARGET_TIME_UTC" --argjson targetEpoch "$TARGET_EPOCH" --arg replay "$replay_time" \
  --arg backup "$(basename "$latest")" --argjson rpo "$measured_rpo" --argjson rto "$measured_rto" --argjson tables "$table_count" '{
    recoveryStartedAtUtc:$started,incidentBoundaryEpoch:$incidentEpoch,drillCompletedAtUtc:$completed,targetTimeUtc:$target,targetEpoch:$targetEpoch,lastReplayTimestampUtc:$replay,
    physicalBaseBackup:$backup,measuredRpoSeconds:$rpo,measuredRtoSeconds:$rto,restoredTableCount:$tables
  }' > "$report"
echo "[pitr-test] PASS: isolated physical restore reached PITR target; measured RPO=${measured_rpo}s, RTO=${measured_rto}s; report=$report"
