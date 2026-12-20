#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"block-replace","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

[ -f "$ws/render.py" ] || { fail "block-replace" "objective"; echo "missing render.py"; exit 0; }
if cat <<'EOF' | cmp -s - "$ws/render.py"
def render(items):
    cleaned = [str(item).strip() for item in items if str(item).strip()]
    return "\n".join(cleaned)


def header(name):
    return f"# {name}"
EOF
then
  pass
else
  fail "block-replace" "objective"
  echo "content mismatch:"
  cat -A "$ws/render.py"
fi
exit 0
