#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/scripts" "$tmp/bin"
cat > "$tmp/scripts/wal-archive-health.sh" <<'MOCK'
#!/usr/bin/env bash
printf '%s\\n' "wal-archive-health.sh" >> "$BACKUP_LOOP_LOG"
MOCK
cat > "$tmp/scripts/backup.sh" <<'MOCK'
#!/usr/bin/env bash
count="$(grep -c '^backup.sh$' "$BACKUP_LOOP_LOG" 2>/dev/null || true)"
printf '%s\\n' "backup.sh" >> "$BACKUP_LOOP_LOG"
# First logical backup fails; the scheduler must not mark the day complete.
(( count > 0 ))
MOCK
cat > "$tmp/scripts/physical-backup.sh" <<'MOCK'
#!/usr/bin/env bash
printf '%s\\n' "physical-backup.sh" >> "$BACKUP_LOOP_LOG"
MOCK
cat > "$tmp/bin/sleep" <<'MOCK'
#!/usr/bin/env bash
exit 0
MOCK
chmod +x "$tmp/scripts/"*.sh "$tmp/bin/sleep"
export PATH="$tmp/bin:$PATH" BACKUP_SCRIPT_DIR="$tmp/scripts" BACKUP_LOOP_LOG="$tmp/calls"
export WAL_MONITOR_INTERVAL_SECONDS=1 BACKUP_LOOP_MAX_ITERATIONS=2 BACKUP_LAST_RUN_FILE="$tmp/last-run-day"
export BACKUP_AT="$(date -u -d '-1 minute' +%H:%M)"
bash "$ROOT/scripts/backup-loop.sh" >/dev/null
[[ "$(grep -c '^wal-archive-health.sh$' "$tmp/calls")" -eq 2 ]]
# First logical attempt failed, so both backups are retried in the second loop.
[[ "$(grep -c '^backup.sh$' "$tmp/calls")" -eq 2 ]]
[[ "$(grep -c '^physical-backup.sh$' "$tmp/calls")" -eq 2 ]]
# A restarted loop honours the completion marker and does not repeat today's backups.
BACKUP_LOOP_MAX_ITERATIONS=1 bash "$ROOT/scripts/backup-loop.sh" >/dev/null
[[ "$(grep -c '^wal-archive-health.sh$' "$tmp/calls")" -eq 3 ]]
[[ "$(grep -c '^backup.sh$' "$tmp/calls")" -eq 2 ]]
[[ "$(grep -c '^physical-backup.sh$' "$tmp/calls")" -eq 2 ]]
[[ "$(cat "$tmp/last-run-day")" = "$(date -u +%F)" ]]
echo "PASS: failed backup attempts are retried; successful logical/physical backups run once per UTC day across restarts."
