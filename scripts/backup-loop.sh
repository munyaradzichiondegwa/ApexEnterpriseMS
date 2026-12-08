#!/usr/bin/env bash
# Daily logical/physical backups plus continuous WAL archive health monitoring.
# Used by the production backup service; monitor failures are surfaced in container logs.
set -uo pipefail
AT="${BACKUP_AT:-01:30}"
INTERVAL="${WAL_MONITOR_INTERVAL_SECONDS:-60}"
SCRIPT_DIR="${BACKUP_SCRIPT_DIR:-/scripts}"
[[ "$AT" =~ ^([01][0-9]|2[0-3]):[0-5][0-9]$ ]] || { echo "[backup-loop] FAIL: BACKUP_AT must be HH:MM UTC" >&2; exit 1; }
[[ "$INTERVAL" =~ ^[1-9][0-9]*$ ]] || { echo "[backup-loop] FAIL: WAL_MONITOR_INTERVAL_SECONDS must be positive" >&2; exit 1; }
last_backup_day=""
iterations=0
while true; do
  today="$(date -u +%F)"
  # Run the health probe independently of the once-daily backup schedule.
  bash "$SCRIPT_DIR/wal-archive-health.sh" || echo "[backup-loop] ALERT: WAL archive health check failed"
  now="$(date -u +%s)"
  target="$(date -u -d "today $AT" +%s)"
  if (( now >= target )) && [[ "$last_backup_day" != "$today" ]]; then
    last_backup_day="$today"
    echo "[backup-loop] starting scheduled logical and physical backups for $today"
    bash "$SCRIPT_DIR/backup.sh" || echo "[backup-loop] ALERT: LOGICAL BACKUP FAILED"
    bash "$SCRIPT_DIR/physical-backup.sh" || echo "[backup-loop] ALERT: PHYSICAL BASE BACKUP FAILED"
  fi
  iterations=$((iterations + 1))
  if [[ -n "${BACKUP_LOOP_MAX_ITERATIONS:-}" ]] && (( iterations >= BACKUP_LOOP_MAX_ITERATIONS )); then exit 0; fi
  sleep "$INTERVAL"
done
