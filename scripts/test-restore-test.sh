#!/usr/bin/env bash
# Negative tests ensure invalid restore-test inputs are rejected before database access.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SCRIPT="$ROOT/scripts/restore-test.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/bin" "$tmp/backups"
printf 'not-a-real-dump\n' > "$tmp/backups/apexerp-test.dump"
(cd "$tmp/backups" && sha256sum apexerp-test.dump > apexerp-test.dump.sha256)
cat > "$tmp/bin/psql" <<'SH'
#!/usr/bin/env bash
echo "psql must not be called for invalid restore-test inputs" >&2
exit 97
SH
chmod +x "$tmp/bin/psql"
expect_rejected() {
  local label="$1"; shift
  if env PATH="$tmp/bin:$PATH" BACKUP_DIR="$tmp/backups" "$@" bash "$SCRIPT" >"$tmp/out" 2>&1; then
    echo "FAIL: $label was accepted" >&2; cat "$tmp/out" >&2; exit 1
  fi
  if ! grep -q '\[restore-test\] FAIL:' "$tmp/out"; then
    echo "FAIL: $label reached a dependency instead of failing validation" >&2; cat "$tmp/out" >&2; exit 1
  fi
}
expect_rejected "unsafe scratch database name" SCRATCH_DB='safe"; DROP DATABASE postgres; --'
expect_rejected "negative backup age limit" MAX_BACKUP_AGE_HOURS=-1
expect_rejected "non-numeric backup age limit" MAX_BACKUP_AGE_HOURS=tomorrow
rm "$tmp/backups/apexerp-test.dump.sha256"
expect_rejected "missing checksum sidecar" MAX_BACKUP_AGE_HOURS=26
echo "PASS: unsafe database identifiers, invalid age limits and missing checksum sidecars are rejected before database access."
