#!/bin/sh
# install.sh - install, update, or uninstall the Harbor CLI.
#
# Modes:
#   (default)       install a GitHub Release archive into $PREFIX/lib/harbor
#                   plus a $PREFIX/bin/harbor shim (default PREFIX=/usr/local).
#   --update        update an existing install in place: detect the install,
#                   download into a temp dir, verify SHA256SUMS.txt, stage,
#                   stop the active user systemd unit harbor.service when
#                   present, stop running Harbor.App.Cli processes (preserving
#                   the caller), move the old install aside, swap the new one
#                   in, rewrite the shim, smoke-test, start the service again,
#                   and roll back on any failure.
#   --uninstall     remove the installed binary directory, the owned shim and
#                   the owned harbor.service user unit. User config (~/.harbor)
#                   stays unless --purge is given.
#
# Options:
#   --tag TAG          release tag, e.g. v0.9.2 (default: latest release)
#   --repo OWNER/NAME  GitHub repo (default: refusedguy/Harbor-Harness)
#   --rid RID          runtime id (default: auto-detected; published archives:
#                      linux-x64, osx-arm64, osx-x64)
#   --prefix DIR       install prefix (default: $PREFIX or /usr/local; update
#                      and uninstall auto-detect ~/.local then /usr/local when
#                      no prefix is given)
#   --install-dir DIR  exact install directory (overrides --prefix/lib/harbor)
#   --asset-url URL    exact archive URL (overrides --tag/--repo/--base-url)
#   --sums-url URL     exact SHA256SUMS.txt URL
#   --base-url URL     directory holding harbor-<rid>.tar.gz and SHA256SUMS.txt
#   --service NAME     user systemd unit (default: harbor.service)
#   --no-service       never call systemctl (install/update/uninstall)
#   --preserve-pid PID do not stop this process during --update
#   --purge            with --uninstall, also remove ~/.harbor (or $HARBOR_HOME)
#   --no-checksum      skip SHA256SUMS.txt verification (not recommended)
#   -h, --help         print this help and exit
#
# Environment: HARBOR_REPO, HARBOR_TAG, HARBOR_RID, HARBOR_INSTALL_DIR,
#   HARBOR_UPDATE_BASE_URL, HARBOR_SERVICE, HARBOR_UPDATE_PRESERVE_PID,
#   HARBOR_HOME, PREFIX.
#
# Requirements: curl or wget, tar, sh, and sha256sum, shasum, or openssl.
# Exit codes: 0 success, 1 failure (rolled back), 2 usage error.
set -eu

REPO="${HARBOR_REPO:-refusedguy/Harbor-Harness}"
TAG="${HARBOR_TAG:-}"
RID="${HARBOR_RID:-}"
PREFIX="${PREFIX:-}"
PREFIX_SET=0
if [ -n "$PREFIX" ]; then PREFIX_SET=1; fi
INSTALL_DIR_ARG="${HARBOR_INSTALL_DIR:-}"
SERVICE="${HARBOR_SERVICE:-harbor.service}"
USE_SERVICE=1
VERIFY=1
PRESERVE_PID="${HARBOR_UPDATE_PRESERVE_PID:-}"
BASE_URL="${HARBOR_UPDATE_BASE_URL:-}"
ASSET_URL_OVERRIDE=""
SUMS_URL_OVERRIDE=""
MODE="install"
MODE_SET=0
PURGE=0

usage() {
    cat <<'EOF'
install.sh - install, update, or uninstall the Harbor CLI.

Usage:
  install.sh [options]                 install (default)
  install.sh --update [options]        update an existing install in place
  install.sh --uninstall [options]     remove install, shim and owned user unit
  install.sh --uninstall --purge       also remove ~/.harbor (or $HARBOR_HOME)

Options:
  --tag TAG          release tag, e.g. v0.9.2 (default: latest release)
  --repo OWNER/NAME  GitHub repo (default: refusedguy/Harbor-Harness)
  --rid RID          runtime id (default: auto-detected)
  --prefix DIR       install prefix (default: $PREFIX or /usr/local for
                     install; update/uninstall auto-detect ~/.local then
                     /usr/local when omitted)
  --install-dir DIR  exact install directory
  --asset-url URL    exact archive URL (overrides --tag/--repo/--base-url)
  --sums-url URL     exact SHA256SUMS.txt URL
  --base-url URL     directory holding the archive and SHA256SUMS.txt
  --service NAME     user systemd unit (default: harbor.service)
  --no-service       never call systemctl
  --preserve-pid PID do not stop this process during --update
  --purge            with --uninstall, also remove ~/.harbor
  --no-checksum      skip SHA256SUMS.txt verification (not recommended)
  -h, --help         print this help and exit

Install and update: $PREFIX/lib/harbor plus a $PREFIX/bin/harbor shim.
Requires curl or wget, tar, sh, and sha256sum, shasum, or openssl.
EOF
}

