#!/usr/bin/env bash
# Builds dist/BloodbornePresence-x86_64.AppImage from this folder.
#
# The AppImage is the app plus its icon and menu entry: no build step, no dependencies to
# install. appimagetool is downloaded once into the XDG cache.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
out=${1:-$here/dist/BloodbornePresence-x86_64.AppImage}
cache=${XDG_CACHE_HOME:-$HOME/.cache}/bloodborne-presence
tool=$cache/appimagetool
appdir=$cache/AppDir

mkdir -p "$cache" "$(dirname "$out")"

if [[ ! -x $tool ]]; then
  echo "Downloading appimagetool…"
  curl -fsSL -o "$tool" \
    https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
  chmod +x "$tool"
fi

rm -rf "$appdir"
mkdir -p "$appdir/app" "$appdir/usr/share/applications" "$appdir/usr/share/icons/hicolor/256x256/apps"

cp "$here/bloodborne_presence.py" "$appdir/app/"
cp "$here/AppRun" "$appdir/AppRun"
chmod +x "$appdir/AppRun"
cp "$here/bloodborne-presence.desktop" "$appdir/bloodborne-presence.desktop"
cp "$here/bloodborne-presence.desktop" "$appdir/usr/share/applications/"
cp "$here/bloodborne-presence.png" "$appdir/bloodborne-presence.png"
cp "$here/bloodborne-presence.png" "$appdir/usr/share/icons/hicolor/256x256/apps/"

# The tool is itself an AppImage: extract-and-run avoids needing FUSE to build.
ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$tool" --no-appstream "$appdir" "$out"
chmod +x "$out"
echo "$out"
