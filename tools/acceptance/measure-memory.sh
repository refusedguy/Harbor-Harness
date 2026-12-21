#!/usr/bin/env bash
# Measure serve + attach memory on copies of Harbor session fixtures.
#
# Usage:
#   tools/acceptance/measure-memory.sh <binary> <fixtures-dir> <out-dir> [KEY=VALUE ...]
#
# Each fixture directory is copied under <out-dir>/work before use. The script
# starts headless `serve`, attaches through a PTY with `script`, samples
# /proc/<pid>/status and /proc/<pid>/smaps_rollup, stops both processes, and
# prints a Markdown table plus the raw rows. Numbers are report-only.
set -euo pipefail
export LC_ALL=C

usage() {
  cat <<'EOF'
Usage: tools/acceptance/measure-memory.sh <binary> <fixtures-dir> <out-dir> [KEY=VALUE ...]

  binary        Harbor.App.Cli executable to measure
  fixtures-dir  directory of fixture subdirectories, each with sessions/*.jsonl
                (a single fixture directory with sessions/ is also accepted)
  out-dir       writable output directory; fixture copies go under out-dir/work
  KEY=VALUE     optional environment assignments passed to serve and attach

Exit codes: 0 success, 1 setup/serve failure, 2 missing session or attach,
3 memory sample failure.
EOF
}

if [ "${1:-}" = "--help" ] || [ "${1:-}" = "-h" ]; then
  usage
  exit 0
fi
if [ "$#" -lt 3 ]; then
  usage >&2
  exit 2
fi

bin="$1"
fixtures_dir="$2"
outdir="$3"
shift 3
env_args=("$@")

if [ ! -x "$bin" ]; then
  echo "measure-memory: binary is not executable: $bin" >&2
  exit 1
fi
if [ ! -d "$fixtures_dir" ]; then
  echo "measure-memory: fixtures directory not found: $fixtures_dir" >&2
  exit 1
fi
for tool in script timeout ps awk cp; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "measure-memory: required command not found: $tool" >&2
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
fixtures_dir="$(cd "$fixtures_dir" && pwd -P)"
outdir="$(abs_dir "$outdir")"
work_root="$outdir/work"
mkdir -p "$work_root"

shopt -s nullglob
fixture_dirs=()
if [ -d "$fixtures_dir/sessions" ]; then
  fixture_dirs=("$fixtures_dir")
else
  for d in "$fixtures_dir"/*/; do
    [ -d "$d" ] || continue
    fixture_dirs+=("${d%/}")
  done
fi
if [ "${#fixture_dirs[@]}" -eq 0 ]; then
  echo "measure-memory: no fixture directories under $fixtures_dir" >&2
  exit 1
fi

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
  if [ -n "${sid:-}" ]; then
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
  fi
  if [ -n "${spid:-}" ]; then
    kill -TERM "$spid" 2>/dev/null || true
    wait "$spid" 2>/dev/null || true
  fi
  apid=""
  wrapper=""
  spid=""
}
trap cleanup_current EXIT INT TERM

sample_stats() {
  local pid="$1"
  if [ ! -r "/proc/$pid/status" ] || [ ! -r "/proc/$pid/smaps_rollup" ]; then
    return 1
  fi
  awk '
    /VmHWM:/   { hwm = $2 }
    /VmRSS:/   { rss = $2 }
    /RssAnon:/ { anon = $2 }
    /RssFile:/ { file = $2 }
    /RssShmem:/{ shmem = $2 }
    END {
      printf "hwm=%.1f rss=%.1f anon=%.1f file=%.1f shmem=%.1f",
        hwm / 1024, rss / 1024, anon / 1024, file / 1024, shmem / 1024
    }
  ' "/proc/$pid/status" 2>/dev/null || return 1
  printf ' '
  awk '
    /^Pss:/           { pss = $2 }
    /^Pss_Anon:/      { pss_anon = $2 }
    /^Pss_File:/      { pss_file = $2 }
    /^Pss_Shmem:/     { pss_shmem = $2 }
    /^Anonymous:/     { anonymous = $2 }
    /^Shared_Clean:/  { shared_clean = $2 }
    /^Shared_Dirty:/  { shared_dirty = $2 }
    /^Private_Dirty:/ { private_dirty = $2 }
    END {
      printf "pss=%.1f pss_anon=%.1f pss_file=%.1f pss_shmem=%.1f smaps_anon=%.1f shared=%.1f priv_dirty=%.1f",
        pss / 1024, pss_anon / 1024, pss_file / 1024, pss_shmem / 1024,
        anonymous / 1024, (shared_clean + shared_dirty) / 1024, private_dirty / 1024
    }
  ' "/proc/$pid/smaps_rollup" 2>/dev/null || return 1
}

kv() {
  local raw="$1" key="$2" value
  value="$(printf '%s\n' "$raw" | awk -v key="$key" '{
    for (i = 1; i <= NF; i++) {
      split($i, parts, "=")
      if (parts[1] == key) { print parts[2]; exit }
    }
  }')"
  if [ -n "$value" ]; then
    printf '%s' "$value"
  else
    printf '%s' "-"
  fi
}

results=()

