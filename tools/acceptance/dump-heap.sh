#!/usr/bin/env bash
# Collect a full CoreCLR dump of `serve` after an attach, then run dumpheap -stat.
#
# Usage:
#   tools/acceptance/dump-heap.sh <binary> <session.jsonl> <session-id> <out-dir> [dotnet-dump]
#
# The session file is copied into an isolated HARBOR_HOME under <out-dir>/work.
# All state, logs, the dump, and dumpheap-stat.txt stay under <out-dir>; no
# system temporary directory is used as a default.
set -euo pipefail
export LC_ALL=C

usage() {
  cat <<'EOF'
Usage: tools/acceptance/dump-heap.sh <binary> <session.jsonl> <session-id> <out-dir> [dotnet-dump]

  binary        CoreCLR Harbor.App.Cli executable (dev-diagnostics build)
  session.jsonl fixture session file copied into the isolated HARBOR_HOME
  session-id    session id to pass to `attach --session`
  out-dir       output directory for after.dmp, logs, and dumpheap-stat.txt
  dotnet-dump   optional dotnet-dump path; defaults to PATH or ~/.dotnet/tools

Exit codes: 0 success, 1 setup/serve/collect failure, 2 attach not found.
EOF
}

if [ "${1:-}" = "--help" ] || [ "${1:-}" = "-h" ]; then
  usage
  exit 0
fi
if [ "$#" -lt 4 ]; then
  usage >&2
  exit 2
fi

bin="$1"
session_file="$2"
sid="$3"
outdir="$4"
dotnet_dump="${5:-}"

if [ ! -x "$bin" ]; then
  echo "dump-heap: binary is not executable: $bin" >&2
  exit 1
fi
if [ ! -f "$session_file" ]; then
  echo "dump-heap: fixture session file not found: $session_file" >&2
  exit 1
fi
if [ -z "$sid" ]; then
  echo "dump-heap: session id is required" >&2
  exit 2
fi

if [ -z "$dotnet_dump" ]; then
  if command -v dotnet-dump >/dev/null 2>&1; then
    dotnet_dump="$(command -v dotnet-dump)"
  elif [ -x "${HOME:-}/.dotnet/tools/dotnet-dump" ]; then
    dotnet_dump="${HOME}/.dotnet/tools/dotnet-dump"
  else
    echo "dump-heap: dotnet-dump not found; pass its path as the fifth argument" >&2
    exit 1
  fi
fi
if [ ! -x "$dotnet_dump" ]; then
  echo "dump-heap: dotnet-dump is not executable: $dotnet_dump" >&2
  exit 1
fi
for tool in script timeout ps awk cp; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "dump-heap: required command not found: $tool" >&2
    exit 1
  fi
done

abs_dir() {
  mkdir -p "$1"
  (cd "$1" && pwd -P)
}

abs_file() {
  local parent
  parent="$(cd "$(dirname "$1")" && pwd -P)"
  printf '%s/%s\n' "$parent" "$(basename "$1")"
}

bin="$(abs_file "$bin")"
session_file="$(abs_file "$session_file")"
outdir="$(abs_dir "$outdir")"
dotnet_dump="$(abs_file "$dotnet_dump")"

work="$outdir/work"
rm -rf "$work"
home="$work/home"
user_home="$work/user-home"
tmpdir="$work/tmp"
mkdir -p "$home/sessions" "$tmpdir" "$user_home/.config" "$user_home/.cache" "$user_home/.local/share"

cp "$session_file" "$home/sessions/$(basename "$session_file")"
rm -f "$outdir/after.dmp" "$outdir/dumpheap-stat.txt" "$outdir/serve.log" \
  "$outdir/attach.log" "$outdir/attach.typescript" "$outdir/collect.log"

sock="$work/ipc-$$"
rm -f "${sock}.sock"

spid=""
apid=""
wrapper=""

