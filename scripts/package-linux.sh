#!/bin/sh
# Packs a published Linux build into <program>-linux-<arch>.tar.gz: one folder with the program, linux-app.json and install.sh.
# A copy from MatLauncher tools/linux (docs/LINUX.md); what belongs to this app stands in scripts/linux-app.conf.
#
#   scripts/package-linux.sh <publish folder> <rid: linux-x64> <version> <output folder> [<conf file>]
set -eu

publish="$1"
rid="$2"
version="$3"
out="$4"
scripts="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$scripts/.." && pwd)"
ID='' EXE='' PROGRAM='' NAME='' COMMENT='' CATEGORIES='' MIME='' ICON='' GLOBS=''
. "${5:-$scripts/linux-app.conf}"

work="$(mktemp -d)"
app="$work/$EXE"
mkdir -p "$app" "$out"
cp -R "$publish/." "$app/"
[ -z "$PROGRAM" ] || mv "$app/$PROGRAM" "$app/$EXE" # the build names it differently
[ -f "$app/$EXE" ] || { echo "no program $EXE in $publish" >&2; exit 1; }
chmod +x "$app/$EXE"
cp "$root/$ICON" "$app/linux-app.png"
printf '{ "id": "%s", "version": "%s", "executable": "%s" }\n' "$ID" "$version" "$EXE" > "$app/linux-app.json"

# file types of the app itself: GLOBS="application/x-thixpdf|ThixPdf|*.tpdf" one per line
if [ -n "$GLOBS" ]; then
  {
    echo '<?xml version="1.0" encoding="UTF-8"?>'
    echo '<mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">'
    echo "$GLOBS" | while IFS='|' read -r type text glob; do
      [ -n "$type" ] && printf '  <mime-type type="%s"><comment>%s</comment><glob pattern="%s"/></mime-type>\n' "$type" "$text" "$glob"
    done
    echo '</mime-info>'
  } > "$app/linux-mime.xml"
fi

escape() { printf '%s' "$1" | sed -e "s/'/'\\\\''/g" -e 's/[&|\\]/\\&/g'; }
sed -e "s|@ID@|$(escape "$ID")|" -e "s|@EXE@|$(escape "$EXE")|" -e "s|@NAME@|$(escape "$NAME")|" -e "s|@COMMENT@|$(escape "$COMMENT")|" \
    -e "s|@CATEGORIES@|$(escape "$CATEGORIES")|" -e "s|@MIME@|$(escape "$MIME")|" "$scripts/linux-install.sh" > "$app/install.sh"
chmod +x "$app/install.sh"

file="$(cd "$out" && pwd)/$EXE-$rid.tar.gz"
tar -C "$work" --owner=0 --group=0 -czf "$file" "$EXE"
rm -rf "$work"
ls -l "$file"
