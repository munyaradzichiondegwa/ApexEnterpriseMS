#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/scripts" "$tmp/bin"
for name in wal-archive-health backup physical-backup; do
  cat > "$tmp/scripts/$name.sh" <<'MOCK'
#!/usr/bin/env bash
printf '%s\n' "$(basename "$0")" >> "$BACKUP_LOOP_LOG"
MOCK
done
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
[[ "$(grep -c '^backup.sh$' "$tmp/calls")" -eq 1 ]]
[[ "$(grep -c '^physical-backup.sh
echo "PASS: WAL health is checked every loop while logical and physical backups run once per UTC day."
 "$tmp/calls")" -eq 1 ]]
BACKUP_LOOP_MAX_ITERATIONS=1 bash "$ROOT/scripts/backup-loop.sh" >/dev/null
[[ "$(grep -c '^backup.sh
echo "PASS: WAL health is checked every loop while logical and physical backups run once per UTC day."
 "$tmp/calls")" -eq 1 ]]
[[ "$(cat "$tmp/last-run-day")" = "$(date -u +%F)" ]]
echo "PASS: WAL health is checked every loop while logical and physical backups run once per UTC day."
