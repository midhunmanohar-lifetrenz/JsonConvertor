#!/usr/bin/env bash
# Builds self-contained single-file releases.
#   ./publish.sh            -> macOS Apple Silicon (.app + .dmg) and Windows x64 (.exe)
#   ./publish.sh mac        -> macOS Apple Silicon only
#   ./publish.sh win        -> Windows only
# Output goes to ./dist
set -euo pipefail
cd "$(dirname "$0")"
TARGET="${1:-all}"
PROJECT="JSONConverterPro.App/JSONConverterPro.App.csproj"
VERSION="$(grep -m1 '<Version>' "$PROJECT" | sed -E 's/.*<Version>(.*)<\/Version>.*/\1/')"
COMMON=(-c Release --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false)

publish_win() {
  echo "==> Windows x64"
  rm -rf dist/win-x64
  dotnet publish "$PROJECT" "${COMMON[@]}" -r win-x64 -o dist/win-x64
  mkdir -p dist/release
  rm -f "dist/release/JSONConverterPro-${VERSION}-win-x64-portable.zip"
  STAGE="$(mktemp -d)"
  cp dist/win-x64/JSONConverterPro.exe THIRD-PARTY-NOTICES.txt docs/USER_GUIDE.md "$STAGE/"
  (cd "$STAGE" && zip -q -X "$OLDPWD/dist/release/JSONConverterPro-${VERSION}-win-x64-portable.zip" ./*)
  rm -rf "$STAGE"
  echo "    dist/win-x64/JSONConverterPro.exe"
  echo "    dist/release/JSONConverterPro-${VERSION}-win-x64-portable.zip"
  echo "    (Windows installer: run ./publish.ps1 -Installer on Windows, or the release workflow)"
}

checksums() {
  (cd dist/release && rm -f SHA256SUMS.txt && shasum -a 256 *.zip *.dmg *.exe 2>/dev/null > SHA256SUMS.txt; cat SHA256SUMS.txt)
}

# Sends the DMG to Apple, waits for the verdict and staples the ticket so it also opens offline.
# Credentials, either one:
#   NOTARY_PROFILE=<name>                                  (made once with: xcrun notarytool store-credentials)
#   NOTARY_KEY_PATH=<AuthKey_XXXX.p8> NOTARY_KEY_ID=<id> NOTARY_ISSUER=<uuid>   (App Store Connect API key)
notarize() {
  local DMG="$1" AUTH=()
  if [ -n "${NOTARY_PROFILE:-}" ]; then AUTH=(--keychain-profile "$NOTARY_PROFILE")
  elif [ -n "${NOTARY_KEY_PATH:-}" ] && [ -n "${NOTARY_KEY_ID:-}" ] && [ -n "${NOTARY_ISSUER:-}" ]; then
    AUTH=(--key "$NOTARY_KEY_PATH" --key-id "$NOTARY_KEY_ID" --issuer "$NOTARY_ISSUER")
  else
    echo "    signed but NOT notarized: no NOTARY_PROFILE or NOTARY_KEY_* credentials set"; return 0
  fi
  echo "    notarizing $(basename "$DMG") (usually a few minutes)..."
  xcrun notarytool submit "$DMG" "${AUTH[@]}" --wait
  xcrun stapler staple "$DMG"
  xcrun stapler validate "$DMG"
  spctl --assess --type open --context context:primary-signature -v "$DMG" || true
}

# Apple Silicon only (the app is not built for Intel Macs).
publish_mac() {
  local ARCH=arm64
  echo "==> macOS ${ARCH}"
  local APP="dist/JSON Converter Pro.app"
  rm -rf "dist/osx-${ARCH}" "$APP"
  dotnet publish "$PROJECT" "${COMMON[@]}" -r "osx-${ARCH}" -o "dist/osx-${ARCH}"
  mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
  cp dist/osx-${ARCH}/JSONConverterPro "$APP/Contents/MacOS/JSONConverterPro"
  chmod +x "$APP/Contents/MacOS/JSONConverterPro"
  # On macOS the native libraries (Avalonia, Skia, HarfBuzz) are not embedded in the single file; ship them beside it.
  cp dist/osx-${ARCH}/*.dylib "$APP/Contents/MacOS/"
  cp JSONConverterPro.App/Resources/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
  cp THIRD-PARTY-NOTICES.txt "$APP/Contents/Resources/"
  cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>JSON Converter Pro</string>
  <key>CFBundleDisplayName</key><string>JSON Converter Pro</string>
  <key>CFBundleIdentifier</key><string>com.lifetrenz.jsonconverterpro</string>
  <key>CFBundleVersion</key><string>${VERSION}</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundleExecutable</key><string>JSONConverterPro</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>CFBundleDocumentTypes</key><array><dict>
    <key>CFBundleTypeName</key><string>JSON</string><key>CFBundleTypeRole</key><string>Viewer</string>
    <key>LSItemContentTypes</key><array><string>public.json</string><string>public.plain-text</string></array>
  </dict></array>
</dict></plist>
PLIST
  # Signing. Without CODESIGN_IDENTITY this is an ad-hoc signature (runs on this Mac and on Apple Silicon, but other
  # Macs show the "could not verify" warning). With a "Developer ID Application: ..." identity the app is signed with the
  # hardened runtime, which is what notarization requires. The same flags are used for both, so the ad-hoc build tests the real path.
  SIGN_ID="${CODESIGN_IDENTITY:--}"
  local STAMP="--timestamp=none"
  [ "$SIGN_ID" != "-" ] && STAMP="--timestamp"
  local FLAGS=(--force --options runtime "$STAMP" --entitlements installer/macos.entitlements --sign "$SIGN_ID")
  for lib in "$APP"/Contents/MacOS/*.dylib; do codesign "${FLAGS[@]}" "$lib"; done
  codesign "${FLAGS[@]}" "$APP/Contents/MacOS/JSONConverterPro"
  codesign "${FLAGS[@]}" "$APP"
  codesign --verify --deep --strict "$APP" && echo "    signature OK (identity: $SIGN_ID)"
  mkdir -p dist/release
  rm -f "dist/release/JSONConverterPro-${VERSION}-macos-${ARCH}.dmg" "dist/JSONConverterPro-${VERSION}-macos-${ARCH}.dmg"
  STAGE="$(mktemp -d)"
  cp -R "$APP" "$STAGE/"
  cp docs/USER_GUIDE.md THIRD-PARTY-NOTICES.txt "$STAGE/"
  ln -s /Applications "$STAGE/Applications"
  hdiutil create -quiet -volname "JSON Converter Pro" -srcfolder "$STAGE" -ov -format UDZO "dist/release/JSONConverterPro-${VERSION}-macos-${ARCH}.dmg"
  rm -rf "$STAGE"
  local DMG="dist/release/JSONConverterPro-${VERSION}-macos-${ARCH}.dmg"
  if [ "$SIGN_ID" != "-" ]; then
    codesign --force --timestamp --sign "$SIGN_ID" "$DMG"
    notarize "$DMG"
  else
    echo "    (not notarized: set CODESIGN_IDENTITY and notarization credentials, see docs/MACOS_SIGNING.md)"
  fi
  echo "    $APP"
  echo "    $DMG"
}

case "$TARGET" in
  win) publish_win ;;
  mac) publish_mac ;;
  all) publish_mac; publish_win; checksums ;;
  *) echo "usage: $0 [mac|win|all]"; exit 1 ;;
esac
