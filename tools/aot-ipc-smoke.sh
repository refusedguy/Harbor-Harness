#!/usr/bin/env bash
# Headless IPC round-trip smoke for a published Harbor binary.
#
# Usage: tools/aot-ipc-smoke.sh <path-to-Harbor.App.Cli>
#
# Starts `harbor serve` on an isolated temp HARBOR_HOME and TMPDIR with every
# provider credential removed, waits for the Unix socket, runs the real
# `harbor ipc-smoke` client over that socket (full probe plus the
# registered-provider, no-network branch), then stops the daemon and deletes
# the temp tree. Any failure prints the daemon log and exits non-zero.
set -euo pipefail

bin="${1:-}"
if [ -z "$bin" ]; then
  echo "usage: $0 <path-to-Harbor.App.Cli>" >&2
  exit 2
fi
if [ ! -x "$bin" ]; then
  echo "::error::aot-ipc-smoke: binary is not executable: $bin" >&2
  exit 1
fi
bin="$(cd "$(dirname "$bin")" && pwd)/$(basename "$bin")"

work="$(mktemp -d "${TMPDIR:-/tmp}/harbor-ipc-smoke.XXXXXX")"
daemon_pid=""
daemon_log="$work/daemon.log"

cleanup() {
  local status=$?
  trap - EXIT INT TERM
  if [ -n "$daemon_pid" ] && kill -0 "$daemon_pid" 2>/dev/null; then
    kill -TERM "$daemon_pid" 2>/dev/null || true
    for _ in $(seq 1 100); do
      kill -0 "$daemon_pid" 2>/dev/null || break
      sleep 0.1
    done
    if kill -0 "$daemon_pid" 2>/dev/null; then
      kill -KILL "$daemon_pid" 2>/dev/null || true
    fi
    wait "$daemon_pid" 2>/dev/null || true
  fi
  rm -rf "$work"
  exit "$status"
}
trap cleanup EXIT INT TERM

mkdir -p "$work/home" "$work/tmp" "$work/harbor-home"
cd "$work"
export HOME="$work/home"
export XDG_CONFIG_HOME="$work/home/.config"
export XDG_CACHE_HOME="$work/home/.cache"
export XDG_DATA_HOME="$work/home/.local/share"
export TMPDIR="$work/tmp"
export HARBOR_HOME="$work/harbor-home"
export HARBOR_TUI="plain"
export HARBOR_LOGLEVEL="Warning"
export HARBOR_SKIP_ONBOARDING="1"
export HARBOR_STORAGE="jsonl"

# Remove ambient Harbor overrides and provider credentials so the smoke never
# reaches a network or a developer's config.
for name in $(compgen -e); do
  case "$name" in
    *_API_KEY|*_TOKEN|*_SECRET|HARBOR_MODE|HARBOR_IPC_PIPE|HARBOR_LISTEN|HARBOR_PORT|HARBOR_MODEL|HARBOR_PROVIDER)
      unset "$name" 2>/dev/null || true
      ;;
  esac
done

pipe="harbor-aot-smoke-$$-$RANDOM"
export HARBOR_IPC_PIPE="$pipe"
sock="$TMPDIR/$pipe.sock"

echo "aot-ipc-smoke: starting daemon ($bin serve)"
env HARBOR_MODE=ipc-server "$bin" serve >"$daemon_log" 2>&1 &
daemon_pid=$!

deadline=$((SECONDS + 120))
while [ ! -S "$sock" ]; do
  if ! kill -0 "$daemon_pid" 2>/dev/null; then
    echo "::error::aot-ipc-smoke: daemon exited before binding $sock" >&2
    sed -n '1,200p' "$daemon_log" >&2 || true
    exit 1
  fi
  if [ "$SECONDS" -ge "$deadline" ]; then
    echo "::error::aot-ipc-smoke: timed out waiting for $sock" >&2
    sed -n '1,200p' "$daemon_log" >&2 || true
    exit 1
  fi
  sleep 0.25
done
echo "aot-ipc-smoke: daemon endpoint ready at $sock"

set +e
timeout --signal=TERM --kill-after=10 180 env HARBOR_MODE=ipc-client "$bin" ipc-smoke
client_status=$?
set -e

if [ "$client_status" -ne 0 ]; then
  echo "::error::aot-ipc-smoke: ipc-smoke client failed (exit $client_status)" >&2
  sed -n '1,200p' "$daemon_log" >&2 || true
  exit "$client_status"
fi

# Registered-provider, no-network branch: pick a provider the daemon really
# registered (preferring local ollama) and exercise providers/session/start-agent
# over IPC without sending a prompt. This keeps the smoke independent of the
# unregistered-openai expected-failure path above.
echo "aot-ipc-smoke: running registered-provider no-network branch"
set +e
timeout --signal=TERM --kill-after=10 180 env HARBOR_MODE=ipc-client "$bin" ipc-smoke registered-provider
registered_status=$?
set -e

if [ "$registered_status" -ne 0 ]; then
  echo "::error::aot-ipc-smoke: registered-provider smoke failed (exit $registered_status)" >&2
  sed -n '1,200p' "$daemon_log" >&2 || true
  exit "$registered_status"
fi

if grep -Eqi 'FormatterNotRegistered|GenericEnumFormatter|MessagePackSerializationException|UnhandledException' "$daemon_log"; then
  echo "::error::aot-ipc-smoke: daemon log contains a formatter/unhandled exception" >&2
  sed -n '1,240p' "$daemon_log" >&2
  exit 1
fi

echo "aot-ipc-smoke: stopping daemon (SIGTERM)"
kill -TERM "$daemon_pid" 2>/dev/null || true
shutdown_rc=0
for _ in $(seq 1 100); do
  if ! kill -0 "$daemon_pid" 2>/dev/null; then
    break
  fi
  sleep 0.1
done
if kill -0 "$daemon_pid" 2>/dev/null; then
  echo "::error::aot-ipc-smoke: daemon did not stop on SIGTERM" >&2
  kill -KILL "$daemon_pid" 2>/dev/null || true
  wait "$daemon_pid" 2>/dev/null || shutdown_rc=$?
  exit 1
fi
if wait "$daemon_pid"; then
  shutdown_rc=0
else
  shutdown_rc=$?
fi
daemon_pid=""

if [ "$shutdown_rc" -ne 0 ]; then
  echo "::error::aot-ipc-smoke: daemon exited with $shutdown_rc after SIGTERM" >&2
  sed -n '1,200p' "$daemon_log" >&2 || true
  exit 1
fi
if grep -Eqi 'FormatterNotRegistered|GenericEnumFormatter|MessagePackSerializationException|UnhandledException' "$daemon_log"; then
  echo "::error::aot-ipc-smoke: daemon log contains a formatter/unhandled exception after shutdown" >&2
  sed -n '1,240p' "$daemon_log" >&2
  exit 1
fi

echo "aot-ipc-smoke: daemon stopped cleanly (exit 0)"
echo "aot-ipc-smoke: PASSED"
