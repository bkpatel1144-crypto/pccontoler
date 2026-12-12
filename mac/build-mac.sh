#!/bin/bash
# Builds OfficeSight Agent.app and OfficeSight Admin.app (Apple silicon + Intel), signs them ad hoc
# and zips them into ../dist-mac/. Run on a Mac with Xcode 15+ (or on the GitHub Actions macOS runner).
set -euo pipefail
cd "$(dirname "$0")"

VERSION="$(grep -o 'version = "[0-9.]*"' Sources/OfficeSightCore/Msg.swift | head -1 | cut -d'"' -f2)"
OUT="../dist-mac"
rm -rf "$OUT" .build/stage
mkdir -p "$OUT" .build/stage

echo "Building OfficeSight $VERSION for Mac (arm64 + x86_64)…"
swift build -c release --arch arm64 --arch x86_64
BIN="$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)"

# App icon from Resources/AppIcon.png (1024 px).
ICONSET=.build/stage/AppIcon.iconset
mkdir -p "$ICONSET"
for s in 16 32 128 256 512; do
  sips -z $s $s Resources/AppIcon.png --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  sips -z $((s*2)) $((s*2)) Resources/AppIcon.png --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o .build/stage/AppIcon.icns

make_app() {
  local exe="$1" name="$2" id="$3" extra="$4"
  local app=".build/stage/$name.app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  cp "$BIN/$exe" "$app/Contents/MacOS/$name"
  cp .build/stage/AppIcon.icns "$app/Contents/Resources/AppIcon.icns"
  cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$name</string>
  <key>CFBundleDisplayName</key><string>$name</string>
  <key>CFBundleIdentifier</key><string>$id</string>
  <key>CFBundleExecutable</key><string>$name</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.business</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>OfficeSight</string>
$extra
</dict>
</plist>
PLIST
  # Ad hoc signature: lets macOS run it and remember its permissions. Not notarized (see the setup guide).
  codesign --force --deep --sign - --identifier "$id" "$app"
  codesign --verify --verbose=2 "$app"
}

make_app OfficeSightAgent "OfficeSight Agent" "app.officesight.agent" \
  "  <key>NSAppleEventsUsageDescription</key><string>OfficeSight Agent asks for your Mac password to install itself.</string>"
make_app OfficeSightAdmin "OfficeSight Admin" "app.officesight.admin" \
  "  <key>NSLocalNetworkUsageDescription</key><string>OfficeSight Admin finds and connects to the office computers on this network.</string>"

GUIDE="../website/public/downloads/HOW-TO-SET-UP-MAC.txt"
for app in "OfficeSight Agent" "OfficeSight Admin"; do
  stage=".build/stage/zip-$app"
  mkdir -p "$stage"
  cp -R ".build/stage/$app.app" "$stage/"
  [ -f "$GUIDE" ] && cp "$GUIDE" "$stage/HOW TO SET UP.txt"
  case "$app" in
    "OfficeSight Agent") slug="OfficeSight-Employee" ;;
    *) slug="OfficeSight-Admin" ;;
  esac
  (cd "$stage" && ditto -c -k --sequesterRsrc --keepParent "$app.app" "../$slug.zip" && \
     ( [ -f "HOW TO SET UP.txt" ] && zip -q "../$slug.zip" "HOW TO SET UP.txt" || true ))
  cp ".build/stage/$slug.zip" "$OUT/$slug-$VERSION-Mac.zip"
done
ls -la "$OUT"
echo "Done."
