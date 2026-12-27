#!/usr/bin/env bash
# tools/install-harbor-ci.sh — build/artifact installer for the Harbor CLI from
# a successful CI release workflow run.
#
# Downloads the Linux x64 release artifact (harbor-linux-x64) from the latest
# successful release.yml run on dev (or --run ID / --artifact-dir), extracts it
# in scratch under /home/nbook/Projects/tmp, verifies Harbor.App.Cli --version
# and --help, backs up an existing install, and swaps the new install into
# <prefix>/lib/harbor with an atomic staged rename plus a deterministic
# <prefix>/bin/harbor shim. The live install is never touched if download or
# verification fails.
#
# Usage:
#   tools/install-harbor-ci.sh [--run ID] [--artifact-dir DIR|ARCHIVE]
#       [--prefix DIR] [--restart | --no-service] [--dry-run]
#
# Options:
#   --run ID             workflow run id (default: latest successful release.yml
#                        on dev)
#   --artifact-dir PATH  pre-downloaded artifact directory (or .tar.gz); skips
#                        gh download
#   --prefix DIR         install prefix (default: $HARBOR_PREFIX or ~/.local);
#                        install dir is DIR/lib/harbor, shim DIR/bin/harbor
#   --restart            restart user systemd unit harbor.service when present
#                        (default: no service mutation; read-only state only)
#   --no-service         never call systemctl
#   --dry-run            resolve, download, verify, and print the plan; change
#                        nothing under the prefix and never stop/start service
#   -h, --help           print this help
#
# Environment:
#   HARBOR_GITHUB_REPO     GitHub repository (default refusedguy/Harbor-Harness)
#   HARBOR_SCRATCH_ROOT    scratch/backup root (default /home/nbook/Projects/tmp)
#   HARBOR_BACKUP_ROOT     backup root (default $HARBOR_SCRATCH_ROOT)
#   HARBOR_SERVICE         user systemd unit (default harbor.service)
#   HARBOR_PREFIX          default install prefix when --prefix is omitted
#   HARBOR_KEEP_SCRATCH=1  keep the download/extract scratch directory
#
# Exit codes: 0 success, 1 failed (prefix restored on rollback), 2 usage error.
set -euo pipefail

REPO="${HARBOR_GITHUB_REPO:-refusedguy/Harbor-Harness}"
WORKFLOW="release.yml"
BRANCH="dev"
ARTIFACT="harbor-linux-x64"
SERVICE="${HARBOR_SERVICE:-harbor.service}"
SCRATCH_ROOT="${HARBOR_SCRATCH_ROOT:-/home/nbook/Projects/tmp}"
SCRATCH_ROOT="${SCRATCH_ROOT%/}"
BACKUP_ROOT="${HARBOR_BACKUP_ROOT:-$SCRATCH_ROOT}"
BACKUP_ROOT="${BACKUP_ROOT%/}"
PREFIX="${HARBOR_PREFIX:-${HOME:-}/.local}"
RUN_ID=""
ARTIFACT_DIR=""
RESTART=0
USE_SERVICE=1
DRY_RUN=0
KEEP_SCRATCH="${HARBOR_KEEP_SCRATCH:-0}"

usage() {
  cat <<'EOF'
install-harbor-ci.sh — install the Harbor CLI from a CI release artifact.

Usage:
  install-harbor-ci.sh [--run ID] [--artifact-dir DIR|ARCHIVE]
      [--prefix DIR] [--restart | --no-service] [--dry-run]

Options:
  --run ID             workflow run id (default: latest successful release.yml on dev)
  --artifact-dir PATH  pre-downloaded artifact directory or .tar.gz (skips gh)
  --prefix DIR         install prefix (default $HARBOR_PREFIX or ~/.local)
  --restart            restart user systemd unit harbor.service when present
  --no-service         never call systemctl
  --dry-run            verify and print the plan without mutating the install
  -h, --help           print this help

Layout: <prefix>/lib/harbor/Harbor.App.Cli and <prefix>/bin/harbor shim.
Backup: <HARBOR_BACKUP_ROOT>/harbor-install-backup-<UTC timestamp>.
Scratch downloads live under HARBOR_SCRATCH_ROOT (default /home/nbook/Projects/tmp).
Exit codes: 0 success, 1 failed (rollback on failure), 2 usage error.
EOF
}

