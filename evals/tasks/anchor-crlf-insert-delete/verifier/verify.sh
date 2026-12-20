#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"crlf-no-trailing","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

[ -f "$ws/notes.txt" ] || { fail "crlf-no-trailing" "objective"; echo "missing notes.txt"; exit 0; }
if printf 'alpha\r\ngamma\r\ndelta' | cmp -s - "$ws/notes.txt"; then
  pass
else
  fail "crlf-no-trailing" "objective"
  echo "content mismatch:"
  od -An -tx1 -c "$ws/notes.txt"
fi
exit 0
