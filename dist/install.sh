#!/bin/sh
# install.sh - install the Harbor CLI from a GitHub Release archive.
#
# One-liner (curl | sh):
#   curl -fsSL https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.sh | sh
#   curl -fsSL https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.sh | sh -s -- --tag v0.4.0
#
# What it does: downloads the NativeAOT archive published by the release
# workflow (harbor-<rid>.tar.gz with Harbor.App.Cli and providers/ beside it),
# verifies it against the release's SHA256SUMS.txt, and installs it into
# $PREFIX/lib/harbor plus a $PREFIX/bin/harbor shim (default PREFIX=/usr/local).
# No .NET runtime is needed.
#
# Options:
#   --tag TAG       release tag, e.g. v0.4.0 (default: latest release)
#   --repo OWNER/NAME
#                   GitHub repo (default: refusedguy/Harbor-Harness)
#   --rid RID       runtime id, e.g. linux-x64 (default: auto-detected;
#                   published archives: linux-x64, osx-arm64, osx-x64)
#   --prefix DIR    install prefix (default: $PREFIX or /usr/local;
#                   use --prefix ~/.local for a rootless install)
#   --no-checksum   skip SHA256SUMS.txt verification (not recommended)
#   -h, --help      print this help and exit
#
# Requirements: curl or wget, tar, sh, and sha256sum, shasum, or openssl.
set -eu

REPO="${HARBOR_REPO:-refusedguy/Harbor-Harness}"
TAG="${HARBOR_TAG:-}"
RID="${HARBOR_RID:-}"
PREFIX="${PREFIX:-/usr/local}"
VERIFY=1

usage() {
    cat <<'EOF'
install.sh - install the Harbor CLI from a GitHub Release archive.

Usage:
  install.sh [options]

Options:
  --tag TAG       release tag, e.g. v0.4.0 (default: latest release)
  --repo OWNER/NAME
                  GitHub repo (default: refusedguy/Harbor-Harness)
  --rid RID       runtime id, e.g. linux-x64 (default: auto-detected;
                  published archives: linux-x64, osx-arm64, osx-x64)
  --prefix DIR    install prefix (default: $PREFIX or /usr/local;
                  use --prefix ~/.local for a rootless install)
  --no-checksum   skip SHA256SUMS.txt verification (not recommended)
  -h, --help      print this help and exit

Installs into $PREFIX/lib/harbor plus a $PREFIX/bin/harbor shim.
Requires curl or wget, tar, sh, and sha256sum, shasum, or openssl.
EOF
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --tag) TAG="$2"; shift 2 ;;
        --tag=*) TAG="${1#--tag=}"; shift ;;
        --repo) REPO="$2"; shift 2 ;;
        --repo=*) REPO="${1#--repo=}"; shift ;;
        --rid) RID="$2"; shift 2 ;;
        --rid=*) RID="${1#--rid=}"; shift ;;
        --prefix) PREFIX="$2"; shift 2 ;;
        --prefix=*) PREFIX="${1#--prefix=}"; shift ;;
        --no-checksum) VERIFY=0; shift ;;
        -h|--help) usage; exit 0 ;;
        *) echo "install.sh: unknown argument '$1' (try --help)" >&2; exit 2 ;;
    esac
done

if [ -z "$RID" ]; then
    OS="$(uname -s)"
    ARCH="$(uname -m)"
    case "$OS" in
        Linux) RID="linux" ;;
        Darwin) RID="osx" ;;
        *) echo "install.sh: unsupported OS '$OS' (published archives target Linux and macOS; override with --rid)" >&2; exit 2 ;;
    esac
    case "$ARCH" in
        x86_64|amd64) RID="$RID-x64" ;;
        arm64|aarch64) RID="$RID-arm64" ;;
        *) echo "install.sh: unsupported architecture '$ARCH' (override with --rid)" >&2; exit 2 ;;
    esac
fi

case "$RID" in
    win-*)
        echo "install.sh: Windows archives are .zip files; use dist/install.ps1 (PowerShell) or extract harbor-${RID}.zip and keep providers/ beside Harbor.App.Cli.exe." >&2
        exit 2
        ;;
esac

ASSET="harbor-${RID}.tar.gz"
if [ -n "$TAG" ]; then
    BASE_URL="https://github.com/${REPO}/releases/download/${TAG}"
else
    BASE_URL="https://github.com/${REPO}/releases/latest/download"
fi
ASSET_URL="${BASE_URL}/${ASSET}"
SUMS_URL="${BASE_URL}/SHA256SUMS.txt"

download() {
    url="$1"
    dest="$2"
    if command -v curl >/dev/null 2>&1; then
        curl -fsSL -o "$dest" "$url"
    elif command -v wget >/dev/null 2>&1; then
        wget -qO "$dest" "$url"
    else
        echo "install.sh: need curl or wget on PATH" >&2
        return 1
    fi
}

