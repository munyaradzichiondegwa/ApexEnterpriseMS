#!/usr/bin/env bash
# Daily logical/physical backups plus continuous WAL archive health monitoring.
set -uo pipefail
AT="${BACKUP_AT:-01:30}"
INTERVAL="${WAL_MONITOR_INTERVAL_SECONDS:-60}"
SCRIPT_DIR="${BACKUP_SCRIPT_DIR:-/scripts}"
LAST_RUN_FILE="${BACKUP_LAST_RUN_FILE:-/backups/.last-backup-day}"
[[ "$AT" =~ ^([01][0-9]|2[0-3]):[0-5][0-9]$ ]] || { echo "[backup-loop] FAIL: BACKUP_AT must be HH:MM UTC" >&2; exit 1; }
[[ "$INTERVAL" =~ ^[1-9][0-9]*$ ]] || { echo "[backup-loop] FAIL: WAL_MONITOR_INTERVAL_SECONDS must be positive" >&2; exit 1; }
last_backup_day=""
if [[ -f "$LAST_RUN_FILE" ]]; then
  read -r last_backup_day < "$LAST_RUN_FILE" || last_backup_day=""
fi
iterations=0
while true; do
  today="$(date -u +%F)"
  if health_output="$(bash "$SCRIPT_DIR/wal-archive-health.sh" 2>&1)"; then
    echo "$health_output"
  else
    echo "[backup-loop] ALERT: WAL archive health check failed: $health_output"
    bash "$SCRIPT_DIR/send-ops-alert.sh" "WAL archive health check failed: $health_output" || true
  fi
  now="$(date -u +%s)"
  target="$(date -u -d "today $AT" +%s)"
  if (( now >= target )) && [[ "$last_backup_day" != "$today" ]]; then
    echo "[backup-loop] starting scheduled logical and physical backups for $today"
    logical_status=0
    physical_status=0
    bash "$SCRIPT_DIR/backup.sh" || logical_status=$?
    bash "$SCRIPT_DIR/physical-backup.sh" || physical_status=$?
    if (( logical_status == 0 && physical_status == 0 )); then
      marker_tmp="${LAST_RUN_FILE}.tmp.$$"
      if mkdir -p "$(dirname "$LAST_RUN_FILE")" &&
          printf '%s\\n' "$today" > "$marker_tmp" &&
          mv "$marker_tmp" "$LAST_RUN_FILE"; then
        last_backup_day="$today"
        echo "[backup-loop] PASS: logical and physical backups completed and daily marker persisted"
      else
        rm -f "$marker_tmp"
        echo "[backup-loop] ALERT: backups succeeded but daily marker could not be persisted; they may be retried" >&2
      fi
    else
      echo "[backup-loop] ALERT: daily backups incomplete (logical=$logical_status physical=$physical_status); the day is not marked complete and the next loop will retry" >&2
    fi
  fi
  iterations=$((iterations + 1))
  if [[ -n "${BACKUP_LOOP_MAX_ITERATIONS:-}" ]] && (( iterations >= BACKUP_LOOP_MAX_ITERATIONS )); then exit 0; fi
  sleep "$INTERVAL"
done
