#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"nested-indent","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

[ -f "$ws/nested.py" ] || { fail "nested-indent" "objective"; echo "missing nested.py"; exit 0; }
if printf 'def process(items):\n\ttotal = 0\n\tfor item in items:\n\t\tif item > 0:\n\t\t\ttotal += item\n\t\telse:\n\t\t\ttotal -= item * 2\n\treturn total\n' | cmp -s - "$ws/nested.py"; then
  pass
else
  fail "nested-indent" "objective"
  echo "content mismatch:"
  cat -A "$ws/nested.py"
fi
exit 0
