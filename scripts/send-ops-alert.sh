#!/usr/bin/env bash
set -euo pipefail
message="${1:-}"
[[ -n "$message" ]] || { echo "[ops-alert] FAIL: alert message is required" >&2; exit 2; }
url="${OPS_ALERT_WEBHOOK_URL:-}"
[[ "$url" == https://* ]] || { echo "[ops-alert] FAIL: OPS_ALERT_WEBHOOK_URL must be configured as HTTPS" >&2; exit 1; }
command -v curl >/dev/null 2>&1 || { echo "[ops-alert] FAIL: curl is unavailable" >&2; exit 1; }
command -v jq >/dev/null 2>&1 || { echo "[ops-alert] FAIL: jq is unavailable" >&2; exit 1; }
payload="$(jq -n --arg service "ApexERP-backup" --arg severity "critical" --arg message "$message" --arg occurredAtUtc "$(date -u +%Y-%m-%dT%H:%M:%SZ)" '{service:$service,severity:$severity,message:$message,occurredAtUtc:$occurredAtUtc}')"
args=(--fail --silent --show-error --max-time "${OPS_ALERT_WEBHOOK_TIMEOUT_SECONDS:-10}" -H "Content-Type: application/json")
if [[ -n "${OPS_ALERT_WEBHOOK_TOKEN:-}" ]]; then args+=(-H "Authorization: Bearer ${OPS_ALERT_WEBHOOK_TOKEN}"); fi
if ! curl "${args[@]}" --data-binary "$payload" "$url" >/dev/null 2>&1; then
  echo "[ops-alert] FAIL: webhook delivery failed (endpoint and credentials redacted)" >&2
  exit 1
fi
echo "[ops-alert] delivered: $message"