die_usage() {
  echo "install-harbor-ci: $*" >&2
  exit 2
}

die() {
  echo "install-harbor-ci: $*" >&2
  exit 1
}

while [ "$#" -gt 0 ]; do
  case "$1" in
    --run)
      [ "$#" -ge 2 ] || die_usage "--run needs a value"
      RUN_ID="$2"; shift 2 ;;
    --run=*) RUN_ID="${1#--run=}"; shift ;;
    --artifact-dir)
      [ "$#" -ge 2 ] || die_usage "--artifact-dir needs a value"
      ARTIFACT_DIR="$2"; shift 2 ;;
    --artifact-dir=*) ARTIFACT_DIR="${1#--artifact-dir=}"; shift ;;
    --prefix)
      [ "$#" -ge 2 ] || die_usage "--prefix needs a value"
      PREFIX="$2"; shift 2 ;;
    --prefix=*) PREFIX="${1#--prefix=}"; shift ;;
    --restart) RESTART=1; shift ;;
    --no-service) USE_SERVICE=0; shift ;;
    --dry-run) DRY_RUN=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) die_usage "unknown argument '$1' (try --help)" ;;
  esac
done

if [ "$RESTART" = "1" ] && [ "$USE_SERVICE" = "0" ]; then
  die_usage "--restart and --no-service are mutually exclusive"
fi
if [ -n "$RUN_ID" ] && [[ ! "$RUN_ID" =~ ^[0-9]+$ ]]; then
  die_usage "--run expects a numeric workflow run id, got '$RUN_ID'"
fi
if [ -z "$PREFIX" ] || [ "$PREFIX" = "/.local" ]; then
  die "cannot resolve default prefix (HOME is unset); pass --prefix"
fi
case "$PREFIX" in
  "~/"*) PREFIX="$HOME/${PREFIX#\~/}" ;;
esac
PREFIX="$(realpath -m "$PREFIX")"
DEST="$PREFIX/lib/harbor"
SHIM="$PREFIX/bin/harbor"

SCRATCH=""
STAGE_DIR=""
OLD_DIR=""
SHIM_TMP=""
BAK_DIR=""
SWAPPED=0
SHIM_REPLACED=0
SERVICE_STOPPED=0
SERVICE_PRESENT=0
SERVICE_WAS_ACTIVE=0
SUCCESS=0
BACKUP_PATH=""
RUN_URL=""
RUN_SHA=""
RUN_CREATED=""

cleanup() {
  local status=$?
  trap - EXIT INT TERM
  if [ "$status" -ne 0 ] && [ "$SWAPPED" = "1" ]; then
    echo "install-harbor-ci: rolling back to previous install" >&2
    rm -rf "$DEST" 2>/dev/null || true
    if [ -n "$OLD_DIR" ] && [ -d "$OLD_DIR" ]; then
      mv "$OLD_DIR" "$DEST" 2>/dev/null || true
    fi
    if [ "$SHIM_REPLACED" = "1" ] && [ -f "$SCRATCH/old-shim" ]; then
      cp -p "$SCRATCH/old-shim" "$SHIM" 2>/dev/null || true
    elif [ "$SHIM_REPLACED" = "1" ]; then
      rm -f "$SHIM" 2>/dev/null || true
    fi
    if [ "$SERVICE_STOPPED" = "1" ] && [ "$USE_SERVICE" = "1" ]; then
      systemctl --user start "$SERVICE" >/dev/null 2>&1 || true
      SERVICE_STOPPED=0
    fi
  fi
  if [ -n "$OLD_DIR" ] && [ -d "$OLD_DIR" ]; then
    rm -rf "$OLD_DIR" 2>/dev/null || true
  fi
  if [ -n "$STAGE_DIR" ] && [ -d "$STAGE_DIR" ]; then
    rm -rf "$STAGE_DIR" 2>/dev/null || true
  fi
  if [ -n "$SHIM_TMP" ] && [ -e "$SHIM_TMP" ]; then
    rm -f "$SHIM_TMP" 2>/dev/null || true
  fi
  if [ -n "$SCRATCH" ] && [ -d "$SCRATCH" ]; then
    if [ "$status" -eq 0 ] || [ "$KEEP_SCRATCH" != "1" ]; then
      rm -rf "$SCRATCH" 2>/dev/null || true
    else
      echo "install-harbor-ci: kept scratch directory: $SCRATCH" >&2
    fi
  fi
  exit "$status"
}
trap cleanup EXIT INT TERM

