#!/usr/bin/env bash
# Report-only TUI time-to-first-frame (TTFF) measurement on a real PTY.
#
# Usage:
#   tools/measure-tui-ttff.sh <binary-or-dll> <label> [runs]
#
# Each run starts a fresh isolated HARBOR_HOME and spawns the interactive
# CellForge CLI through script(1) in a PTY. The timer starts immediately before
# the spawn and stops when the first byte of the first frame reaches the
# master side. N defaults to 7 (odd so the median is a measured run).
#
# This is a measurement, never a gate (#998, #410): absolute wall-clock
# thresholds on shared runners are not regression checks. No pass/fail
# decision is made on the numbers. Needs: bash, script, setsid, timeout,
# mkfifo, dd, awk, sort, date.
set -euo pipefail
export LC_ALL=C

usage() {
  cat <<'EOF'
Usage: tools/measure-tui-ttff.sh <binary-or-dll> <label> [runs]

  binary-or-dll  Harbor.App.Cli apphost/AOT executable, or a .dll for dotnet exec
  label          row label (for example jit or aot)
  runs           iterations, default 7 (odd; median is a measured run)

Prints provenance, raw per-run milliseconds and median/min/max/spread to stdout.
Report-only: no threshold and no non-zero exit for slow numbers.
EOF
}

if [ "${1:-}" = "--help" ] || [ "${1:-}" = "-h" ]; then
  usage
  exit 0
fi
if [ "$#" -lt 2 ]; then
  usage >&2
  exit 2
fi

bin="$1"
label="$2"
runs="${3:-7}"
case "$runs" in
  ''|*[!0-9]*) echo "measure-tui-ttff: runs must be a positive integer: $runs" >&2; exit 2 ;;
esac
if [ "$runs" -lt 1 ]; then
  echo "measure-tui-ttff: runs must be >= 1" >&2
  exit 2
fi

if [[ "$bin" == *.dll ]]; then
  if [ ! -f "$bin" ]; then
    echo "measure-tui-ttff: dll not found: $bin" >&2
    exit 1
  fi
  cmd=(dotnet exec "$bin")
else
  if [ ! -x "$bin" ]; then
    echo "measure-tui-ttff: binary is not executable: $bin" >&2
    exit 1
  fi
  cmd=("$bin")
fi

for tool in script setsid timeout mkfifo dd awk sort date; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "measure-tui-ttff: required command not found: $tool" >&2
    exit 1
  fi
done

bin_abs="$(cd "$(dirname "$bin")" && pwd -P)/$(basename "$bin")"
if [[ "$bin" == *.dll ]]; then
  cmd=(dotnet exec "$bin_abs")
else
  cmd=("$bin_abs")
fi
printf -v command_line '%q ' "${cmd[@]}"
command_line="${command_line% }"

work_root="$(mktemp -d "${TMPDIR:-/tmp}/harbor-tui-ttff-XXXXXX")"
leader=""
cleanup() {
  if [ -n "${leader:-}" ]; then
    kill -TERM -- "-$leader" 2>/dev/null || true
    wait "$leader" 2>/dev/null || true
    leader=""
  fi
  rm -rf "$work_root"
}
trap cleanup EXIT INT TERM

write_home() {
  local home="$1"
  mkdir -p "$home/.harbor/providers" "$home/user-home/.config" "$home/user-home/.cache" "$home/user-home/.local/share" "$home/tmp"
  cat > "$home/.harbor/providers/mock.json" <<'JSON'
{
  "id": "mock",
  "displayName": "Mock LLM (TTFF)",
  "description": "Offline provider fixture for TUI launch measurement.",
  "baseUrl": "http://127.0.0.1:9",
  "apiType": "openai-compatible",
  "authType": "bearer",
  "authEnvVar": "MOCK_API_KEY",
  "models": [
    { "id": "test-model", "providerId": "mock", "displayName": "Mock Test Model", "contextWindow": 128000, "maxOutputTokens": 4096, "supportsReasoning": false, "supportsVision": false, "supportsToolUse": true, "pricing": { "inputPerMillion": 0, "outputPerMillion": 0 }, "promptTemplate": "openai" }
  ]
}
JSON
  cat > "$home/.harbor/config.json" <<'JSON'
{
  "provider": "mock",
  "model": "mock/test-model",
  "agent": "code",
  "onboarded": true
}
JSON
}

