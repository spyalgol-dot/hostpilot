#!/bin/sh
# Puts HostPilot on a Linux computer, for the user who runs this. No sudo, nothing outside your home folder.
#   curl -fsSL https://github.com/spyalgol-dot/hostpilot/releases/latest/download/install.sh | sh
set -eu

fail() { echo "$1" >&2; exit 1; }

[ "$(uname -s)" = Linux ] || fail "This is for Linux. On Windows, download HostPilot-Setup.exe instead."
[ "$(id -u)" != 0 ] || fail "Run this as yourself, without sudo: your servers shouldn't run as root."
case "$(uname -m)" in
  x86_64 | amd64) arch=x64 ;;
  aarch64 | arm64) arch=arm64 ;;
  *) fail "HostPilot needs a 64-bit Intel, AMD or ARM processor. This one is $(uname -m)." ;;
esac
command -v curl >/dev/null || fail "This needs curl. Install it first, for example with: sudo apt install curl"

work=$(mktemp -d)
trap 'rm -r "$work"' EXIT
echo "Downloading HostPilot..."
from=${HOSTPILOT_FROM:-https://github.com/spyalgol-dot/hostpilot/releases/latest/download}
curl -fsSL -o "$work/hostpilot.tar.gz" "$from/HostPilot-linux-$arch.tar.gz" || fail "The download didn't work. Try again in a minute."
tar -C "$work" -xzf "$work/hostpilot.tar.gz"
"$work/hostpilot/hostpilot" version || fail "HostPilot doesn't run on this Linux. It needs one that's based on glibc, like Debian, Ubuntu, Fedora or Raspberry Pi OS (64-bit)."
"$work/hostpilot/hostpilot" install