mkdir -p "$SCRATCH_ROOT"
SCRATCH="$(mktemp -d "$SCRATCH_ROOT/harbor-ci-install.XXXXXX")"
DOWNLOAD_DIR="$SCRATCH/artifact"
PACKAGE_DIR="$SCRATCH/package"

service_state() {
  if [ "$USE_SERVICE" = "0" ]; then
    printf 'skipped (--no-service)'
    return 0
  fi
  if ! command -v systemctl >/dev/null 2>&1; then
    printf 'unavailable (systemctl not found)'
    return 0
  fi
  if ! systemctl --user cat "$SERVICE" >/dev/null 2>&1; then
    printf 'not installed (%s)' "$SERVICE"
    return 0
  fi
  local state
  state="$(systemctl --user is-active "$SERVICE" 2>/dev/null || true)"
  state="$(printf '%s' "$state" | head -n 1)"
  if [ -z "$state" ]; then state="unknown"; fi
  printf '%s (%s)' "$state" "$SERVICE"
}

if [ -z "$ARTIFACT_DIR" ]; then
  if ! command -v gh >/dev/null 2>&1; then
    die "gh CLI is required to download run artifacts (or pass --artifact-dir)"
  fi
  if [ -z "$RUN_ID" ]; then
    if ! run_row="$(gh run list --repo "$REPO" --workflow "$WORKFLOW" --branch "$BRANCH" --status success --limit 1 --json databaseId,headSha,createdAt,url --jq '.[0] | "\(.databaseId)\t\(.headSha)\t\(.createdAt)\t\(.url)"' 2>&1)"; then
      die "gh run list failed: $run_row"
    fi
    if [ -z "$run_row" ] || [ "$run_row" = "null" ]; then
      die "no successful $WORKFLOW run on branch $BRANCH in $REPO"
    fi
    IFS=$'\t' read -r RUN_ID RUN_SHA RUN_CREATED RUN_URL <<<"$run_row"
  else
    if ! run_row="$(gh run view "$RUN_ID" --repo "$REPO" --json databaseId,headSha,createdAt,url --jq '"\(.databaseId)\t\(.headSha)\t\(.createdAt)\t\(.url)"' 2>&1)"; then
      die "gh run view $RUN_ID failed: $run_row"
    fi
    IFS=$'\t' read -r RUN_ID RUN_SHA RUN_CREATED RUN_URL <<<"$run_row"
  fi
  mkdir -p "$DOWNLOAD_DIR"
  echo "install-harbor-ci: downloading $ARTIFACT from run $RUN_ID ($REPO)" >&2
  if ! gh run download "$RUN_ID" --repo "$REPO" --name "$ARTIFACT" --dir "$DOWNLOAD_DIR"; then
    die "gh run download failed for run $RUN_ID artifact $ARTIFACT"
  fi
  SOURCE_DIR="$DOWNLOAD_DIR"
else
  if [ ! -e "$ARTIFACT_DIR" ]; then
    die "artifact path does not exist: $ARTIFACT_DIR"
  fi
  ARTIFACT_DIR="$(realpath -m "$ARTIFACT_DIR")"
  SOURCE_DIR="$ARTIFACT_DIR"
fi

mkdir -p "$PACKAGE_DIR"
ARCHIVE=""
if [ -f "$SOURCE_DIR" ]; then
  case "$SOURCE_DIR" in
    *.tar.gz|*.tgz) ARCHIVE="$SOURCE_DIR" ;;
    *) die "artifact file must be a .tar.gz archive: $SOURCE_DIR" ;;
  esac
