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
if [ ! -d "$APP_PATH/PlugIns/URHomeProxyTunnel.appex" ]; then
  echo "ERROR: URHomeProxyTunnel.appex was not embedded inside URHomeProxy.app!"
  exit 1
fi

echo "==> Packaging URHomeProxy-iOS-unsigned.ipa..."
mkdir -p Payload
cp -R "$APP_PATH" Payload/
zip -qry URHomeProxy-iOS-unsigned.ipa Payload
rm -rf Payload

echo "==> Done! Output: $SCRIPT_DIR/URHomeProxy-iOS-unsigned.ipa"
