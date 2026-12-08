#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/bin" "$tmp/out"
cat > "$tmp/bin/pg_dump" <<'SH'
#!/usr/bin/env bash
out=""
while (($#)); do
  if [[ "$1" == "--file" ]]; then out="$2"; shift 2; else shift; fi
done
printf 'PGDUMP_TEST_ARCHIVE\n' > "$out"
SH
cat > "$tmp/bin/pg_restore" <<'SH'
#!/usr/bin/env bash
[[ "$1" == "--list" ]] || exit 2
grep -q 'PGDUMP_TEST_ARCHIVE' "$2"
SH
chmod +x "$tmp/bin/pg_dump" "$tmp/bin/pg_restore"
export PATH="$tmp/bin:$PATH" BACKUP_DIR="$tmp/out" BACKUP_PASSPHRASE="test-passphrase-with-adequate-length"
export DATABASE_URL="postgresql://backup:test@ep-test.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
bash "$ROOT/scripts/neon-free-backup.sh"
archive="$(find "$tmp/out" -name '*.dump.enc' -print -quit)"
[[ -n "$archive" && -s "$archive" && -s "$archive.sha256" && -s "$archive.hmac" ]]
(cd "$tmp/out" && sha256sum -c "$(basename "$archive").sha256")
expected_hmac="$(openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" "$archive" | awk '{print $2}')"
actual_hmac="$(awk '{print $2}' "$archive.hmac")"
[[ "$expected_hmac" == "$actual_hmac" ]]
cp "$archive" "$tmp/tampered.dump.enc"
printf 'tamper' >> "$tmp/tampered.dump.enc"
tampered_hmac="$(openssl dgst -sha256 -hmac "$BACKUP_PASSPHRASE" "$tmp/tampered.dump.enc" | awk '{print $2}')"
[[ "$tampered_hmac" != "$actual_hmac" ]]
openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass env:BACKUP_PASSPHRASE -in "$archive" -out "$tmp/restored.dump"
grep -q 'PGDUMP_TEST_ARCHIVE' "$tmp/restored.dump"
if DATABASE_URL="postgresql://backup:test@ep-test-pooler.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require" bash "$ROOT/scripts/neon-free-backup.sh" >/dev/null 2>&1; then
  echo "FAIL: pooled Neon endpoint was accepted" >&2; exit 1
fi
echo "PASS: direct-host enforcement, encrypted dump, checksum, keyed HMAC tamper detection and decryptability."
