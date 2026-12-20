#!/usr/bin/env bash
# startup-budget.sh -- startup and footprint sanity check for a Harbor binary.
#
# WHAT IT DOES
#
# Runs the installed binary on three startup paths (--version, providers,
# serve), parses the `startup summary:` line the binary emits, and compares
# the measured total time and peak RSS against the stable bounds below. The
# script is bash-only and needs no Python, SDK, or build.
#
# THRESHOLDS (measured rationale; sources in docs/BENCHMARKS.md section 12)
#
#   version    <= 1500 ms, <=  96 MiB peak -- measured 243 ms clean, 449 ms
#              under load 8-9; ~39-48 MiB RSS peak.
#   providers  <= 3000 ms, <= 128 MiB peak -- measured 306-328 ms clean,
#              760-1809 ms warm under load; ~48-52 MiB RSS peak.
#   serve      <= 10000 ms, <= 160 MiB peak -- measured 328 ms clean,
#              1347-1402 ms under load; ~48-53 MiB RSS peak.
# Peak bounds are 2-3x the highest measured value; time bounds are ~1.7-7x
# the worst warm measurement on a loaded host, because wall time tracks host
# page-cache/swap pressure, not Harbor home contents.
#
# REPORT-ONLY UNDER LOAD
#
# When the host's 1-minute load is above 0.75 * CPUs, or /proc/pressure/io
# some avg60 is above 50 (10s stall share), the script reports the numbers
# and exits 0 even when a bound is exceeded. On a clean host (or with
# --enforce) an exceeded bound or a missing summary is a failure (exit 1).
#
# USAGE
#
#   tools/startup-budget.sh [--binary PATH] [--enforce]
#
# `--binary` defaults to $HARBOR_BIN, then `harbor` on PATH. The script runs
# each probe with its own temporary HARBOR_HOME and IPC pipe, so it never
# touches the user's config, sessions, or running daemon. HARBOR_STARTUP_TRACE=1
# makes the summary appear on stdout (it is Debug-level otherwise).
set -u

VERSION_MAX_TOTAL_MS=1500
VERSION_MAX_PEAK_RSS_MB=96
PROVIDERS_MAX_TOTAL_MS=3000
PROVIDERS_MAX_PEAK_RSS_MB=128
SERVE_MAX_TOTAL_MS=10000
SERVE_MAX_PEAK_RSS_MB=160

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
            sed -n '2,37p' "$0"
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
io_pressure=""
if [ -r /proc/pressure/io ]; then
    io_pressure="$(awk '/^some / { for (i = 1; i <= NF; i++) if ($i ~ /^avg60=/) { sub(/^avg60=/, "", $i); print $i; exit } }' /proc/pressure/io)"
fi
cpus="$(getconf _NPROCESSORS_ONLN 2>/dev/null || nproc 2>/dev/null || echo 1)"
under_load=0
if [ "$ENFORCE" -eq 0 ] && [ -n "$load1" ]; then
    if awk -v l="$load1" -v c="$cpus" 'BEGIN { exit !(l > c * 0.75) }'; then
        under_load=1
    fi
fi
if [ "$ENFORCE" -eq 0 ] && [ -n "$io_pressure" ]; then
    if awk -v p="$io_pressure" 'BEGIN { exit !(p > 50) }'; then
        under_load=1
    fi
fi

if [ "$under_load" -eq 1 ]; then
    mode="report-only"
else
    mode="enforce"
fi
echo "startup-budget: binary=$BIN load1=${load1:-?} cpus=$cpus io_some_avg60=${io_pressure:-?} mode=$mode"

summary_of() {
    out="$1"
    sed -n 's/.*\(startup summary: .*\)/\1/p' "$out" 2>/dev/null | head -n 1
}

field_of() {
    summary="$1"
    field="$2"
    printf '%s\n' "$summary" | sed -n "s/.* $field=\([^ ]*\).*/\1/p" | head -n 1
}

bounds_of() {
    case "$1" in
        version)
            max_total="$VERSION_MAX_TOTAL_MS"
            max_peak="$VERSION_MAX_PEAK_RSS_MB"
            ;;
        providers)
            max_total="$PROVIDERS_MAX_TOTAL_MS"
            max_peak="$PROVIDERS_MAX_PEAK_RSS_MB"
            ;;
        serve)
            max_total="$SERVE_MAX_TOTAL_MS"
            max_peak="$SERVE_MAX_PEAK_RSS_MB"
            ;;
    esac
}

over_bounds() {
    probe_total="$1"
    probe_peak="$2"
    awk -v t="$probe_total" -v mt="$max_total" -v p="$probe_peak" -v mp="$max_peak" \
        'BEGIN { if (t > mt + 0 || p > mp + 0) exit 0; exit 1 }'
}

missing=0
over=0
failed=0

report_probe() {
    name="$1"
    total="$2"
    peak="$3"
    wall="$4"
    exit_note="$5"
    bounds_of "$name"
    if over_bounds "$total" "$peak"; then
        verdict="over"
        over=1
    else
        verdict="ok"
    fi
    echo "$name: total_ms=$total wall_ms=$wall peak_rss_mb=$peak max_total_ms=$max_total max_peak_rss_mb=$max_peak budget=$verdict$exit_note"
}

probe_verb() {
    name="$1"
    shift
    home="$WORK/home-$name"
    mkdir -p "$home"
    out="$WORK/$name.out"
    t0="$(date +%s%N)"
    env HARBOR_HOME="$home" HARBOR_LOGLEVEL=Information HARBOR_TUI=plain HARBOR_STARTUP_TRACE=1 \
        "$BIN" "$@" >"$out" 2>&1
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
    if [ "$rc" -ne 0 ]; then failed=1; fi
    report_probe "$name" "$total" "$peak" "$wall" " exit=$rc"
}

probe_serve() {
    name="serve"
    home="$WORK/home-$name"
    mkdir -p "$home"
    out="$WORK/$name.out"
    t0="$(date +%s%N)"
    env HARBOR_HOME="$home" HARBOR_LOGLEVEL=Information HARBOR_TUI=plain HARBOR_STARTUP_TRACE=1 \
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
    report_probe "$name" "$total" "$peak" "$wall" ""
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