for fixture_dir in "${fixture_dirs[@]}"; do
  fixture_label="$(basename "$fixture_dir")"
  sessions=("$fixture_dir"/sessions/*.jsonl)
  if [ "${#sessions[@]}" -eq 0 ]; then
    echo "measure-memory: fixture '$fixture_label' has no sessions/*.jsonl" >&2
    exit 1
  fi

  for session_file in "${sessions[@]}"; do
    sid="$(basename "$session_file" .jsonl)"
    label="$fixture_label"
    if [ "${#sessions[@]}" -gt 1 ]; then
      label="${fixture_label}-${sid}"
    fi

    work="$work_root/$label"
    rm -rf "$work"
    home="$work/home"
    user_home="$work/user-home"
    tmpdir="$work/tmp"
    mkdir -p "$home" "$tmpdir" "$user_home/.config" "$user_home/.cache" "$user_home/.local/share"
    cp -a "$fixture_dir/." "$home/"

    sock="$work/ipc-$$"
    rm -f "${sock}.sock"

    serve_env=(env
      HOME="$user_home"
      XDG_CONFIG_HOME="$user_home/.config"
      XDG_CACHE_HOME="$user_home/.cache"
      XDG_DATA_HOME="$user_home/.local/share"
      TMPDIR="$tmpdir")
    if [ "${#env_args[@]}" -gt 0 ]; then
      serve_env+=("${env_args[@]}")
    fi
    serve_env+=(
      HARBOR_HOME="$home"
      HARBOR_IPC_PIPE="$sock"
      HARBOR_SKIP_ONBOARDING=1
      HARBOR_TUI=plain
      "$bin" serve)

    "${serve_env[@]}" >"$work/serve.log" 2>&1 &
    spid=$!

    deadline=$((SECONDS + 15))
    while [ ! -S "${sock}.sock" ]; do
      if ! kill -0 "$spid" 2>/dev/null; then
        echo "measure-memory: $label: serve died before creating ${sock}.sock" >&2
        tail -n 20 "$work/serve.log" >&2 || true
        exit 1
      fi
      if [ "$SECONDS" -ge "$deadline" ]; then
        echo "measure-memory: $label: serve did not create ${sock}.sock within 15s" >&2
        tail -n 20 "$work/serve.log" >&2 || true
        exit 1
      fi
      sleep 0.2
    done

    q() { printf '%q' "$1"; }
    attach_cmd="env HOME=$(q "$user_home") TMPDIR=$(q "$tmpdir")"
    attach_cmd+=" XDG_CONFIG_HOME=$(q "$user_home/.config")"
    attach_cmd+=" XDG_CACHE_HOME=$(q "$user_home/.cache")"
    attach_cmd+=" XDG_DATA_HOME=$(q "$user_home/.local/share")"
    for a in "${env_args[@]}"; do
      attach_cmd+=" $(q "$a")"
    done
    attach_cmd+=" HARBOR_HOME=$(q "$home") HARBOR_IPC_PIPE=$(q "$sock")"
    attach_cmd+=" HARBOR_SKIP_ONBOARDING=1 HARBOR_TUI=cellforge"
    attach_cmd+=" $(q "$bin") attach --session $(q "$sid")"

    ( sleep 6 | TERM=xterm-256color timeout --kill-after=1 6 \
      script -qefc "$attach_cmd" "$work/attach.typescript" >"$work/attach.log" 2>&1 ) &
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

    if [ -z "$apid" ] || [ ! -d "/proc/$apid" ]; then
      echo "measure-memory: $label: session '$sid' attach process not found" >&2
      echo "--- attach.log tail ---" >&2
      tail -n 20 "$work/attach.log" >&2 || true
      echo "--- serve.log tail ---" >&2
      tail -n 10 "$work/serve.log" >&2 || true
      exit 2
    fi

    if ! sstat="$(sample_stats "$spid")" || [ -z "$sstat" ]; then
      echo "measure-memory: $label: could not sample serve pid $spid" >&2
      exit 3
    fi
    if ! astat="$(sample_stats "$apid")" || [ -z "$astat" ]; then
      echo "measure-memory: $label: could not sample attach pid $apid" >&2
      exit 3
    fi

    kill -TERM "$apid" 2>/dev/null || true
    wait "$wrapper" 2>/dev/null || true
    wrapper=""
    apid=""
    sleep 0.5

    if kill -0 "$spid" 2>/dev/null && sfinal="$(sample_stats "$spid")" && [ -n "$sfinal" ]; then
      :
    else
      sfinal="died"
    fi

    kill -TERM "$spid" 2>/dev/null || true
    wait "$spid" 2>/dev/null || true
    spid=""

    results+=("$label|$sid|serve_at_attach|$sstat")
    results+=("$label|$sid|serve_final|$sfinal")
    results+=("$label|$sid|attach|$astat")
  done
done

echo "# Harbor memory measurement"
echo
echo "- binary: \`$bin\`"
echo "- fixtures: \`$fixtures_dir\`"
echo "- units: MiB"
echo
echo "| Fixture | Session | Sample | VmHWM | VmRSS | RssAnon | RssFile | RssShmem | PSS | Pss_Anon | Pss_File | Pss_Shmem | Smaps_Anon | Shared | Private_Dirty |"
echo "|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|"
for row in "${results[@]}"; do
  IFS='|' read -r label sid sample raw <<< "$row"
  printf '| %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s | %s |\n' \
    "$label" "$sid" "$sample" \
    "$(kv "$raw" hwm)" "$(kv "$raw" rss)" "$(kv "$raw" anon)" \
    "$(kv "$raw" file)" "$(kv "$raw" shmem)" "$(kv "$raw" pss)" \
    "$(kv "$raw" pss_anon)" "$(kv "$raw" pss_file)" "$(kv "$raw" pss_shmem)" \
    "$(kv "$raw" smaps_anon)" "$(kv "$raw" shared)" "$(kv "$raw" priv_dirty)"
done
echo
echo "## Raw rows"
echo
for row in "${results[@]}"; do
  IFS='|' read -r label sid sample raw <<< "$row"
  printf '%s session=%s %s: %s\n' "$label" "$sid" "$sample" "$raw"
done
