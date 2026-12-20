#!/usr/bin/env bash
# startup-budget.sh -- startup and footprint sanity check for a Harbor binary.
#
# WHAT IT DOES
#
# Runs the installed binary on three startup paths (--version, providers,
# serve), parses the `startup summary:` line the binary emits, and compares
# the measured total time and peak RSS against the hard sanity bounds built
# into the binary (StartupProbe.Budget). The script itself carries no
# thresholds and needs no Python, SDK, or build.
#
# REPORT-ONLY UNDER LOAD
#
# Wall time and RSS are noisy under memory/swap pressure. When the host's
# 1-minute load is above 0.75 * CPUs the script reports the numbers and
# exits 0 even when a bound is exceeded. On a clean host (or with --enforce)
# an exceeded bound or a missing summary is a failure (exit 1).
#
# USAGE
#
#   tools/startup-budget.sh [--binary PATH] [--enforce]
#
# `--binary` defaults to $HARBOR_BIN, then `harbor` on PATH. The script runs
# each probe with its own temporary HARBOR_HOME and IPC pipe, so it never
# touches the user's config, sessions, or running daemon.
set -u

BIN="${HARBOR_BIN:-}"
ENFORCE=0

while [ $# -gt 0 ]; do
    case "$1" in
        --binary)
            [ $# -ge 2 ] || { echo "startup-budget: --binary needs a path" >&2; exit 2; }
            BIN="$2"
            shift 2
            ;;
        --binary=*)
            BIN="${1#*=}"
            shift
            ;;
        --enforce)
            ENFORCE=1
            shift
            ;;
        -h | --help)
            sed -n '2,26p' "$0"
            exit 0
            ;;
        *)
            echo "startup-budget: unknown option $1" >&2
            exit 2
            ;;
    esac
done

if [ -z "$BIN" ]; then
    BIN="$(command -v harbor 2>/dev/null || true)"
fi
if [ -z "$BIN" ] || [ ! -x "$BIN" ]; then
    echo "startup-budget: pass --binary /path/to/harbor (or set HARBOR_BIN)" >&2
    exit 2
fi

WORK="$(mktemp -d "${TMPDIR:-/tmp}/harbor-startup-budget.XXXXXX")" || exit 2
serve_pid=""
cleanup() {
    if [ -n "$serve_pid" ]; then
        kill -TERM "$serve_pid" 2>/dev/null || true
        wait "$serve_pid" 2>/dev/null || true
    fi
    rm -rf "$WORK"
}
trap cleanup EXIT

load1=""
if [ -r /proc/loadavg ]; then
    load1="$(awk '{print $1}' /proc/loadavg)"
fi
cpus="$(getconf _NPROCESSORS_ONLN 2>/dev/null || nproc 2>/dev/null || echo 1)"
under_load=0
if [ "$ENFORCE" -eq 0 ] && [ -n "$load1" ]; then
    if awk -v l="$load1" -v c="$cpus" 'BEGIN { exit !(l > c * 0.75) }'; then
        under_load=1
    fi
fi

if [ "$under_load" -eq 1 ]; then
    mode="report-only"
else
    mode="enforce"
fi
echo "startup-budget: binary=$BIN load1=${load1:-?} cpus=$cpus mode=$mode"

summary_of() {
    out="$1"
    sed -n 's/.*\(startup summary: .*\)/\1/p' "$out" 2>/dev/null | head -n 1
}

field_of() {
    summary="$1"
    field="$2"
    printf '%s\n' "$summary" | sed -n "s/.* $field=\([^ ]*\).*/\1/p" | head -n 1
}

missing=0
over=0
failed=0

probe_verb() {
    name="$1"
    shift
    home="$WORK/home-$name"
    mkdir -p "$home"
    out="$WORK/$name.out"
    t0="$(date +%s%N)"
    env HARBOR_HOME="$home" HARBOR_LOGLEVEL=Information HARBOR_TUI=plain "$BIN" "$@" >"$out" 2>&1
    rc=$?
    t1="$(date +%s%N)"
    wall=$(( (t1 - t0) / 1000000 ))
    summary="$(summary_of "$out")"
    if [ -z "$summary" ]; then
        echo "$name: missing startup summary (exit $rc, wall_ms=$wall)"
        missing=1
        if [ "$rc" -ne 0 ]; then failed=1; fi
        return
    fi
    total="$(field_of "$summary" total_ms)"
    peak="$(field_of "$summary" peak_rss_mb)"
    budget="$(field_of "$summary" budget)"
    echo "$name: total_ms=$total wall_ms=$wall peak_rss_mb=$peak budget=$budget exit=$rc"
    if [ "$rc" -ne 0 ]; then failed=1; fi
    if [ "$budget" = "over" ]; then over=1; fi
}

probe_serve() {
    name="serve"
    home="$WORK/home-$name"
    mkdir -p "$home"
    out="$WORK/$name.out"
    t0="$(date +%s%N)"
    env HARBOR_HOME="$home" HARBOR_LOGLEVEL=Information HARBOR_TUI=plain \
        HARBOR_IPC_PIPE="$WORK/ipc" "$BIN" serve >"$out" 2>&1 &
    serve_pid=$!
    waited=0
    summary=""
    while [ "$waited" -lt 400 ]; do
        summary="$(summary_of "$out")"
        [ -n "$summary" ] && break
        kill -0 "$serve_pid" 2>/dev/null || break
        sleep 0.05
        waited=$((waited + 1))
    done
    t1="$(date +%s%N)"
    wall=$(( (t1 - t0) / 1000000 ))
    if kill -0 "$serve_pid" 2>/dev/null; then
        kill -TERM "$serve_pid" 2>/dev/null || true
    fi
    wait "$serve_pid" 2>/dev/null || true
    serve_pid=""
    if [ -z "$summary" ]; then
        echo "$name: missing startup summary (wall_ms=$wall)"
        missing=1
        return
    fi
    total="$(field_of "$summary" total_ms)"
    peak="$(field_of "$summary" peak_rss_mb)"
    budget="$(field_of "$summary" budget)"
    echo "$name: total_ms=$total wall_ms=$wall peak_rss_mb=$peak budget=$budget"
    if [ "$budget" = "over" ]; then over=1; fi
}

probe_verb version --version
probe_verb providers providers
probe_serve

if [ "$missing" -ne 0 ] || [ "$failed" -ne 0 ]; then
    if [ "$under_load" -eq 1 ]; then
        echo "startup-budget: probe failed or summary missing under load; report-only (exit 0)"
        exit 0
    fi
    echo "startup-budget: probe failed or summary missing (exit 1)" >&2
    exit 1
fi

if [ "$over" -ne 0 ]; then
    if [ "$under_load" -eq 1 ]; then
        echo "startup-budget: bound exceeded under load; report-only (exit 0)"
        exit 0
    fi
    echo "startup-budget: bound exceeded on a clean host (exit 1)" >&2
    exit 1
fi

echo "startup-budget: all probes within bounds"
exit 0
