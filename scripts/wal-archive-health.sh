#!/usr/bin/env bash
# Fail-closed PostgreSQL WAL archiver health probe for production monitoring.
set -euo pipefail
fail() { echo "[wal-monitor] FAIL: $*" >&2; exit 1; }
for tool in psql jq date; do command -v "$tool" >/dev/null 2>&1 || fail "missing required utility: $tool"; done
: "\${PGHOST:?PGHOST is required}" "\${PGUSER:?PGUSER is required}" "\${PGPASSWORD:?PGPASSWORD is required}"
max_age="\${WAL_ARCHIVE_MAX_AGE_SECONDS:-300}"
max_failures="\${WAL_ARCHIVE_MAX_FAILURES:-0}"
[[ "$max_age" =~ ^[1-9][0-9]*$ ]] || fail "WAL_ARCHIVE_MAX_AGE_SECONDS must be a positive integer"
[[ "$max_failures" =~ ^(0|[1-9][0-9]*)$ ]] || fail "WAL_ARCHIVE_MAX_FAILURES must be a non-negative integer"
query="SELECT json_build_object(
  'archive_mode', current_setting('archive_mode'),
  'archive_command', current_setting('archive_command'),
  'last_archived_time', to_char(last_archived_time AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'),
  'last_failed_time', to_char(last_failed_time AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"'),
  'failed_count', failed_count,
  'stats_reset', to_char(stats_reset AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"')
)::text FROM pg_stat_archiver"
status="$(psql -X -A -t -v ON_ERROR_STOP=1 -h "$PGHOST" -p "\${PGPORT:-5432}" -U "$PGUSER" -d "\${PGDATABASE:-postgres}" -c "$query" | tr -d '\r')"
jq -e 'type == "object" and (.failed_count|type=="number")' <<<"$status" >/dev/null || fail "pg_stat_archiver returned invalid status"
mode="$(jq -r '.archive_mode' <<<"$status")"
command_value="$(jq -r '.archive_command' <<<"$status")"
last_archived="$(jq -r '.last_archived_time // empty' <<<"$status")"
failed_count="$(jq -r '.failed_count' <<<"$status")"
[[ "$mode" == "on" ]] || fail "archive_mode is '$mode', expected 'on'"
[[ -n "$command_value" && "$command_value" != "(disabled)" ]] || fail "archive_command is not configured"
[[ "$failed_count" =~ ^(0|[1-9][0-9]*)$ ]] || fail "pg_stat_archiver failed_count is invalid"
(( failed_count <= max_failures )) || fail "WAL archive failure count $failed_count exceeds allowed $max_failures"
[[ -n "$last_archived" && "$last_archived" != "null" ]] || fail "no successful WAL archive timestamp is recorded"
last_epoch="$(date -u -d "$last_archived" +%s 2>/dev/null)" || fail "last_archived_time is invalid"
now_epoch="$(date -u +%s)"
age=$((now_epoch - last_epoch))
(( age >= 0 )) || fail "last_archived_time is in the future; check host clock synchronisation"
(( age <= max_age )) || fail "last successful WAL archive is stale ($age seconds; maximum $max_age)"
report="\${WAL_ARCHIVE_HEALTH_REPORT:-}"
if [[ -n "$report" ]]; then
  mkdir -p "$(dirname "$report")"
  jq -n --arg checkedAtUtc "$(date -u +%Y-%m-%dT%H:%M:%SZ)" --argjson age "$age" --argjson maxAge "$max_age" --argjson maxFailures "$max_failures" --argjson source "$status" '{status:"healthy",checkedAtUtc:$checkedAtUtc,lastArchiveAgeSeconds:$age,maxArchiveAgeSeconds:$maxAge,maxFailures:$maxFailures,postgres:$source}' > "$report"
fi
echo "[wal-monitor] PASS: archive_mode=on; last WAL archive age=$age seconds; failed_count=$failed_count"