cleanup_current() {
  local child p line
  if [ -n "${apid:-}" ]; then
    kill -TERM "$apid" 2>/dev/null || true
  fi
  if [ -n "${wrapper:-}" ]; then
    for child in $(ps -eo pid=,ppid= | awk -v p="$wrapper" '$2 == p { print $1 }'); do
      kill -TERM "$child" 2>/dev/null || true
    done
    kill -TERM "$wrapper" 2>/dev/null || true
    wait "$wrapper" 2>/dev/null || true
  fi
  for p in $(ps -eo pid=,args= | awk -v bin="$bin" -v sid="$sid" '
    {
      pid = $1
      line = $0
      sub(/^[[:space:]]*[0-9]+[[:space:]]+/, "", line)
      if (index(line, bin " attach --session ") == 1 && index(line, sid) > 0) { print pid }
    }
  '); do
    kill -TERM "$p" 2>/dev/null || true
  done
  if [ -n "${spid:-}" ]; then
    kill -TERM "$spid" 2>/dev/null || true
    wait "$spid" 2>/dev/null || true
  fi
  apid=""
  wrapper=""
  spid=""
}
trap cleanup_current EXIT INT TERM

env HOME="$user_home" \
  XDG_CONFIG_HOME="$user_home/.config" \
  XDG_CACHE_HOME="$user_home/.cache" \
  XDG_DATA_HOME="$user_home/.local/share" \
  TMPDIR="$tmpdir" \
  HARBOR_HOME="$home" \
  HARBOR_IPC_PIPE="$sock" \
  HARBOR_SKIP_ONBOARDING=1 \
  HARBOR_TUI=plain \
  "$bin" serve >"$outdir/serve.log" 2>&1 &
spid=$!

deadline=$((SECONDS + 15))
while [ ! -S "${sock}.sock" ]; do
  if ! kill -0 "$spid" 2>/dev/null; then
    echo "dump-heap: serve died before creating ${sock}.sock" >&2
    tail -n 20 "$outdir/serve.log" >&2 || true
    exit 1
  fi
  if [ "$SECONDS" -ge "$deadline" ]; then
    echo "dump-heap: serve did not create ${sock}.sock within 15s" >&2
    tail -n 20 "$outdir/serve.log" >&2 || true
    exit 1
  fi
  sleep 0.2
done

q() { printf '%q' "$1"; }
attach_cmd="env HOME=$(q "$user_home") TMPDIR=$(q "$tmpdir")"
attach_cmd+=" XDG_CONFIG_HOME=$(q "$user_home/.config")"
attach_cmd+=" XDG_CACHE_HOME=$(q "$user_home/.cache")"
attach_cmd+=" XDG_DATA_HOME=$(q "$user_home/.local/share")"
attach_cmd+=" HARBOR_HOME=$(q "$home") HARBOR_IPC_PIPE=$(q "$sock")"
attach_cmd+=" HARBOR_SKIP_ONBOARDING=1 HARBOR_TUI=cellforge"
attach_cmd+=" $(q "$bin") attach --session $(q "$sid")"

( sleep 5 | TERM=xterm-256color timeout --kill-after=1 5 \
  script -qefc "$attach_cmd" "$outdir/attach.typescript" >"$outdir/attach.log" 2>&1 ) &
wrapper=$!
sleep 4

apid=""
for _ in 1 2 3 4 5; do
  apid="$(ps -eo pid=,args= | awk -v bin="$bin" -v sid="$sid" '
    {
      pid = $1
      line = $0
      sub(/^[[:space:]]*[0-9]+[[:space:]]+/, "", line)
      if (index(line, bin " attach --session ") == 1 && index(line, sid) > 0) { print pid; exit }
    }
  ')"
  if [ -n "$apid" ]; then
    break
  fi
  sleep 0.2
done

echo "serve pid=$spid attach pid=${apid:-none}"
if [ -z "$apid" ] || [ ! -d "/proc/$apid" ]; then
  echo "dump-heap: session '$sid' attach process not found" >&2
  echo "--- attach.log tail ---" >&2
  tail -n 20 "$outdir/attach.log" >&2 || true
  echo "--- serve.log tail ---" >&2
  tail -n 10 "$outdir/serve.log" >&2 || true
  exit 2
fi

kill -TERM "$apid" 2>/dev/null || true
wait "$wrapper" 2>/dev/null || true
wrapper=""
apid=""
sleep 1

if ! kill -0 "$spid" 2>/dev/null; then
  echo "dump-heap: serve exited before dump collection" >&2
  tail -n 20 "$outdir/serve.log" >&2 || true
  exit 1
fi

if ! "$dotnet_dump" collect --process-id "$spid" --type Full --output "$outdir/after.dmp" >"$outdir/collect.log" 2>&1; then
  echo "dump-heap: dotnet-dump collect failed" >&2
  tail -n 30 "$outdir/collect.log" >&2 || true
  exit 1
fi
if [ ! -s "$outdir/after.dmp" ]; then
  echo "dump-heap: dump file was not written: $outdir/after.dmp" >&2
  exit 1
fi
ls -lh "$outdir/after.dmp"

kill -TERM "$spid" 2>/dev/null || true
wait "$spid" 2>/dev/null || true
spid=""

if ! "$dotnet_dump" analyze "$outdir/after.dmp" -c "dumpheap -stat" -c "exit" >"$outdir/dumpheap-stat.txt" 2>&1; then
  echo "dump-heap: dotnet-dump analyze failed" >&2
  tail -n 30 "$outdir/dumpheap-stat.txt" >&2 || true
  exit 1
fi

echo "dump collected: $outdir/after.dmp"
echo "dumpheap stat: $outdir/dumpheap-stat.txt"
