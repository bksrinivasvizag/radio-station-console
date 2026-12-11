#!/bin/bash
# Turns the published Avalonia app (dotnet publish -r osx-arm64 --self-contained) into
# "Radio Station Console.app" and a .dmg with an Applications shortcut. Runs on a Mac (GitHub's macOS runner or any Mac).
#   tools/mac/make-app.sh <publish folder> <version> <output folder>
# The app is signed "ad hoc" (no Apple Developer ID): Apple Silicon needs a signature to run at all, and
# macOS shows its "unidentified developer" warning the first time (see the release notes).
set -euo pipefail

PUBLISH="${1:?publish folder}"
VERSION="${2:?version}"
OUT="${3:?output folder}"
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
APP_NAME="Radio Station Console"
EXE="RadioStationConsole"

mkdir -p "$OUT"
APP="$OUT/$APP_NAME.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# the program and everything it needs (the .NET runtime, Avalonia's native libraries)
cp -R "$PUBLISH"/. "$APP/Contents/MacOS/"
chmod +x "$APP/Contents/MacOS/$EXE"

# Info.plist with the version filled in
sed "s/__VERSION__/$VERSION/g" "$HERE/Info.plist" > "$APP/Contents/Info.plist"

# the icon, made from the 1024 px logo
ICONSET="$OUT/AppIcon.iconset"
rm -rf "$ICONSET"; mkdir -p "$ICONSET"
SRC="$ROOT/assets/logo-1024.png"
for s in 16 32 128 256 512; do
  sips -z $s $s "$SRC" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  d=$((s * 2))
  sips -z $d $d "$SRC" --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"
rm -rf "$ICONSET"

# ad-hoc signature over the whole bundle (no Developer ID)
codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict "$APP"

# the disk image: the app and a shortcut to Applications, to drag it across
DMG="$OUT/RadioStationConsole-$VERSION-mac-arm64.dmg"
STAGE="$OUT/dmg-stage"
rm -rf "$STAGE" "$DMG"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
hdiutil create -volname "$APP_NAME" -srcfolder "$STAGE" -ov -format UDZO "$DMG" >/dev/null
rm -rf "$STAGE"
echo "Made $APP and $DMG"