compute_sha256() {
    file="$1"
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$file" | awk '{print $1}'
    elif command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$file" | awk '{print $1}'
    elif command -v openssl >/dev/null 2>&1; then
        openssl dgst -sha256 "$file" | awk '{print $NF}'
    else
        echo "install.sh: no SHA-256 tool found (need sha256sum, shasum, or openssl)" >&2
        return 1
    fi
}

echo "harbor install: ${REPO} ${TAG:-latest} ${ASSET}"
echo "harbor install: ${ASSET_URL}"

TMP="$(mktemp -d)"
DEST_DIR="$PREFIX/lib/harbor"
STAGE_DIR="$PREFIX/lib/harbor.new.$$"
OLD_DIR="$PREFIX/lib/harbor.old.$$"
SHIM_PATH="$PREFIX/bin/harbor"
SHIM_TMP="$PREFIX/bin/.harbor.tmp.$$"
ROLLBACK=0
cleanup() {
    status=$?
    trap - 0 1 2 15
    rm -rf "$TMP" "$STAGE_DIR" "$SHIM_TMP" 2>/dev/null || true
    if [ "${ROLLBACK:-0}" -eq 1 ] && [ -d "$OLD_DIR" ]; then
        rm -rf "$DEST_DIR" 2>/dev/null || true
        mv "$OLD_DIR" "$DEST_DIR" 2>/dev/null || true
    fi
    if [ -d "$OLD_DIR" ]; then
        rm -rf "$OLD_DIR" 2>/dev/null || true
    fi
    exit "$status"
}
trap cleanup 0
trap 'exit 1' 1
trap 'exit 2' 2
trap 'exit 15' 15

if ! download "$ASSET_URL" "$TMP/harbor.tar.gz"; then
    echo "install.sh: could not download ${ASSET_URL}" >&2
    exit 1
fi

if [ "$VERIFY" -eq 1 ]; then
    echo "harbor install: verifying ${ASSET} against SHA256SUMS.txt"
    if ! download "$SUMS_URL" "$TMP/SHA256SUMS.txt"; then
        echo "install.sh: could not download ${SUMS_URL}; refusing to install unverified (pass --no-checksum to skip)" >&2
        exit 1
    fi

    EXPECTED="$(awk -v f="$ASSET" '$2 == f || $2 == "*" f { print $1; exit }' "$TMP/SHA256SUMS.txt")"
    if [ -z "$EXPECTED" ]; then
        echo "install.sh: ${ASSET} is not listed in SHA256SUMS.txt; refusing to install unverified (pass --no-checksum to skip)" >&2
        exit 1
    fi

    ACTUAL="$(compute_sha256 "$TMP/harbor.tar.gz")"
    EXPECTED="$(printf '%s' "$EXPECTED" | tr 'A-F' 'a-f')"
    ACTUAL="$(printf '%s' "$ACTUAL" | tr 'A-F' 'a-f')"
    if [ "$EXPECTED" != "$ACTUAL" ]; then
        echo "install.sh: checksum mismatch for ${ASSET}" >&2
        echo "  expected: $EXPECTED" >&2
        echo "  actual:   $ACTUAL" >&2
        exit 1
    fi
    echo "harbor install: checksum ok"
else
    echo "harbor install: warning: skipping checksum verification (--no-checksum)" >&2
fi

command -v tar >/dev/null 2>&1 || { echo "install.sh: need tar on PATH" >&2; exit 1; }

mkdir -p "$PREFIX/lib" "$PREFIX/bin"
rm -rf "$STAGE_DIR" "$OLD_DIR"
mkdir -p "$STAGE_DIR"
tar -xzf "$TMP/harbor.tar.gz" -C "$STAGE_DIR"

if [ ! -f "$STAGE_DIR/Harbor.App.Cli" ]; then
    echo "install.sh: archive ${ASSET} does not contain Harbor.App.Cli" >&2
    exit 1
fi

chmod 755 "$STAGE_DIR/Harbor.App.Cli"

if [ -e "$DEST_DIR" ]; then
    mv "$DEST_DIR" "$OLD_DIR"
    ROLLBACK=1
fi

if ! mv "$STAGE_DIR" "$DEST_DIR"; then
    echo "install.sh: failed to move staged install into place" >&2
    exit 1
fi

cat > "$SHIM_TMP" <<EOF
#!/bin/sh
# Generated by Harbor dist/install.sh - do not edit.
exec "$DEST_DIR/Harbor.App.Cli" "\$@"
EOF
chmod 755 "$SHIM_TMP"

if ! mv "$SHIM_TMP" "$SHIM_PATH"; then
    echo "install.sh: failed to replace $SHIM_PATH" >&2
    exit 1
fi

ROLLBACK=0
rm -rf "$OLD_DIR" 2>/dev/null || true

echo "harbor install: done: $SHIM_PATH"
"$SHIM_PATH" --version || echo "harbor install: warning: smoke run failed" >&2
