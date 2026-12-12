#!/usr/bin/env bash
set -euo pipefail

# Packages AmoyFeels Editor into a native double-clickable macOS .app bundle
# under _dist/AmoyFeels Editor.app (pure .NET 10 — zero Swift, zero Node/Vite).

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="$ROOT/_dist/AmoyFeels Editor.app"
SDK_VER="${1:-}"

EXTRA_ARGS=()
if [ -n "$SDK_VER" ]; then
  EXTRA_ARGS+=("-p:AmoyFeelsVersion=$SDK_VER")
fi

echo "Building AmoyFeels Editor (osx-arm64)…"
dotnet publish "$ROOT/AmoyFeels.Editor.csproj" \
  -c Release \
  -r osx-arm64 \
  --self-contained false \
  -o "$ROOT/_dist/bin" \
  "${EXTRA_ARGS[@]}"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$ROOT/_dist/bin/"* "$APP/Contents/MacOS/"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>AmoyFeels Editor</string>
  <key>CFBundleDisplayName</key>
  <string>AmoyFeels Editor</string>
  <key>CFBundleIdentifier</key>
  <string>com.amoyfeels.editor</string>
  <key>CFBundleVersion</key>
  <string>0.1.0</string>
  <key>CFBundleShortVersionString</key>
  <string>0.1.0</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleExecutable</key>
  <string>AmoyFeels.Editor</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
PLIST

chmod +x "$APP/Contents/MacOS/AmoyFeels.Editor"
echo "Packaged -> $APP"
echo "Install to /Applications:  cp -R \"$APP\" \"/Applications/AmoyFeels Editor.app\""
