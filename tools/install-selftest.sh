#!/bin/sh
# install-selftest.sh - standalone tests for dist/install.sh (install, update, uninstall).
#
# Runs the real installer against temporary prefixes and HOMEs with fake
# release files, a mock curl, and a mock systemctl. Never touches a real
# Harbor install, ~/.harbor, ~/.config/systemd, the user systemd manager, or
# the network.
#
# Usage: tools/install-selftest.sh
# Exit: 0 all cases passed, 1 a case failed.
set -eu

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
INSTALLER="$ROOT/dist/install.sh"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/harbor-install-selftest.XXXXXX")"
KEEP="${HARBOR_SELFTEST_KEEP:-0}"
PASSED=0
FAILED=0

cleanup() {
    if [ "$KEEP" = "1" ]; then
        echo "selftest work dir kept: $WORK"
    else
        rm -rf "$WORK"
    fi
}
trap cleanup 0

fail_case() {
    echo "FAIL: $*" >&2
    FAILED=$((FAILED + 1))
}

pass_case() {
    PASSED=$((PASSED + 1))
    echo "PASS: $1"
}

assert_contains() {
    _haystack="$1"
    _needle="$2"
    _label="$3"
    case "$_haystack" in
        *"$_needle"*) return 0 ;;
        *) fail_case "$_label: expected '$_needle' in: $_haystack"; return 1 ;;
    esac
}

# ── mock tools ──────────────────────────────────────────────────────────────

FAKEBIN="$WORK/bin"
mkdir -p "$FAKEBIN"

cat > "$FAKEBIN/curl" <<'EOF'
#!/bin/sh
dest=""
url=""
while [ "$#" -gt 0 ]; do
    case "$1" in
        -o) dest="$2"; shift 2 ;;
        --max-time) shift 2 ;;
        -*) shift ;;
        *) url="$1"; shift ;;
    esac
done
echo "$url" >> "$FAKE_CURL_LOG"
[ "${FAKE_CURL_FAIL:-0}" = "1" ] && exit 22
base="${url##*/}"
src="${FAKE_RELEASE_DIR:?}/$base"
[ -f "$src" ] || exit 22
cp "$src" "$dest" || exit 22
if [ "${FAKE_CURL_CORRUPT_ARCHIVE:-0}" = "1" ]; then
    case "$base" in
        *.tar.gz) printf 'corrupt' >> "$dest" ;;
    esac
fi
exit 0
EOF

cat > "$FAKEBIN/systemctl" <<'EOF'
#!/bin/sh
state_file="${FAKE_SERVICE_STATE:?}"
log_file="${FAKE_SERVICE_LOG:?}"
echo "$*" >> "$log_file"
args="$*"
case "$args" in
    *" cat "*)
        [ "${FAKE_SERVICE_PRESENT:-1}" = "1" ] && exit 0
        exit 1
        ;;
    *" is-active "*)
        [ "${FAKE_SERVICE_PRESENT:-1}" = "1" ] || exit 4
        [ "$(cat "$state_file" 2>/dev/null || echo inactive)" = "active" ] && exit 0
        exit 3
        ;;
    *" stop "*|*" stop")
        echo stopped > "$state_file"
        exit 0
        ;;
    *" start "*|*" start")
        if [ "${FAKE_SYSTEMCTL_FAIL_START_ONCE:-0}" = "1" ]; then
            if [ ! -f "${FAKE_FAIL_MARKER:?}" ]; then
                touch "${FAKE_FAIL_MARKER:?}"
                exit 1
            fi
        fi
        echo active > "$state_file"
        exit 0
        ;;
    *) exit 0 ;;
esac
EOF
chmod 755 "$FAKEBIN/curl" "$FAKEBIN/systemctl"

make_binary() {
    mkdir -p "$(dirname "$1")"
    cat > "$1" <<EOF
#!/bin/sh
if [ "\$1" = "--version" ]; then
    echo "Harbor v$2"
    exit 0
fi
exit 0
EOF
    chmod 755 "$1"
}

make_release() {
    _dir="$1"; _rid="$2"; _ver="$3"
    rm -rf "$_dir"
    mkdir -p "$_dir/pkg/providers"
    make_binary "$_dir/pkg/Harbor.App.Cli" "$_ver"
    printf '{"id":"provider-%s"}\n' "$_ver" > "$_dir/pkg/providers/current.json"
    tar -czf "$_dir/harbor-${_rid}.tar.gz" -C "$_dir/pkg" .
    (cd "$_dir" && sha256sum "harbor-${_rid}.tar.gz" > SHA256SUMS.txt)
}