elif [ -d "$SOURCE_DIR" ]; then
  if [ -f "$SOURCE_DIR/Harbor.App.Cli" ]; then
    if ! cp -a "$SOURCE_DIR/." "$PACKAGE_DIR/"; then
      die "failed to copy extracted artifact package: $SOURCE_DIR"
    fi
  else
    if [ -f "$SOURCE_DIR/$ARTIFACT.tar.gz" ]; then
      ARCHIVE="$SOURCE_DIR/$ARTIFACT.tar.gz"
    else
      for candidate in "$SOURCE_DIR"/harbor-linux-*.tar.gz; do
        if [ -f "$candidate" ]; then
          ARCHIVE="$candidate"
          break
        fi
      done
    fi
    if [ -z "$ARCHIVE" ]; then
      die "no $ARTIFACT.tar.gz or extracted Harbor.App.Cli in $SOURCE_DIR"
    fi
  fi
else
  die "unsupported artifact path: $SOURCE_DIR"
fi

if [ -n "$ARCHIVE" ]; then
  if ! tar -xzf "$ARCHIVE" -C "$PACKAGE_DIR"; then
    die "failed to extract $ARCHIVE"
  fi
fi
if [ ! -f "$PACKAGE_DIR/Harbor.App.Cli" ]; then
  die "artifact package has no Harbor.App.Cli"
fi
chmod 755 "$PACKAGE_DIR/Harbor.App.Cli"
if [ -f "$PACKAGE_DIR/install.sh" ]; then
  chmod 755 "$PACKAGE_DIR/install.sh" 2>/dev/null || true
fi

VERSION_OUT=""
if ! VERSION_OUT="$("$PACKAGE_DIR/Harbor.App.Cli" --version 2>&1)"; then
  die "staged Harbor.App.Cli --version failed: $(printf '%s' "$VERSION_OUT" | tail -n 3)"
fi
VERSION_LINE="$(printf '%s\n' "$VERSION_OUT" | grep -E '^Harbor v[0-9]' | tail -n 1 || true)"
if [ -z "$VERSION_LINE" ]; then
  die "staged Harbor.App.Cli --version printed no 'Harbor vX.Y.Z' line: $(printf '%s' "$VERSION_OUT" | tail -n 3)"
fi
if ! "$PACKAGE_DIR/Harbor.App.Cli" --help >/dev/null 2>&1; then
  die "staged Harbor.App.Cli --help failed"
fi
RESOLVED_VERSION="${VERSION_LINE#Harbor }"

STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
if [ -d "$DEST" ]; then
  BACKUP_PATH="$BACKUP_ROOT/harbor-install-backup-$STAMP"
  if [ -e "$BACKUP_PATH" ]; then
    BACKUP_PATH="${BACKUP_PATH}-$$"
  fi
else
  BACKUP_PATH="none (no existing install at $DEST)"
fi

if [ "$DRY_RUN" = "1" ]; then
  echo "mode: dry-run"
  echo "version: $RESOLVED_VERSION ($VERSION_LINE)"
  if [ -n "$RUN_ID" ]; then
    echo "run: $RUN_ID ${RUN_URL:-} (${RUN_SHA:-unknown})"
  else
    echo "run: from --artifact-dir $ARTIFACT_DIR"
  fi
  echo "artifact: ${ARCHIVE:-$SOURCE_DIR}"
  echo "prefix: $PREFIX"
  echo "install-dir: $DEST"
  echo "shim: $SHIM"
  if [ -d "$DEST" ]; then
    echo "backup: $BACKUP_PATH (would back up existing install)"
  else
    echo "backup: $BACKUP_PATH"
  fi
  echo "service: $(service_state)"
  if [ "$RESTART" = "1" ]; then
    echo "service action: would restart $SERVICE if the user unit is present"
  elif [ "$USE_SERVICE" = "0" ]; then
    echo "service action: none (--no-service)"
  else
    echo "service action: none (pass --restart to restart $SERVICE)"
  fi
  echo "dry-run: no files changed under $PREFIX; service untouched"
  SUCCESS=1
  exit 0
fi

