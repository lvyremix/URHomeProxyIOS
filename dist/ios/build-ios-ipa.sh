#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

if ! command -v xcodegen >/dev/null 2>&1; then
  echo "Installing xcodegen via Homebrew..."
  brew install xcodegen
fi

echo "==> Generating URHomeProxy.xcodeproj..."
xcodegen generate

echo "==> Building Release iOS App + PacketTunnel NetworkExtension..."
rm -rf build Payload URHomeProxy-iOS-unsigned.ipa
xcodebuild \
  -project URHomeProxy.xcodeproj \
  -scheme URHomeProxy \
  -configuration Release \
  -sdk iphoneos \
  -destination 'generic/platform=iOS' \
  -derivedDataPath build \
  CODE_SIGNING_ALLOWED=NO \
  CODE_SIGNING_REQUIRED=NO \
  CODE_SIGN_IDENTITY="" \
  build

APP_PATH="build/Build/Products/Release-iphoneos/URHomeProxy.app"
EXT_PATH="$APP_PATH/PlugIns/URHomeProxyTunnel.appex"
if [ ! -d "$EXT_PATH" ]; then
  echo "ERROR: URHomeProxyTunnel.appex was not embedded inside URHomeProxy.app!"
  exit 1
fi

# Verify critical Info.plist keys survived compilation
EXT_POINT=$(/usr/libexec/PlistBuddy -c "Print :NSExtension:NSExtensionPointIdentifier" "$EXT_PATH/Info.plist")
if [ "$EXT_POINT" != "com.apple.networkextension.packet-tunnel" ]; then
  echo "ERROR: Missing packet-tunnel NSExtensionPointIdentifier in tunnel Info.plist (got: $EXT_POINT)"
  exit 1
fi
/usr/libexec/PlistBuddy -c "Print :NSAppTransportSecurity:NSExceptionDomains:ip-api.com:NSExceptionAllowsInsecureHTTPLoads" "$APP_PATH/Info.plist" >/dev/null

echo "==> Packaging URHomeProxy-iOS-unsigned.ipa..."
mkdir -p Payload
cp -R "$APP_PATH" Payload/
zip -qry URHomeProxy-iOS-unsigned.ipa Payload
rm -rf Payload

echo "==> Building Release iOS Lite App (no NetworkExtension / no entitlements for LiveContainer & free sideloading)..."
rm -rf build-lite Payload URHomeProxy-iOS-LC-Lite.ipa
xcodebuild \
  -project URHomeProxy.xcodeproj \
  -scheme URHomeProxyLite \
  -configuration Release \
  -sdk iphoneos \
  -destination 'generic/platform=iOS' \
  -derivedDataPath build-lite \
  CODE_SIGNING_ALLOWED=NO \
  CODE_SIGNING_REQUIRED=NO \
  CODE_SIGN_IDENTITY="" \
  build

LITE_APP_PATH="build-lite/Build/Products/Release-iphoneos/URHomeProxy.app"
if [ ! -d "$LITE_APP_PATH" ]; then
  echo "ERROR: Lite URHomeProxy.app was not produced!"
  exit 1
fi
if [ -e "$LITE_APP_PATH/PlugIns/URHomeProxyTunnel.appex" ]; then
  echo "ERROR: Lite build must NOT contain URHomeProxyTunnel.appex!"
  exit 1
fi

echo "==> Packaging URHomeProxy-iOS-LC-Lite.ipa..."
mkdir -p Payload
cp -R "$LITE_APP_PATH" Payload/
zip -qry URHomeProxy-iOS-LC-Lite.ipa Payload
rm -rf Payload

echo "==> Done!"
echo "    Full: $SCRIPT_DIR/URHomeProxy-iOS-unsigned.ipa"
echo "    Lite: $SCRIPT_DIR/URHomeProxy-iOS-LC-Lite.ipa"