new_env() {
    T_WORK="$WORK/$1"
    mkdir -p "$T_WORK/home" "$T_WORK/xdg"
    HOME="$T_WORK/home"
    XDG_CONFIG_HOME="$T_WORK/xdg"
    PREFIX="$T_WORK/prefix"
    INSTALL="$PREFIX/lib/harbor"
    RELEASE="$T_WORK/release"
    SERVICE_LOG="$T_WORK/service.log"
    CURL_LOG="$T_WORK/curl.log"
    STATE="$T_WORK/service.state"
    echo active > "$STATE"
    : > "$SERVICE_LOG"
    : > "$CURL_LOG"
    export HOME XDG_CONFIG_HOME FAKE_CURL_LOG="$CURL_LOG" FAKE_SERVICE_LOG="$SERVICE_LOG"
    export FAKE_SERVICE_STATE="$STATE" FAKE_RELEASE_DIR="$RELEASE"
    export FAKE_SERVICE_PRESENT=1
    unset FAKE_CURL_FAIL FAKE_CURL_CORRUPT_ARCHIVE FAKE_SYSTEMCTL_FAIL_START_ONCE FAKE_FAIL_MARKER 2>/dev/null || true
}

run_installer() {
    PATH="$FAKEBIN:$PATH" "$INSTALLER" "$@"
}

# ── case 1: default install ─────────────────────────────────────────────────

new_env install
make_release "$RELEASE" "linux-x64" "0.9.1"
if run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ "$("$INSTALL/Harbor.App.Cli" --version)" = "Harbor v0.9.1" ] \
        && [ -f "$INSTALL/providers/current.json" ] \
        && [ -x "$PREFIX/bin/harbor" ] \
        && [ -f "$INSTALL/install.sh" ] \
        && [ "$("$PREFIX/bin/harbor" --version)" = "Harbor v0.9.1" ] \
        && [ ! -s "$SERVICE_LOG" ]; then
        pass_case "default install writes binary, providers, shim and install.sh copy"
    else
        fail_case "default install shape wrong: $(cat "$T_WORK/out.txt") $(cat "$T_WORK/err.txt")"
    fi
else
    fail_case "default install failed: $(cat "$T_WORK/err.txt")"
fi

# ── case 2: update stops service, replaces, restarts, keeps config ───────────

new_env update
mkdir -p "$HOME/.harbor"
printf 'keep-me\n' > "$HOME/.harbor/config.json"
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
make_release "$RELEASE.new" "linux-x64" "0.9.2"
export FAKE_RELEASE_DIR="$RELEASE.new"
echo active > "$STATE"
: > "$SERVICE_LOG"
sh -c 'while :; do sleep 1; done' "$INSTALL/Harbor.App.Cli" &
KEPT_PID=$!
sh -c 'while :; do sleep 1; done' "$INSTALL/Harbor.App.Cli" &
STOPPED_PID=$!
sleep 0.2

if run_installer --update --prefix "$PREFIX" --tag v0.9.2 --rid linux-x64 --preserve-pid "$KEPT_PID" \
    > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ "$("$INSTALL/Harbor.App.Cli" --version)" = "Harbor v0.9.2" ] \
        && [ "$("$PREFIX/bin/harbor" --version)" = "Harbor v0.9.2" ] \
        && [ -f "$INSTALL/install.sh" ] \
        && [ "$(cat "$HOME/.harbor/config.json")" = "keep-me" ] \
        && [ ! -e "$INSTALL.update-lock" ] \
        && [ -z "$(find "$PREFIX/lib" -maxdepth 1 -name '.harbor.*' 2>/dev/null)" ] \
        && kill -0 "$KEPT_PID" 2>/dev/null \
        && ! kill -0 "$STOPPED_PID" 2>/dev/null \
        && grep -q "stop harbor.service" "$SERVICE_LOG" \
        && grep -q "start harbor.service" "$SERVICE_LOG"; then
        pass_case "update stops service, swaps files, restarts service, keeps config, preserves caller pid"
    else
        fail_case "update state wrong: $(cat "$T_WORK/out.txt") $(cat "$T_WORK/err.txt") state=$(cat "$STATE") log=$(cat "$SERVICE_LOG")"
    fi