# Back up before touching the live install.
if [ -d "$DEST" ]; then
  if ! mkdir -p "$BACKUP_ROOT"; then
    die "cannot create backup root: $BACKUP_ROOT"
  fi
  if ! cp -a "$DEST" "$BACKUP_PATH"; then
    die "failed to back up $DEST to $BACKUP_PATH"
  fi
fi

if [ "$RESTART" = "1" ] && [ "$USE_SERVICE" = "1" ] && command -v systemctl >/dev/null 2>&1; then
  if systemctl --user cat "$SERVICE" >/dev/null 2>&1; then
    SERVICE_PRESENT=1
    if systemctl --user is-active --quiet "$SERVICE" >/dev/null 2>&1; then
      SERVICE_WAS_ACTIVE=1
      echo "install-harbor-ci: stopping $SERVICE"
      if ! systemctl --user stop "$SERVICE"; then
        die "could not stop $SERVICE"
      fi
      SERVICE_STOPPED=1
    fi
  else
    echo "install-harbor-ci: warning: $SERVICE user unit not present; --restart skipped" >&2
  fi
fi

if ! mkdir -p "$PREFIX/lib" "$PREFIX/bin"; then
  die "cannot create install directories under $PREFIX"
fi
STAGE_DIR="$PREFIX/lib/.harbor.new.$$"
OLD_DIR="$PREFIX/lib/.harbor.old.$$"
rm -rf "$STAGE_DIR" "$OLD_DIR"
if ! cp -a "$PACKAGE_DIR" "$STAGE_DIR"; then
  die "failed to stage package under $PREFIX/lib"
fi
if [ -e "$DEST" ]; then
  if ! mv "$DEST" "$OLD_DIR"; then
    die "failed to move existing install aside"
  fi
  SWAPPED=1
fi
if ! mv "$STAGE_DIR" "$DEST"; then
  die "failed to move staged install into place"
fi
STAGE_DIR=""

if [ -f "$SHIM" ]; then
  cp -p "$SHIM" "$SCRATCH/old-shim" 2>/dev/null || true
fi
SHIM_TMP="$PREFIX/bin/.harbor.tmp.$$"
cat > "$SHIM_TMP" <<EOF
#!/bin/sh
# Generated by Harbor tools/install-harbor-ci.sh - do not edit.
exec "$DEST/Harbor.App.Cli" "\$@"
EOF
chmod 755 "$SHIM_TMP"
if ! mv "$SHIM_TMP" "$SHIM"; then
  die "failed to replace $SHIM"
fi
SHIM_TMP=""
SHIM_REPLACED=1

if [ "$RESTART" = "1" ] && [ "$SERVICE_PRESENT" = "1" ] && [ "$SERVICE_WAS_ACTIVE" = "1" ]; then
  echo "install-harbor-ci: starting $SERVICE"
  if ! systemctl --user start "$SERVICE"; then
    die "could not start $SERVICE"
  fi
  SERVICE_STOPPED=0
fi

if [ -n "$OLD_DIR" ] && [ -d "$OLD_DIR" ]; then
  rm -rf "$OLD_DIR" 2>/dev/null || true
fi
OLD_DIR=""
SWAPPED=0
SUCCESS=1

echo "version: $RESOLVED_VERSION ($VERSION_LINE)"
if [ -n "$RUN_ID" ]; then
  echo "run: $RUN_ID ${RUN_URL:-} (${RUN_SHA:-unknown})"
else
  echo "run: from --artifact-dir $ARTIFACT_DIR"
fi
echo "artifact: ${ARCHIVE:-$SOURCE_DIR}"
echo "prefix: $PREFIX"
echo "install-dir: $DEST"
echo "shim: $SHIM"
if [ "$BACKUP_PATH" = "none (no existing install at $DEST)" ]; then
  echo "backup: $BACKUP_PATH"
else
  echo "backup: $BACKUP_PATH"
fi
echo "service: $(service_state)"
if [ "$RESTART" = "1" ] && [ "$SERVICE_PRESENT" = "1" ] && [ "$SERVICE_WAS_ACTIVE" = "1" ]; then
  echo "service action: restarted $SERVICE"
fi
echo "installed: $SHIM"
