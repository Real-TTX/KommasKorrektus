#!/bin/bash
# Installs a package in a home folder of its own, starts the app on a virtual screen and removes it again.
# A copy from MatLauncher tools/linux (docs/LINUX.md). Needs xvfb, dbus, x11-utils, imagemagick; with openbox the window has what a desktop does to it.
#
#   scripts/smoke-linux.sh <package.tar.gz> <folder for the picture and the output>
set -euo pipefail

package="$(realpath "$1")"
mkdir -p "$2"
out="$(realpath "$2")"
if [ -z "${SMOKE_INSIDE:-}" ]; then
  exec env SMOKE_INSIDE=1 xvfb-run -a -s '-screen 0 1440x900x24' dbus-run-session -- "$0" "$package" "$out"
fi

export HOME="$(mktemp -d)"
unset XDG_DATA_HOME XDG_CONFIG_HOME XDG_CACHE_HOME XDG_STATE_HOME
work="$(mktemp -d)"
tar -C "$work" -xzf "$package"
exe="$(basename "$(ls -d "$work"/*/)")"
echo "$exe: package unpacked"
timeout 60 "$work/$exe/install.sh"
echo "$exe: installed"
program="$HOME/.local/opt/$exe/$exe"
test -x "$program"
test -s "$HOME/.local/share/icons/hicolor/256x256/apps/$(echo "$exe" | tr '[:upper:]' '[:lower:]').png"
desktop-file-validate "$HOME/.local/share/applications/$exe.desktop"
missing="$(find "$HOME/.local/opt/$exe" -name '*.so*' -type f -exec ldd {} \; 2>/dev/null | grep 'not found' | sort -u || true)"
[ -z "$missing" ] || echo "::warning::$exe: missing libraries: $missing"

if command -v openbox > /dev/null; then
  openbox > /dev/null 2>&1 &
  sleep 1
fi
"$program" > "$out/$exe.txt" 2>&1 &
pid=$!
echo "$exe: started as $pid"
window=''
for _ in $(seq 1 45); do
  kill -0 $pid 2>/dev/null || break
  window="$(timeout 10 xwininfo -root -tree 2>/dev/null | grep -E '^ +0x' | grep -vE 'has no name|"[Oo]penbox"|[^0-9]1x1\+|10x10\+' | head -3 || true)"
  [ -n "$window" ] && break
  sleep 1
done
sleep 6
timeout 20 import -window root "$out/$exe.png" || true
echo "windows: $window"
if ! kill -0 $pid 2>/dev/null; then
  cat "$out/$exe.txt"
  echo "::error::$exe ended by itself"
  exit 1
fi
if [ -z "$window" ]; then
  cat "$out/$exe.txt"
  echo "::error::$exe shows no window"
  exit 1
fi
kill -TERM $pid || true
for _ in $(seq 1 20); do kill -0 $pid 2>/dev/null || break; sleep 0.5; done
kill -KILL $pid 2>/dev/null || true
# what the app wrote about itself: an error in its log is worth a look, not a failure
grep -rhiE '\b(error|exception)\b' "$HOME/.local/share" --include='*.log' 2>/dev/null | head -20 || true
"$HOME/.local/opt/$exe/install.sh" --remove < /dev/null
test ! -e "$HOME/.local/opt/$exe"
test ! -e "$HOME/.local/share/applications/$exe.desktop"
echo "$exe: installed, started, removed"