else
    fail_case "update failed: $(cat "$T_WORK/err.txt")"
fi
kill -KILL "$KEPT_PID" 2>/dev/null || true
wait "$KEPT_PID" 2>/dev/null || true

# ── case 3: update auto-detects ~/.local and accepts --install-dir URLs ──────

new_env autodetect
LOCAL_PREFIX="$HOME/.local"
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$LOCAL_PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
make_release "$RELEASE.new" "linux-x64" "0.9.2"
export FAKE_RELEASE_DIR="$RELEASE.new"
echo active > "$STATE"
: > "$SERVICE_LOG"
if run_installer --update --tag v0.9.2 --rid linux-x64 \
    --asset-url "file:///fake/v0.9.2/harbor-linux-x64.tar.gz" \
    --sums-url "file:///fake/v0.9.2/SHA256SUMS.txt" > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ "$("$LOCAL_PREFIX/lib/harbor/Harbor.App.Cli" --version)" = "Harbor v0.9.2" ] \
        && grep -q "file:///fake/v0.9.2/harbor-linux-x64.tar.gz" "$CURL_LOG"; then
        pass_case "update auto-detects ~/.local/lib/harbor and uses explicit asset/sums URLs"
    else
        fail_case "auto-detect update wrong: $(cat "$T_WORK/err.txt")"
    fi
else
    fail_case "auto-detect update failed: $(cat "$T_WORK/err.txt")"
fi

# ── case 4: checksum mismatch fails closed before stopping the service ───────

new_env badsum
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
make_release "$RELEASE.new" "linux-x64" "0.9.2"
export FAKE_RELEASE_DIR="$RELEASE.new"
export FAKE_CURL_CORRUPT_ARCHIVE=1
: > "$SERVICE_LOG"
if run_installer --update --prefix "$PREFIX" --tag v0.9.2 --rid linux-x64 > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    fail_case "checksum mismatch unexpectedly succeeded"
else
    if [ "$("$INSTALL/Harbor.App.Cli" --version)" = "Harbor v0.9.1" ] \
        && ! grep -q "stop harbor.service" "$SERVICE_LOG"; then
        assert_contains "$(cat "$T_WORK/err.txt")" "checksum mismatch" "checksum error" \
            && pass_case "checksum mismatch fails closed without stopping the service"
    else
        fail_case "checksum mismatch modified the install or stopped the service"
    fi
fi

# ── case 5: service start failure rolls back files and restarts old service ──

new_env rollback
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
make_release "$RELEASE.new" "linux-x64" "0.9.2"
export FAKE_RELEASE_DIR="$RELEASE.new"
export FAKE_SYSTEMCTL_FAIL_START_ONCE=1
export FAKE_FAIL_MARKER="$T_WORK/start-failed-once"
echo active > "$STATE"
: > "$SERVICE_LOG"
if run_installer --update --prefix "$PREFIX" --tag v0.9.2 --rid linux-x64 > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    fail_case "service start failure unexpectedly succeeded"
else
    if [ "$("$INSTALL/Harbor.App.Cli" --version)" = "Harbor v0.9.1" ] \
        && [ "$(cat "$STATE")" = "active" ] \
        && [ ! -e "$INSTALL.update-lock" ] \
        && [ -z "$(find "$PREFIX/lib" -maxdepth 1 -name '.harbor.*' 2>/dev/null)" ]; then
        assert_contains "$(cat "$T_WORK/err.txt")" "could not start harbor.service" "start failure error" \
            && pass_case "service start failure rolls back install and restarts old service"
    else
        fail_case "rollback did not restore old install/service: $(cat "$T_WORK/err.txt") state=$(cat "$STATE")"
    fi
fi

# ── case 6: update with no user service present (e.g. macOS-like) ──────────

new_env noservice
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
make_release "$RELEASE.new" "linux-x64" "0.9.2"
export FAKE_RELEASE_DIR="$RELEASE.new"
export FAKE_SERVICE_PRESENT=0
: > "$SERVICE_LOG"
if run_installer --update --prefix "$PREFIX" --tag v0.9.2 --rid linux-x64 > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ "$("$INSTALL/Harbor.App.Cli" --version)" = "Harbor v0.9.2" ] \
        && ! grep -q "stop\|start" "$SERVICE_LOG"; then
        pass_case "update without a service succeeds and never stops/starts systemctl"
    else
        fail_case "service stop/start appeared or install not updated: $(cat "$SERVICE_LOG")"
    fi
