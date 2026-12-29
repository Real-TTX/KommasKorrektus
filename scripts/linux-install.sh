#!/bin/sh
# Installs the app of this folder for the current user, without root (MatLauncher docs/LINUX.md):
#   ./install.sh            ~/.local/opt/<program>, the entry in the menu, the icon; an older version is replaced (and kept when this fails)
#   ./install.sh --remove   takes all of that away again; the data of the app stays
set -eu

ID='@ID@'
EXE='@EXE@'
NAME='@NAME@'
COMMENT='@COMMENT@'
CATEGORIES='@CATEGORIES@'
MIME='@MIME@'

here="$(cd "$(dirname "$0")" && pwd)"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
config="${XDG_CONFIG_HOME:-$HOME/.config}"
target="$HOME/.local/opt/$EXE"
icon="$(printf '%s' "$EXE" | tr '[:upper:]' '[:lower:]')"
desktop="$data/applications/$EXE.desktop"
picture="$data/icons/hicolor/256x256/apps/$icon.png"
types="$data/mime/packages/$icon.xml"

refresh() {
  command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
  if [ -n "$MIME" ] && command -v update-mime-database >/dev/null 2>&1; then update-mime-database "$data/mime" >/dev/null 2>&1 || true; fi
}

if [ "${1:-}" = "--remove" ]; then
  rm -f "$desktop" "$picture" "$types" "$config/autostart/$EXE.desktop"
  rm -rf "$target"
  refresh
  echo "$NAME removed"
  exit 0
fi

mkdir -p "$(dirname "$target")" "$(dirname "$desktop")" "$(dirname "$picture")"
if [ "$here" != "$target" ]; then
  rm -rf "$target.new"
  cp -R "$here" "$target.new"
  chmod +x "$target.new/$EXE"
  rm -rf "$target.old"
  if [ -e "$target" ]; then mv "$target" "$target.old"; fi
  if ! mv "$target.new" "$target"; then
    if [ -e "$target.old" ]; then mv "$target.old" "$target"; fi
    exit 1
  fi
  rm -rf "$target.old"
fi

cp "$target/linux-app.png" "$picture"
if [ -f "$target/linux-mime.xml" ]; then
  mkdir -p "$(dirname "$types")"
  cp "$target/linux-mime.xml" "$types"
fi

# the Exec key: in quotes, special characters escaped
exec_path="$(printf '%s' "$target/$EXE" | sed -e 's/[\\"`$]/\\\\&/g' -e 's/%/%%/g')"
cat > "$desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=$NAME
Comment=$COMMENT
Exec="$exec_path" %F
Icon=$icon
Terminal=false
Categories=$CATEGORIES
MimeType=$MIME
StartupWMClass=$EXE
DESKTOP
refresh
echo "$NAME installed: $target/$EXE"