set_mode() {
    if [ "$MODE_SET" -eq 1 ] && [ "$MODE" != "$1" ]; then
        echo "install.sh: choose only one of --update or --uninstall" >&2
        exit 2
    fi
    MODE="$1"
    MODE_SET=1
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --install) set_mode install; shift ;;
        --update) set_mode update; shift ;;
        --uninstall) set_mode uninstall; shift ;;
        --tag) TAG="$2"; shift 2 ;;
        --tag=*) TAG="${1#--tag=}"; shift ;;
        --repo) REPO="$2"; shift 2 ;;
        --repo=*) REPO="${1#--repo=}"; shift ;;
        --rid) RID="$2"; shift 2 ;;
        --rid=*) RID="${1#--rid=}"; shift ;;
        --prefix) PREFIX="$2"; PREFIX_SET=1; shift 2 ;;
        --prefix=*) PREFIX="${1#--prefix=}"; PREFIX_SET=1; shift ;;
        --install-dir) INSTALL_DIR_ARG="$2"; shift 2 ;;
        --install-dir=*) INSTALL_DIR_ARG="${1#--install-dir=}"; shift ;;
        --asset-url) ASSET_URL_OVERRIDE="$2"; shift 2 ;;
        --asset-url=*) ASSET_URL_OVERRIDE="${1#--asset-url=}"; shift ;;
        --sums-url) SUMS_URL_OVERRIDE="$2"; shift 2 ;;
        --sums-url=*) SUMS_URL_OVERRIDE="${1#--sums-url=}"; shift ;;
        --base-url) BASE_URL="$2"; shift 2 ;;
        --base-url=*) BASE_URL="${1#--base-url=}"; shift ;;
        --service) SERVICE="$2"; shift 2 ;;
        --service=*) SERVICE="${1#--service=}"; shift ;;
        --no-service) USE_SERVICE=0; shift ;;
        --preserve-pid) PRESERVE_PID="$2"; shift 2 ;;
        --preserve-pid=*) PRESERVE_PID="${1#--preserve-pid=}"; shift ;;
        --purge) PURGE=1; shift ;;
        --no-checksum) VERIFY=0; shift ;;
        -h|--help) usage; exit 0 ;;
        *) echo "install.sh: unknown argument '$1' (try --help)" >&2; exit 2 ;;
    esac
done

fail() {
    echo "harbor ${MODE}: $*" >&2
    exit 1
}