else
    fail_case "no-service update failed: $(cat "$T_WORK/err.txt")"
fi

# ── case 7: update with no existing install fails clearly ───────────────────

new_env noinstall
make_release "$RELEASE" "linux-x64" "0.9.2"
if run_installer --update --prefix "$PREFIX" --tag v0.9.2 --rid linux-x64 > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    fail_case "update with no existing install unexpectedly succeeded"
else
    assert_contains "$(cat "$T_WORK/err.txt")" "does not exist" "missing install error" \
        && pass_case "update with no existing install fails clearly"
fi

# ── case 8: uninstall keeps config, removes owned shim/unit; --purge removes it ─

new_env uninstall
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
mkdir -p "$HOME/.harbor" "$XDG_CONFIG_HOME/systemd/user"
printf 'keep-me\n' > "$HOME/.harbor/config.json"
printf '[Service]\nExecStart=/usr/bin/env harbor serve\n' > "$XDG_CONFIG_HOME/systemd/user/harbor.service"
echo active > "$STATE"
: > "$SERVICE_LOG"
if run_installer --uninstall --prefix "$PREFIX" > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ ! -e "$INSTALL" ] && [ ! -e "$PREFIX/bin/harbor" ] \
        && [ ! -e "$XDG_CONFIG_HOME/systemd/user/harbor.service" ] \
        && [ -f "$HOME/.harbor/config.json" ] \
        && grep -q "stop harbor.service" "$SERVICE_LOG" \
        && grep -q "disable harbor.service" "$SERVICE_LOG"; then
        pass_case "uninstall removes install/shim/owned unit, stops service, keeps user config"
    else
        fail_case "uninstall state wrong: $(cat "$T_WORK/out.txt") $(cat "$T_WORK/err.txt")"
    fi
else
    fail_case "uninstall failed: $(cat "$T_WORK/err.txt")"
fi

new_env purge
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
mkdir -p "$HOME/.harbor"
printf 'purge-me\n' > "$HOME/.harbor/config.json"
if run_installer --uninstall --prefix "$PREFIX" --purge > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ ! -e "$HOME/.harbor" ] && [ ! -e "$INSTALL" ]; then
        pass_case "uninstall --purge also removes ~/.harbor"
    else
        fail_case "uninstall --purge left config or install behind"
    fi
else
    fail_case "uninstall --purge failed: $(cat "$T_WORK/err.txt")"
fi

# ── case 9: uninstall leaves foreign shim/unit alone ────────────────────────

new_env foreign
make_release "$RELEASE" "linux-x64" "0.9.1"
run_installer --prefix "$PREFIX" --tag v0.9.1 --rid linux-x64 > /dev/null 2>&1
mkdir -p "$PREFIX/bin" "$XDG_CONFIG_HOME/systemd/user"
printf '#!/bin/sh\necho custom\n' > "$PREFIX/bin/harbor"
printf '[Service]\nExecStart=/bin/true\n' > "$XDG_CONFIG_HOME/systemd/user/harbor.service"
if run_installer --uninstall --prefix "$PREFIX" > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    if [ ! -e "$INSTALL" ] \
        && [ -f "$PREFIX/bin/harbor" ] \
        && [ -f "$XDG_CONFIG_HOME/systemd/user/harbor.service" ]; then
        pass_case "uninstall removes the install but leaves foreign shim and unit files"
    else
        fail_case "uninstall removed foreign files or left install: $(cat "$T_WORK/out.txt")"
    fi
else
    fail_case "foreign uninstall failed: $(cat "$T_WORK/err.txt")"
fi

# ── case 10: Windows RID rejected by install.sh ─────────────────────────────

new_env windows
make_release "$RELEASE" "win-x64" "0.9.2"
if run_installer --prefix "$PREFIX" --rid win-x64 --tag v0.9.2 > "$T_WORK/out.txt" 2> "$T_WORK/err.txt"; then
    fail_case "win-x64 unexpectedly succeeded"
else
    assert_contains "$(cat "$T_WORK/err.txt")" "use dist/install.ps1" "windows message" \
        && pass_case "Windows RID is rejected with install.ps1 guidance"
fi

echo "install selftest: $PASSED passed, $FAILED failed"
[ "$FAILED" -eq 0 ]
