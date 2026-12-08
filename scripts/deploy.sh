#!/usr/bin/env bash
# Deploys a tagged image set to a host over SSH, waits for readiness, and rolls back automatically if the new version does not come up.
# Used by .github/workflows/deploy.yml; can also be run by hand.
#
# Environment: DEPLOY_HOST, DEPLOY_USER, DEPLOY_PATH (folder on the host holding docker-compose.yml, docker-compose.prod.yml and .env),
#              IMAGE_TAG (the version to deploy), SSH_KEY_FILE (private key), HEALTH_URL (e.g. https://erp.example.com/backend/health/ready)
set -euo pipefail
: "${DEPLOY_HOST:?}" "${DEPLOY_USER:?}" "${DEPLOY_PATH:?}" "${IMAGE_TAG:?}" "${SSH_KEY_FILE:?}" "${HEALTH_URL:?}"
ssh_cmd=(ssh -i "$SSH_KEY_FILE" -o StrictHostKeyChecking=yes "$DEPLOY_USER@$DEPLOY_HOST")
scp_cmd=(scp -i "$SSH_KEY_FILE" -o StrictHostKeyChecking=yes)
remote="$DEPLOY_USER@$DEPLOY_HOST"
[[ "$DEPLOY_PATH" =~ ^/[A-Za-z0-9._/-]+$ && "$DEPLOY_PATH" != *"/../"* && "$DEPLOY_PATH" != */.. ]] || {
  echo "[deploy] BLOCKED: DEPLOY_PATH must be a safe absolute path without shell metacharacters or parent traversal" >&2
  exit 1
}

# Synchronize the exact release-side operational files without touching the host's secret .env.
"${ssh_cmd[@]}" "test -f '$DEPLOY_PATH/.env' && mkdir -p '$DEPLOY_PATH/scripts' '$DEPLOY_PATH/backend/database/production'" || {
  echo "[deploy] BLOCKED: remote DEPLOY_PATH or its protected .env is missing" >&2
  exit 1
}
"${scp_cmd[@]}" -r scripts/. "$remote:$DEPLOY_PATH/scripts/"
"${scp_cmd[@]}" docker-compose.yml docker-compose.prod.yml "$remote:$DEPLOY_PATH/"
"${scp_cmd[@]}" backend/database/production/pg_hba.conf "$remote:$DEPLOY_PATH/backend/database/production/pg_hba.conf"

previous="$("${ssh_cmd[@]}" "cd '$DEPLOY_PATH' && grep -E '^IMAGE_TAG=' .env | cut -d= -f2 || true")"
echo "[deploy] current: ${previous:-none}  ->  new: $IMAGE_TAG"

switch() {   # $1 = tag
  "${ssh_cmd[@]}" "cd '$DEPLOY_PATH' && (grep -q '^IMAGE_TAG=' .env && sed -i 's/^IMAGE_TAG=.*/IMAGE_TAG=$1/' .env || echo 'IMAGE_TAG=$1' >> .env) \
    && docker compose -f docker-compose.yml -f docker-compose.prod.yml --env-file .env pull \
    && docker compose -f docker-compose.yml -f docker-compose.prod.yml --env-file .env up -d --remove-orphans"
}
ready() {
  for i in $(seq 1 40); do curl -fsS --max-time 5 "$HEALTH_URL" >/dev/null 2>&1 && return 0; sleep 5; done; return 1
}

# Both logical and physical backups are mandatory before any production image change.
# A failed backup is a hard stop; do not deploy on a warning.
"${ssh_cmd[@]}" "docker exec apexerp-backup bash /scripts/backup.sh && docker exec apexerp-backup bash /scripts/physical-backup.sh" || {
  echo "[deploy] BLOCKED: pre-deployment logical or physical backup failed; production image was not changed" >&2
  exit 1
}
switch "$IMAGE_TAG"
if ready; then echo "[deploy] new version is ready"; exit 0; fi

echo "[deploy] new version did not become ready"
if [[ -n "$previous" ]]; then echo "[deploy] rolling back to $previous"; switch "$previous"; ready && echo "[deploy] rolled back OK" || echo "[deploy] ROLLBACK ALSO FAILED: intervene now"; fi
exit 1
