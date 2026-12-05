#!/usr/bin/env bash
# Builds linux/dist/MultiPresence-x86_64.AppImage and its SHA256SUMS.txt (what the in-app
# updater downloads). Needs only curl: the .NET SDK and appimagetool are fetched into the
# XDG cache when missing.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
dist=$here/dist
cache=${XDG_CACHE_HOME:-$HOME/.cache}/multipresence-build
appdir=$cache/AppDir
tool=$cache/appimagetool

mkdir -p "$cache" "$dist"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

dotnet=$(command -v dotnet || true)
if [[ -z $dotnet ]] || ! "$dotnet" --list-sdks | grep -qE '^1[0-9]\.'; then
  if [[ ! -x $cache/dotnet/dotnet ]]; then
    echo "Downloading the .NET 10 SDK into $cache/dotnet…"
    curl -fsSL -o "$cache/dotnet-install.sh" https://dot.net/v1/dotnet-install.sh
    bash "$cache/dotnet-install.sh" --channel 10.0 --install-dir "$cache/dotnet" --no-path
  fi
  dotnet=$cache/dotnet/dotnet
  export DOTNET_ROOT=$cache/dotnet
fi

if [[ ! -x $tool ]]; then
  echo "Downloading appimagetool…"
  curl -fsSL -o "$tool" \
    https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
  chmod +x "$tool"
fi

rm -rf "$appdir"
"$dotnet" publish "$here/MultiPresence.Linux/MultiPresence.Linux.csproj" -c Release -r linux-x64 \
  --self-contained true --artifacts-path "$cache/artifacts" -p:DebugType=none \
  -o "$appdir/usr/lib/multipresence"

install -m 755 "$here/AppRun" "$appdir/AppRun"
cp "$here/multipresence.desktop" "$appdir/"
cp "$here/MultiPresence.Linux/Assets/multipresence.png" "$appdir/"
install -D -m 644 "$here/multipresence.desktop" "$appdir/usr/share/applications/multipresence.desktop"
install -D -m 644 "$appdir/multipresence.png" "$appdir/usr/share/icons/hicolor/256x256/apps/multipresence.png"

chmod -R a+rX "$appdir"

# appimagetool is itself an AppImage: extract-and-run avoids needing FUSE to build.
ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$tool" --no-appstream "$appdir" "$dist/MultiPresence-x86_64.AppImage"
chmod +x "$dist/MultiPresence-x86_64.AppImage"
(cd "$dist" && sha256sum MultiPresence-x86_64.AppImage >SHA256SUMS.txt)
echo "$dist/MultiPresence-x86_64.AppImage"
