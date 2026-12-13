#!/usr/bin/env bash
set -euo pipefail

fail() { echo "[postgres-client] FAIL: $*" >&2; exit 1; }
command -v sudo >/dev/null 2>&1 || fail "sudo is required on the GitHub-hosted Ubuntu runner"
command -v curl >/dev/null 2>&1 || fail "curl is required"
command -v gpg >/dev/null 2>&1 || fail "gpg is required"

. /etc/os-release
codename="${VERSION_CODENAME:-}"
[[ "$codename" == "noble" ]] || fail "This workflow is pinned to Ubuntu 24.04 (noble); detected '${codename:-unknown}'"

# The hosted image may contain a Microsoft package feed that returns HTTP 403.
# Temporarily exclude only that unrelated feed while refreshing/installing PGDG.
source_backup="$(mktemp -d)"
restore_apt_sources() {
  shopt -s nullglob
  for saved in "$source_backup"/*; do
    sudo mv "$saved" "/etc/apt/sources.list.d/$(basename "$saved")"
  done
  sudo rm -rf "$source_backup"
}
trap restore_apt_sources EXIT

sudo install -d -m 0755 /etc/apt/keyrings
curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc | sudo gpg --dearmor --yes -o /etc/apt/keyrings/postgresql.gpg
echo "deb [signed-by=/etc/apt/keyrings/postgresql.gpg] https://apt.postgresql.org/pub/repos/apt ${codename}-pgdg main" | sudo tee /etc/apt/sources.list.d/pgdg.list >/dev/null

while IFS= read -r -d '' source_file; do
  if sudo grep -q 'packages\.microsoft\.com' "$source_file"; then
    sudo mv "$source_file" "$source_backup/$(basename "$source_file")"
  fi
done < <(find /etc/apt/sources.list.d -maxdepth 1 -type f \\( -name '*.list' -o -name '*.sources' \\) -print0)

sudo apt-get update
sudo apt-get install -y --no-install-recommends postgresql-client-18

client_bin="/usr/lib/postgresql/18/bin"
[[ -x "$client_bin/pg_dump" && -x "$client_bin/pg_restore" && -x "$client_bin/psql" ]] || fail "PostgreSQL 18 client binaries were not installed"
export PATH="$client_bin:$PATH"
if [[ -n "${GITHUB_PATH:-}" ]]; then
  printf '%s\\n' "$client_bin" >> "$GITHUB_PATH"
fi

for tool in psql pg_dump pg_restore; do
  version="$("$tool" --version)"
  [[ "$version" =~ PostgreSQL\\)\\ 18\\. ]] || fail "$tool must be PostgreSQL 18; got: $version"
  echo "[postgres-client] $version"
done

echo "[postgres-client] PASS: PostgreSQL 18 client tools installed."
