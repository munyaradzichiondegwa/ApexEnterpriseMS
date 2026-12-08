#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/bin"
cat > "$tmp/bin/psql" <<'MOCK'
#!/usr/bin/env bash
cat "$WAL_ARCHIVE_FIXTURE"
MOCK
chmod +x "$tmp/bin/psql"
export PATH="$tmp/bin:$PATH" PGHOST=127.0.0.1 PGUSER=ci PGPASSWORD=ci PGDATABASE=postgres
export WAL_ARCHIVE_MAX_AGE_SECONDS=300 WAL_ARCHIVE_MAX_FAILURES=0 WAL_ARCHIVE_HEALTH_REPORT="$tmp/report.json"
healthy_time="$(date -u -d '-30 seconds' +%Y-%m-%dT%H:%M:%SZ)"
fixture() {
  jq -n --arg mode "$1" --arg command "$2" --arg last "$3" --argjson failures "$4" \
    '{archive_mode:$mode,archive_command:$command,last_archived_time:$last,last_failed_time:null,failed_count:$failures,stats_reset:"2026-01-01T00:00:00Z"}' > "$tmp/fixture.json"
  export WAL_ARCHIVE_FIXTURE="$tmp/fixture.json"
}
fixture on 'test %p %f' "$healthy_time" 0
bash "$ROOT/scripts/wal-archive-health.sh" >/dev/null
jq -e '.status=="healthy" and .lastArchiveAgeSeconds <= 300' "$tmp/report.json" >/dev/null
fixture off 'test %p %f' "$healthy_time" 0
if bash "$ROOT/scripts/wal-archive-health.sh" >/dev/null 2>&1; then echo "FAIL: archive_mode=off accepted" >&2; exit 1; fi
fixture on '' "$healthy_time" 0
if bash "$ROOT/scripts/wal-archive-health.sh" >/dev/null 2>&1; then echo "FAIL: missing archive_command accepted" >&2; exit 1; fi
fixture on 'test %p %f' "$(date -u -d '-600 seconds' +%Y-%m-%dT%H:%M:%SZ)" 0
if bash "$ROOT/scripts/wal-archive-health.sh" >/dev/null 2>&1; then echo "FAIL: stale WAL archive accepted" >&2; exit 1; fi
fixture on 'test %p %f' "$healthy_time" 1
if bash "$ROOT/scripts/wal-archive-health.sh" >/dev/null 2>&1; then echo "FAIL: failed WAL archive accepted" >&2; exit 1; fi
fixture on 'test %p %f' "$(date -u -d '+60 seconds' +%Y-%m-%dT%H:%M:%SZ)" 0
if bash "$ROOT/scripts/wal-archive-health.sh" >/dev/null 2>&1; then echo "FAIL: future archive timestamp accepted" >&2; exit 1; fi
echo "PASS: WAL archiver health rejects disabled archiving, missing command, stale archive, failures and clock skew."
