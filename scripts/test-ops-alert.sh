#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
cat > "$tmp/curl" <<'MOCK'
#!/usr/bin/env bash
printf '%s\n' "$*" > "$OPS_ALERT_TEST_ARGS"
printf '%s\n' "$*" | grep -q 'Authorization: Bearer test-token'
printf '%s\n' "$*" | grep -q 'https://alerts.example.invalid/hook'
printf '%s\n' "$*" | grep -q 'backup test alert'
MOCK
chmod +x "$tmp/curl"
export PATH="$tmp:$PATH" OPS_ALERT_TEST_ARGS="$tmp/args" OPS_ALERT_WEBHOOK_URL="https://alerts.example.invalid/hook" OPS_ALERT_WEBHOOK_TOKEN="test-token"
bash "$ROOT/scripts/send-ops-alert.sh" "backup test alert" >/dev/null
grep -q 'backup test alert' "$tmp/args"
if OPS_ALERT_WEBHOOK_URL="http://insecure.invalid/hook" bash "$ROOT/scripts/send-ops-alert.sh" "must fail" >/dev/null 2>&1; then exit 1; fi
echo "PASS: alert payload delivery, bearer authentication and HTTPS enforcement."