measure_run() {
  local index="$1"
  local run_dir="$work_root/run-$index"
  local home="$run_dir/home"
  local fifo="$run_dir/first.fifo"
  mkdir -p "$run_dir"
  write_home "$home"
  mkfifo "$fifo"

  # Hold both ends so the writer never blocks on open before the timer starts.
  exec 7<>"$fifo"
  local start_ns end_ns
  start_ns="$(date +%s%N)"
  setsid env \
    HOME="$home/user-home" \
    USERPROFILE="$home/user-home" \
    XDG_CONFIG_HOME="$home/user-home/.config" \
    XDG_CACHE_HOME="$home/user-home/.cache" \
    XDG_DATA_HOME="$home/user-home/.local/share" \
    TMPDIR="$home/tmp" \
    HARBOR_HOME="$home/.harbor" \
    HARBOR_MODEL="mock/test-model" \
    MOCK_API_KEY="ttff-offline-key" \
    HARBOR_SKIP_ONBOARDING=1 \
    HARBOR_TUI=cellforge \
    HARBOR_MASCOT=off \
    HARBOR_NO_AUTOTITLE=1 \
    HARBOR_LOGLEVEL=Warning \
    TERM=xterm-256color \
    LANG=C.UTF-8 \
    LC_ALL=C.UTF-8 \
    timeout --kill-after=1 15 script -qefc "exec $command_line" /dev/null \
    >"$fifo" 2>"$run_dir/stderr.log" &
  leader=$!

  if ! dd if="$fifo" bs=1 count=1 of="$run_dir/first.bin" 2>/dev/null; then
    echo "measure-tui-ttff: run $index did not produce a first frame byte" >&2
    tail -n 20 "$run_dir/stderr.log" >&2 || true
    exec 7>&-
    return 1
  fi

  end_ns="$(date +%s%N)"
  exec 7>&-
  kill -TERM -- "-$leader" 2>/dev/null || true
  wait "$leader" 2>/dev/null || true
  leader=""

  if [ ! -s "$run_dir/first.bin" ]; then
    echo "measure-tui-ttff: run $index produced an empty first byte" >&2
    return 1
  fi

  awk -v start="$start_ns" -v end="$end_ns" 'BEGIN { printf "%.3f", (end - start) / 1000000 }'
}

echo "# Harbor TUI time-to-first-frame (report-only)"
echo
echo "- label: \`$label\`"
echo "- binary: \`$bin_abs\`"
echo "- date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
echo "- commit: \`$(git rev-parse HEAD 2>/dev/null || echo unknown)\`"
echo "- cpu: $(awk -F: '/model name/ { gsub(/^ +/, "", $2); print $2; exit }' /proc/cpuinfo 2>/dev/null || echo unknown) ($(nproc 2>/dev/null || echo '?') vCPU, $(uname -m))"
echo "- os: $(uname -srm) / $(awk -F= '/PRETTY_NAME/ { gsub(/"/, "", $2); print $2; exit }' /etc/os-release 2>/dev/null || echo unknown)"
echo "- method: spawn -> first byte of the first frame through a real PTY (\`script -qefc\`), fresh isolated home per run, N=$runs"
echo
echo "| Run | TTFF ms |"
echo "|---:|---:|"

samples=()
for ((i = 1; i <= runs; i++)); do
  ms="$(measure_run "$i")"
  samples+=("$ms")
  printf '| %d | %s |\n' "$i" "$ms"
done

median="$(printf '%s\n' "${samples[@]}" | sort -n | awk '{ a[NR] = $1 } END { if (NR % 2 == 1) print a[(NR + 1) / 2]; else printf "%.3f", (a[NR / 2] + a[NR / 2 + 1]) / 2 }')"
min="$(printf '%s\n' "${samples[@]}" | sort -n | head -n 1)"
max="$(printf '%s\n' "${samples[@]}" | sort -n | tail -n 1)"
spread="$(awk -v min="$min" -v max="$max" 'BEGIN { if (min > 0) printf "%.2f", max / min; else print "n/a" }')"

echo
echo "| Statistic | TTFF ms |"
echo "|---|---:|"
echo "| Median | $median |"
echo "| Min | $min |"
echo "| Max | $max |"
echo "| Spread | ${spread}x |"
