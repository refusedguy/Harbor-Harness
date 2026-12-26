#!/usr/bin/env bash
# Install the CI-only toolchain for tools/ui-artifacts capture jobs on Ubuntu.
#
# Installs Xvfb, xdotool, ImageMagick (import), tmux, ncurses-term, DejaVu fonts
# and the pinned Ghostty community package for Ubuntu 24.04/26.04 (amd64/arm64).
# The pin table and sha256 values are the ones tools/acceptance and
# .github/workflows/acceptance.yml use. Run as root (the workflow calls it with
# sudo). Not needed on a developer machine that already has the tools.
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
  echo "install-ci-deps.sh: run as root (sudo bash $0)" >&2
  exit 1
fi

export DEBIAN_FRONTEND=noninteractive

for tool in apt-get curl sha256sum dpkg; do
  command -v "$tool" >/dev/null || { echo "install-ci-deps.sh: missing $tool" >&2; exit 1; }
done

apt-get update -qq
apt-get install -y -qq \
  xvfb xdotool imagemagick tmux ncurses-term \
  fontconfig fonts-dejavu-core curl ca-certificates

if ! command -v ghostty >/dev/null 2>&1; then
  # shellcheck disable=SC1091
  . /etc/os-release
  arch="$(dpkg --print-architecture)"
  case "${VERSION_ID:-unknown}:${arch}" in
    24.04:amd64)
      ghostty_release="1.3.1-0-ppa2"
      deb_name="ghostty_1.3.1-0.ppa2_amd64_24.04.deb"
      deb_sha256="478d440153ef544426418efc7d6d8901715359f452c46be29071901a94b8cd47"
      ;;
    24.04:arm64)
      ghostty_release="1.3.1-0-ppa2"
      deb_name="ghostty_1.3.1-0.ppa2_arm64_24.04.deb"
      deb_sha256="91063815b6ce3d834d59714b4ad0310f744448b6716836d035b3d331d1923363"
      ;;
    26.04:amd64)
      ghostty_release="1.4.0-0-ppa2"
      deb_name="ghostty_1.4.0-0.ppa2_amd64_26.04.deb"
      deb_sha256="2d70bf419494362dffb6463d8ff3ab76c3fd1b0e247ea9b0b0aeda5c2fa4c681"
      ;;
    26.04:arm64)
      ghostty_release="1.4.0-0-ppa2"
      deb_name="ghostty_1.4.0-0.ppa2_arm64_26.04.deb"
      deb_sha256="17c15d4ab6b0d46a84d333609038d1aca59d60a6196027e165f8f66764979922"
      ;;
    *)
      echo "install-ci-deps.sh: no pinned Ghostty package for Ubuntu ${VERSION_ID:-unknown} ${arch}" >&2
      exit 1
      ;;
  esac
  deb="/tmp/${deb_name}"
  echo "install-ci-deps.sh: downloading Ghostty ${ghostty_release} (${deb_name})"
  curl -fsSL -o "$deb" \
    "https://github.com/mkasberg/ghostty-ubuntu/releases/download/${ghostty_release}/${deb_name}"
  echo "${deb_sha256}  ${deb}" | sha256sum -c -
  apt-get install -y "$deb"
  rm -f "$deb"
else
  echo "install-ci-deps.sh: using existing $(ghostty --version 2>&1 | head -1)"
fi

for tool in ghostty xvfb-run xdotool import tmux; do
  command -v "$tool" >/dev/null || { echo "install-ci-deps.sh: $tool missing after install" >&2; exit 1; }
done
ghostty --version
tmux -V
xdotool --version
import -version | head -1
infocmp tmux-256color >/dev/null || { echo "install-ci-deps.sh: tmux-256color terminfo missing" >&2; exit 1; }