normalize_dir() {
    case "$1" in
        /*) printf '%s\n' "${1%/}" ;;
        *) printf '%s\n' "$(pwd)/${1%/}" ;;
    esac
}

# Resolve the install directory and prefix.
if [ -n "$INSTALL_DIR_ARG" ]; then
    DEST_DIR="$(normalize_dir "$INSTALL_DIR_ARG")"
    DEST_PARENT="$(dirname "$DEST_DIR")"
    if [ "$PREFIX_SET" -eq 0 ] && [ "$(basename "$DEST_PARENT")" = "lib" ]; then
        PREFIX="$(dirname "$DEST_PARENT")"
    fi
elif [ "$MODE" = "install" ]; then
    if [ "$PREFIX_SET" -eq 0 ]; then PREFIX="/usr/local"; fi
    PREFIX="$(normalize_dir "$PREFIX")"
    DEST_DIR="$PREFIX/lib/harbor"
    DEST_PARENT="$PREFIX/lib"
else
    if [ "$PREFIX_SET" -eq 0 ]; then
        if [ -f "$HOME/.local/lib/harbor/Harbor.App.Cli" ]; then
            PREFIX="$HOME/.local"
        elif [ -f "/usr/local/lib/harbor/Harbor.App.Cli" ]; then
            PREFIX="/usr/local"
        else
            echo "install.sh: cannot locate an existing Harbor install; pass --prefix or --install-dir" >&2
            exit 2
        fi
        PREFIX_SET=1
    fi
    PREFIX="$(normalize_dir "$PREFIX")"
    DEST_DIR="$PREFIX/lib/harbor"
    DEST_PARENT="$PREFIX/lib"
fi
if [ "$PREFIX_SET" -eq 0 ]; then
    PREFIX="$(dirname "$DEST_PARENT")"
fi
SHIM_PATH="$PREFIX/bin/harbor"

XDG_CONFIG_ROOT="${XDG_CONFIG_HOME:-$HOME/.config}"
USER_UNIT_DIR="$XDG_CONFIG_ROOT/systemd/user"
USER_UNIT_FILE="$USER_UNIT_DIR/$SERVICE"
HOME_UNIT_FILE="$HOME/.config/systemd/user/$SERVICE"
PREFIX_UNIT_FILE="$PREFIX/lib/systemd/user/$SERVICE"

service_present() {
    [ "$USE_SERVICE" -eq 1 ] || return 1
    command -v systemctl >/dev/null 2>&1 || return 1
    systemctl --user cat "$SERVICE" >/dev/null 2>&1
}

stop_service_if_active() {
    if ! service_present; then
        return 0
    fi
    if systemctl --user is-active --quiet "$SERVICE" >/dev/null 2>&1; then
        echo "harbor ${MODE}: stopping ${SERVICE}"
        systemctl --user stop "$SERVICE" || fail "could not stop ${SERVICE}"
        WAS_ACTIVE=1
        SERVICE_STOPPED=1
    fi
}

start_service_if_stopped() {
    if [ "$SERVICE_PRESENT" -eq 1 ] && [ "$WAS_ACTIVE" -eq 1 ]; then
        echo "harbor ${MODE}: starting ${SERVICE}"
        if ! systemctl --user start "$SERVICE"; then
            fail "could not start ${SERVICE}"
        fi
        SERVICE_STOPPED=0
    fi
}

list_app_pids() {
    command -v ps >/dev/null 2>&1 || return 0
    ps -eo pid=,args= 2>/dev/null | while read -r _pid _args; do
        case "$_pid" in
            ''|*[!0-9]*) continue ;;
        esac
        [ "$_pid" = "$$" ] && continue
        [ "$_pid" = "$PPID" ] && continue
        if [ -n "$PRESERVE_PID" ] && [ "$_pid" = "$PRESERVE_PID" ]; then
            continue
        fi
        case "$_args" in
            *"${DEST_DIR}/Harbor.App.Cli"*|*"${DEST_DIR}/Harbor.App.Cli.exe"*)
                echo "$_pid"
                ;;
        esac
    done
}

stop_app_processes() {
    _pids="$(list_app_pids)"
    if [ -z "$_pids" ]; then
        return 0
    fi
    echo "harbor ${MODE}: stopping running Harbor.App.Cli process(es): $(echo $_pids)"
    for _pid in $_pids; do
        kill -TERM "$_pid" 2>/dev/null || true
    done
    _i=0
    while [ "$_i" -lt 20 ]; do
        _alive=""
        for _pid in $_pids; do
            if kill -0 "$_pid" 2>/dev/null; then
                _alive="$_alive $_pid"
            fi
        done
        if [ -z "$_alive" ]; then
            break
        fi
        sleep 0.1 2>/dev/null || sleep 1
        _i=$((_i + 1))
    done
    for _pid in $_pids; do
        if kill -0 "$_pid" 2>/dev/null; then
            kill -KILL "$_pid" 2>/dev/null || true
        fi
    done
    return 0
}

unit_is_owned() {
    _unit="$1"
    [ -f "$_unit" ] || return 1
    if grep -qE 'Generated by Harbor|Harbor\.App\.Cli|/usr/bin/env harbor|harbor serve' "$_unit" 2>/dev/null; then
        return 0
    fi
    return 1
}

do_uninstall() {
    if [ -d "$DEST_DIR" ] || [ -e "$SHIM_PATH" ]; then
        :
    else
        echo "harbor uninstall: nothing to remove at $DEST_DIR" >&2
        exit 1
    fi

    if service_present; then
        SERVICE_PRESENT=1
        if systemctl --user is-active --quiet "$SERVICE" >/dev/null 2>&1; then
            echo "harbor uninstall: stopping ${SERVICE}"
            systemctl --user stop "$SERVICE" || fail "could not stop ${SERVICE}"
        fi
        systemctl --user disable "$SERVICE" >/dev/null 2>&1 || true
    fi

    stop_app_processes

    _removed_unit=0
    for _unit in "$USER_UNIT_FILE" "$HOME_UNIT_FILE" "$PREFIX_UNIT_FILE"; do
        [ -e "$_unit" ] || continue
        if [ "$_unit" = "$PREFIX_UNIT_FILE" ] || unit_is_owned "$_unit"; then
            if rm -f "$_unit" 2>/dev/null; then
                echo "harbor uninstall: removed $(basename "$_unit") unit at $_unit"
                _removed_unit=1
            else
                echo "harbor uninstall: could not remove $_unit" >&2
            fi
        else
            echo "harbor uninstall: left $_unit (not recognized as Harbor-owned)" >&2
        fi
    done
    if [ "$_removed_unit" -eq 1 ] && [ "$USE_SERVICE" -eq 1 ] && command -v systemctl >/dev/null 2>&1; then
        systemctl --user daemon-reload >/dev/null 2>&1 || true
    fi

    if [ -e "$SHIM_PATH" ]; then
        if [ -f "$SHIM_PATH" ] && grep -q 'Harbor\.App\.Cli' "$SHIM_PATH" 2>/dev/null; then
            rm -f "$SHIM_PATH" || fail "could not remove $SHIM_PATH"
            echo "harbor uninstall: removed shim $SHIM_PATH"
        else
            echo "harbor uninstall: left $SHIM_PATH (not recognized as the Harbor shim)" >&2
        fi
    fi

    if [ -d "$DEST_DIR" ]; then
        rm -rf "$DEST_DIR" || fail "could not remove $DEST_DIR"
        echo "harbor uninstall: removed $DEST_DIR"
    fi

    HARBOR_CONFIG_DIR="${HARBOR_HOME:-$HOME/.harbor}"
    if [ "$PURGE" -eq 1 ]; then
        if [ -d "$HARBOR_CONFIG_DIR" ]; then
            rm -rf "$HARBOR_CONFIG_DIR" || fail "could not remove $HARBOR_CONFIG_DIR"
            echo "harbor uninstall: purged $HARBOR_CONFIG_DIR"
        fi
    else
        echo "harbor uninstall: kept user config at $HARBOR_CONFIG_DIR (use --purge to remove it)"
    fi
    echo "harbor uninstall: done"
    exit 0
}

# ── shared state for install/update ─────────────────────────────────────────
TMP=""
STAGE_DIR=""
OLD_DIR=""
SHIM_TMP=""
LOCK_DIR=""
ROLLBACK=0
SWAPPED=0
SUCCESS=0
SERVICE_PRESENT=0
WAS_ACTIVE=0
SERVICE_STOPPED=0

cleanup() {
    _status=$?
    trap - 0 1 2 15
    if [ "$SUCCESS" -eq 0 ] && [ "$SWAPPED" -eq 1 ] && [ -n "$OLD_DIR" ] && [ -d "$OLD_DIR" ]; then
        echo "harbor ${MODE}: rolling back to previous install" >&2
        rm -rf "$DEST_DIR" 2>/dev/null || true
        mv "$OLD_DIR" "$DEST_DIR" 2>/dev/null || true
        SWAPPED=0
        if [ "$SERVICE_STOPPED" -eq 1 ]; then
            systemctl --user start "$SERVICE" >/dev/null 2>&1 || true
            SERVICE_STOPPED=0
        fi
    fi
    if [ -n "$TMP" ] && [ -d "$TMP" ]; then rm -rf "$TMP" 2>/dev/null || true; fi
    if [ -n "$STAGE_DIR" ] && [ -d "$STAGE_DIR" ]; then rm -rf "$STAGE_DIR" 2>/dev/null || true; fi
    if [ -n "$SHIM_TMP" ] && [ -e "$SHIM_TMP" ]; then rm -f "$SHIM_TMP" 2>/dev/null || true; fi
    if [ "$SWAPPED" -eq 0 ] && [ -n "$OLD_DIR" ] && [ -d "$OLD_DIR" ]; then
        rm -rf "$OLD_DIR" 2>/dev/null || true
    fi
    if [ -n "$LOCK_DIR" ] && [ -d "$LOCK_DIR" ]; then
        rmdir "$LOCK_DIR" 2>/dev/null || true
    fi
    exit "$_status"
}

if [ "$MODE" = "uninstall" ]; then
    do_uninstall
fi

trap cleanup 0
trap 'exit 1' 1
trap 'exit 2' 2
trap 'exit 15' 15

if [ "$MODE" = "update" ]; then
    if [ ! -d "$DEST_DIR" ]; then
        fail "install directory '$DEST_DIR' does not exist"
    fi
    if [ ! -f "$DEST_DIR/Harbor.App.Cli" ]; then
        fail "install directory '$DEST_DIR' has no Harbor.App.Cli"
    fi
fi

if [ -z "$RID" ]; then
    OS_NAME="$(uname -s)"
    ARCH_NAME="$(uname -m)"
    case "$OS_NAME" in
        Linux) RID_OS="linux" ;;
        Darwin) RID_OS="osx" ;;
        *) echo "install.sh: unsupported OS '$OS_NAME' (published archives target Linux and macOS; override with --rid)" >&2; exit 2 ;;
    esac
    case "$ARCH_NAME" in
        x86_64|amd64) RID_ARCH="x64" ;;
        arm64|aarch64) RID_ARCH="arm64" ;;
        *) echo "install.sh: unsupported architecture '$ARCH_NAME' (override with --rid)" >&2; exit 2 ;;
    esac
    RID="${RID_OS}-${RID_ARCH}"
fi

case "$RID" in
    win-*|windows-*)
        echo "install.sh: Windows archives are .zip files; use dist/install.ps1 (PowerShell) or extract harbor-${RID}.zip and keep providers/ beside Harbor.App.Cli.exe." >&2
        exit 2
        ;;
esac

ASSET="harbor-${RID}.tar.gz"
if [ -n "$ASSET_URL_OVERRIDE" ]; then
    ASSET_URL="$ASSET_URL_OVERRIDE"
elif [ -n "$BASE_URL" ]; then
    ASSET_URL="${BASE_URL%/}/${ASSET}"
elif [ -n "$TAG" ]; then
    ASSET_URL="https://github.com/${REPO}/releases/download/${TAG}/${ASSET}"
else
    ASSET_URL="https://github.com/${REPO}/releases/latest/download/${ASSET}"
fi
if [ -n "$SUMS_URL_OVERRIDE" ]; then
    SUMS_URL="$SUMS_URL_OVERRIDE"
elif [ -n "$BASE_URL" ]; then
    SUMS_URL="${BASE_URL%/}/SHA256SUMS.txt"
elif [ -n "$TAG" ]; then
    SUMS_URL="https://github.com/${REPO}/releases/download/${TAG}/SHA256SUMS.txt"
else
    SUMS_URL="https://github.com/${REPO}/releases/latest/download/SHA256SUMS.txt"
fi

download() {
    _url="$1"
    _dest="$2"
    if command -v curl >/dev/null 2>&1; then
        curl -fsSL --max-time 60 -o "$_dest" "$_url"
    elif command -v wget >/dev/null 2>&1; then
        wget -qO "$_dest" "$_url"
    else
        echo "harbor ${MODE}: need curl or wget on PATH" >&2
        return 1
    fi
}

compute_sha256() {
    _file="$1"
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$_file" | awk '{print $1}'
    elif command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$_file" | awk '{print $1}'
    elif command -v openssl >/dev/null 2>&1; then
        openssl dgst -sha256 "$_file" | awk '{print $NF}'
    else
        echo "harbor ${MODE}: no SHA-256 tool found (need sha256sum, shasum, or openssl)" >&2
        return 1
    fi
}

echo "harbor ${MODE}: ${REPO} ${TAG:-latest} ${ASSET}"
echo "harbor ${MODE}: ${ASSET_URL}"

if ! TMP="$(mktemp -d "${TMPDIR:-/tmp}/harbor-install.XXXXXX")"; then
    fail "could not create a temporary directory"
fi

if [ "$MODE" = "update" ]; then
    LOCK_DIR="${DEST_DIR}.update-lock"
    if ! mkdir "$LOCK_DIR" 2>/dev/null; then
        LOCK_DIR=""
        fail "another update is already running (lock exists: ${DEST_DIR}.update-lock)"
    fi
fi

if ! download "$ASSET_URL" "$TMP/harbor.tar.gz"; then
    fail "could not download ${ASSET_URL}"
fi

if [ "$VERIFY" -eq 1 ]; then
    echo "harbor ${MODE}: verifying ${ASSET} against SHA256SUMS.txt"
    if ! download "$SUMS_URL" "$TMP/SHA256SUMS.txt"; then
        fail "could not download ${SUMS_URL}; refusing to install unverified (pass --no-checksum to skip)"
    fi
    EXPECTED="$(awk -v f="$ASSET" '$2 == f || $2 == "*" f { print $1; exit }' "$TMP/SHA256SUMS.txt")"
    if [ -z "$EXPECTED" ]; then
        fail "${ASSET} is not listed in SHA256SUMS.txt; refusing to install unverified (pass --no-checksum to skip)"
    fi
    ACTUAL="$(compute_sha256 "$TMP/harbor.tar.gz")" || fail "could not compute SHA-256 for ${ASSET}"
    EXPECTED="$(printf '%s' "$EXPECTED" | tr 'A-F' 'a-f')"
    ACTUAL="$(printf '%s' "$ACTUAL" | tr 'A-F' 'a-f')"
    if [ "$EXPECTED" != "$ACTUAL" ]; then
        echo "harbor ${MODE}: checksum mismatch for ${ASSET}" >&2
        echo "  expected: ${EXPECTED}" >&2
        echo "  actual:   ${ACTUAL}" >&2
        exit 1
    fi
    echo "harbor ${MODE}: checksum ok"
else
    echo "harbor ${MODE}: warning: skipping checksum verification (--no-checksum)" >&2
fi

command -v tar >/dev/null 2>&1 || fail "need tar on PATH"

mkdir -p "$DEST_PARENT" "$PREFIX/bin"
STAGE_DIR="$DEST_PARENT/.harbor.new.$$"
OLD_DIR="$DEST_PARENT/.harbor.old.$$"
rm -rf "$STAGE_DIR" "$OLD_DIR"
mkdir -p "$STAGE_DIR"
if ! tar -xzf "$TMP/harbor.tar.gz" -C "$STAGE_DIR"; then
    fail "could not extract ${ASSET}"
fi
if [ ! -f "$STAGE_DIR/Harbor.App.Cli" ]; then
    fail "archive ${ASSET} does not contain Harbor.App.Cli"
fi
chmod 755 "$STAGE_DIR/Harbor.App.Cli"
if [ -f "$0" ]; then
    cp "$0" "$STAGE_DIR/install.sh" 2>/dev/null && chmod 755 "$STAGE_DIR/install.sh" || true
fi

if [ "$MODE" = "update" ]; then
    if ! "$STAGE_DIR/Harbor.App.Cli" --version >/dev/null 2>&1; then
        fail "staged Harbor.App.Cli failed its --version smoke run"
    fi
    if service_present; then
        SERVICE_PRESENT=1
    fi
    stop_service_if_active
    stop_app_processes
fi

if [ -e "$DEST_DIR" ]; then
    if ! mv "$DEST_DIR" "$OLD_DIR"; then
        fail "failed to move the existing install aside"
    fi
    SWAPPED=1
    ROLLBACK=1
fi
if ! mv "$STAGE_DIR" "$DEST_DIR"; then
    fail "failed to move staged install into place"
fi
if [ "$MODE" = "update" ]; then
    if ! "$DEST_DIR/Harbor.App.Cli" --version >/dev/null 2>&1; then
        fail "installed Harbor.App.Cli failed its --version smoke run"
    fi
fi

SHIM_TMP="$PREFIX/bin/.harbor.tmp.$$"
cat > "$SHIM_TMP" <<EOF
#!/bin/sh
# Generated by Harbor dist/install.sh - do not edit.
exec "$DEST_DIR/Harbor.App.Cli" "\$@"
EOF
chmod 755 "$SHIM_TMP"
if ! mv "$SHIM_TMP" "$SHIM_PATH"; then
    fail "failed to replace $SHIM_PATH"
fi

if [ "$MODE" = "update" ]; then
    start_service_if_stopped
fi

SWAPPED=0
SUCCESS=1
ROLLBACK=0
if [ -n "$LOCK_DIR" ] && [ -d "$LOCK_DIR" ]; then
    rmdir "$LOCK_DIR" 2>/dev/null || true
    LOCK_DIR=""
fi
rm -rf "$OLD_DIR" 2>/dev/null || true

echo "harbor ${MODE}: done: $SHIM_PATH"
if [ "$MODE" = "update" ] && [ "$SERVICE_PRESENT" -eq 1 ] && [ "$WAS_ACTIVE" -eq 1 ]; then
    echo "harbor ${MODE}: ${SERVICE} restarted"
fi
if [ "$MODE" = "install" ]; then
    "$SHIM_PATH" --version || echo "harbor install: warning: smoke run failed" >&2
fi
