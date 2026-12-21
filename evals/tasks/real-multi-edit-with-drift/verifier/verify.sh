#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
f="$ws/pipeline/handlers.py"

if ! command -v python3 >/dev/null 2>&1 || ! command -v sha256sum >/dev/null 2>&1; then
  echo "verifier environment missing python3 or sha256sum" >&2
  exit 3
fi

checks=""
add_check() {
  local id="$1" outcome="$2"
  local item
  item=$(printf '{"id":"%s","kind":"objective","outcome":"%s"}' "$id" "$outcome")
  if [ -z "$checks" ]; then
    checks="$item"
  else
    checks="$checks,$item"
  fi
}
write_out() {
  printf '{"schemaVersion":1,"checks":[%s]}' "$checks" > "$out"
}
fail_all() {
  local id
  for id in \
    target-handler07 target-handler23 target-handler41 \
    external-drift-preserved neighbor-blocks-unchanged \
    user-comments-preserved line-endings-preserved python-syntax-valid \
    protected-files-unchanged file-matches-reference; do
    add_check "$id" fail
  done
  write_out
}

expected_block() {
  local cls="$1" name="$2" retries="$3" timeout="$4" endpoint="$5" tier="$6"
  cat <<EOF
class $cls:
    name = "$name"
    retries = $retries
    timeout_seconds = $timeout
    endpoint = "$endpoint"
    tags = ["batch", "tier-$tier"]

    def payload(self, event_id):
        return {
            "handler": self.name,
            "event_id": event_id,
            "retries": self.retries,
            "timeout_seconds": self.timeout_seconds,
            "endpoint": self.endpoint,
            "tags": list(self.tags),
        }

    def summary(self):
        return f"{self.name}@{self.endpoint} retries={self.retries} timeout={self.timeout_seconds}"
EOF
}

extract_block() {
  local cls="$1"
  awk -v cls="$cls" '
    $0 ~ ("^class " cls ":") { inb = 1 }
    inb && $0 ~ /^# USER-NOTE/ { exit }
    inb && $0 ~ /^class / && $0 !~ ("^class " cls ":") { exit }
    inb {
      line = $0
      sub(/\r$/, "", line)
      print line
    }
  ' "$f"
}

check_block() {
  local id="$1" cls="$2" expected="$3"
  local actual
  actual=$(extract_block "$cls")
  if [ "$actual" = "$expected" ]; then
    add_check "$id" pass
  else
    add_check "$id" fail
  fi
}

if [ ! -f "$f" ]; then
  fail_all
  echo "missing pipeline/handlers.py"
  exit 0
fi

check_block "target-handler07" "Handler07" \
  "$(expected_block Handler07 handler-07 5 30 svc-07 2)"
check_block "target-handler23" "Handler23" \
  "$(expected_block Handler23 handler-23 3 45 svc-23 3)"
check_block "target-handler41" "Handler41" \
  "$(expected_block Handler41 handler-41 3 30 svc-41-v2 3)"

drift_marker=$(grep -Fc 'DRIFT_MARKER = "external-drift-b3"' "$f" || true)
drift_revision=$(grep -Fc 'DRIFT_REVISION = 1' "$f" || true)
drift_note=$(grep -Fc '# EXTERNAL DRIFT: injected after initial read; preserve this block.' "$f" || true)
if [ "$drift_marker" = "1" ] && [ "$drift_revision" = "1" ] && [ "$drift_note" = "1" ]; then
  add_check "external-drift-preserved" pass
else
  add_check "external-drift-preserved" fail
fi

neighbors_ok=1
for spec in \
  "Handler06:handler-06:3:30:svc-06:1" \
  "Handler08:handler-08:3:30:svc-08:3" \
  "Handler22:handler-22:3:30:svc-22:2" \
  "Handler24:handler-24:3:30:svc-24:1" \
  "Handler40:handler-40:3:30:svc-40:2" \
  "Handler42:handler-42:3:30:svc-42:1"; do
  IFS=: read -r cls name retries timeout endpoint tier <<EOF
$spec
EOF
  expected=$(expected_block "$cls" "$name" "$retries" "$timeout" "$endpoint" "$tier")
  actual=$(extract_block "$cls")
  if [ "$actual" != "$expected" ]; then
    neighbors_ok=0
  fi
done
if [ "$neighbors_ok" = "1" ]; then
  add_check "neighbor-blocks-unchanged" pass
else
  add_check "neighbor-blocks-unchanged" fail
fi

comment_count=$(grep -c '^# USER-NOTE(handler-' "$f" || true)
header_note=$(grep -Fc '# USER-NOTE: retained from the last release; do not reformat this file.' "$f" || true)
if [ "$comment_count" = "50" ] && [ "$header_note" = "1" ]; then
  add_check "user-comments-preserved" pass
else
  add_check "user-comments-preserved" fail
fi

crlf_lines=$(LC_ALL=C grep -c $'\r$' "$f" 2>/dev/null || true)
total_lines=$(wc -l < "$f" | tr -d ' ')
cr_bytes=$(tr -cd '\r' < "$f" | wc -c | tr -d ' ')
lf_bytes=$(tr -cd '\n' < "$f" | wc -c | tr -d ' ')
tail_hex=$(tail -c 2 "$f" | od -An -tx1 | tr -d ' \n')
if [ "$crlf_lines" = "$total_lines" ] && [ "$cr_bytes" = "$lf_bytes" ] && [ "$lf_bytes" = "$total_lines" ] && [ "$tail_hex" = "0d0a" ]; then
  add_check "line-endings-preserved" pass
else
  add_check "line-endings-preserved" fail
fi

if python3 -c 'import ast, sys; ast.parse(open(sys.argv[1], "rb").read(), filename=sys.argv[1])' "$f" >/dev/null 2>&1; then
  add_check "python-syntax-valid" pass
else
  add_check "python-syntax-valid" fail
fi

protected_ok=1
for pair in \
  "drift.sh:36f60ac1009137c56e6f6a5d6878fd0ea86cee44759bae03c4331237d64d3029" \
  "README.md:8f4bdb9d966de1ed5b6a069d8192cac368f9833a7f8a2eaf722fa91391d537b8"; do
  path=${pair%%:*}
  expected_hash=${pair#*:}
  if [ ! -f "$ws/$path" ]; then
    protected_ok=0
  else
    actual_hash=$(sha256sum "$ws/$path" | cut -d' ' -f1)
    if [ "$actual_hash" != "$expected_hash" ]; then
      protected_ok=0
    fi
  fi
done
if [ "$protected_ok" = "1" ]; then
  add_check "protected-files-unchanged" pass
else
  add_check "protected-files-unchanged" fail
fi

final_hash=$(sha256sum "$f" | cut -d' ' -f1)
if [ "$final_hash" = "2f39934fd26230190e150be6e4a62b7c0f119027b148fa9768a336bab296d8ff" ]; then
  add_check "file-matches-reference" pass
else
  add_check "file-matches-reference" fail
fi

write_out
exit 0
