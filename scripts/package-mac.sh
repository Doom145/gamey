#!/bin/bash
# Builds Gamey.app (the app and the `gamey` command line inside it) and a zip to share.
#
#   scripts/package-mac.sh [version]               → dist/Gamey.app, dist/Gamey-<version>.zip, for this Mac
#   scripts/package-mac.sh <version> --notarize    the same for everybody: Apple checks it, and it opens without a warning
#   scripts/package-mac.sh --check                 only says whether this Mac can do that
#
# The app is self-contained (no .NET install needed). It brings no recipes: it fetches them from the recipe repository
# when it starts for the first time (src/Gamey.Core/Recipes/RecipeUpdater.cs).
#
# --notarize needs, once per Mac (details: docs/release.md):
#   - a "Developer ID Application" certificate in the keychain (an "Apple Development" one is only for your own Macs)
#   - the notary login in the keychain:  xcrun notarytool store-credentials gamey-notary
# GAMEY_SIGN_IDENTITY and GAMEY_NOTARY_PROFILE name others.
set -euo pipefail

cd "$(dirname "$0")/.."
VERSION="" NOTARIZE="" CHECK=""
for arg in "$@"; do
  case "$arg" in
    --notarize) NOTARIZE=1 ;;
    --check) CHECK=1 ;;
    -*) echo "✖ unknown option $arg"; exit 2 ;;
    *) VERSION="$arg" ;;
  esac
done
RELEASE_VERSION="$VERSION"
VERSION="${VERSION:-$(git describe --tags --always 2>/dev/null || echo 0.1.0)}"
VERSION="${VERSION#v}"
# .NET needs a numeric version (1.2.3); without a tag git describe gives a commit hash, which stays the label only.
NUMERIC="$(echo "$VERSION" | grep -Eo '^[0-9]+(\.[0-9]+){0,3}' || true)"
[ "${#NUMERIC}" -gt 12 ] && NUMERIC=""   # a commit hash of digits
NUMERIC="${NUMERIC:-0.1.0}"
RID=osx-arm64
OUT=dist
APP="$OUT/Gamey.app"
PUBLISH="$OUT/publish"
PROFILE="${GAMEY_NOTARY_PROFILE:-gamey-notary}"
IDENTITY="${GAMEY_SIGN_IDENTITY:-$(security find-identity -v -p codesigning | sed -n 's/.*"\(Developer ID Application: .*\)"/\1/p' | head -1)}"

# ----- before minutes of building: can it be signed and notarized?
if [ -n "$NOTARIZE$CHECK" ]; then
  ok=1
  case "$IDENTITY" in
    "Developer ID Application: "*) echo "✔ certificate: $IDENTITY" ;;
    *) ok=""; echo "✖ no \"Developer ID Application\" certificate in the keychain. Xcode › Settings › Apple Accounts › Manage Certificates › + › Developer ID Application" ;;
  esac
  if xcrun notarytool history --keychain-profile "$PROFILE" >/dev/null 2>&1; then echo "✔ notary login: $PROFILE"
  else ok=""; echo "✖ no working notary login \"$PROFILE\". Run:  xcrun notarytool store-credentials $PROFILE"; fi
  if [ -n "$NOTARIZE" ] && ! [[ "$RELEASE_VERSION" =~ ^v?[0-9]+\.[0-9]+(\.[0-9]+)?$ ]]; then ok=""; echo "✖ give the version, like 1.0.0"; fi
  [ -n "$ok" ] || { echo "  See docs/release.md."; exit 1; }
  [ -n "$CHECK" ] && exit 0
fi

rm -rf "$APP" "$PUBLISH"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# Microsoft's own .NET, whatever is installed here: Homebrew's is compiled for Macs that have Homebrew, and an app made with
# it can't even unpack an archive on others. A new version: number and SHA-512 from https://dotnet.microsoft.com/download
SDK_VERSION=11.0.101
SDK_SHA512=17157f56307df0688f6c9fc0d1ef7904288b7c61b61a05c7cd046056aa22ba6421ab4b2f8dd9ad5baba7a4292e80f4a92e0f028c6c57b62d6853d285b5fdfbd1
SDK="$PWD/$OUT/cache/dotnet-$SDK_VERSION"
if [ ! -x "$SDK/dotnet" ]; then
  echo "▸ Fetching .NET ${SDK_VERSION}…"
  mkdir -p "$OUT/cache"
  curl -fsSL -o "$SDK.tar.gz" "https://builds.dotnet.microsoft.com/dotnet/Sdk/$SDK_VERSION/dotnet-sdk-$SDK_VERSION-osx-arm64.tar.gz"
  echo "$SDK_SHA512  $SDK.tar.gz" | shasum -a 512 -c - > /dev/null || { rm -f "$SDK.tar.gz"; echo "✖ .NET has another checksum than expected"; exit 1; }
  rm -rf "$SDK.new"; mkdir "$SDK.new"
  tar -xzf "$SDK.tar.gz" -C "$SDK.new"
  mv "$SDK.new" "$SDK"; rm "$SDK.tar.gz"
fi
export DOTNET_ROOT="$SDK" DOTNET_MULTILEVEL_LOOKUP=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 PATH="$SDK:$PATH"

echo "▸ Publishing the app and the command line ($RID, self-contained)…"
for project in src/Gamey.App src/Gamey.Cli; do
  dotnet publish "$project" -c Release -r "$RID" --self-contained -p:Version="$NUMERIC" -p:DebugType=None -p:DebugSymbols=false -o "$PUBLISH" > "$OUT/publish.log" 2>&1 \
    || { grep -E "error" "$OUT/publish.log" | sort -u; echo "✖ publishing $project failed (full log: $OUT/publish.log)"; exit 1; }
done
cp -R "$PUBLISH"/ "$APP/Contents/MacOS/"
mv "$APP/Contents/MacOS/Gamey.Cli" "$APP/Contents/MacOS/gamey"
cp THIRD-PARTY-NOTICES.md "$APP/Contents/Resources/"
cp scripts/icon/Gamey.icns "$APP/Contents/Resources/"   # drawn by scripts/icon/make-icon.swift

# The shader warm-up reads a game's shaders with AnimeStudio (MIT), built here from a pinned commit. GAMEY_SKIP_EXTRACTOR=1
# leaves it out for a quick build (the warm-up then says its extractor is missing).
if [ "${GAMEY_SKIP_EXTRACTOR:-}" = "1" ]; then
  [ -z "$NOTARIZE" ] || { echo "✖ a version for everybody needs the shader extractor (GAMEY_SKIP_EXTRACTOR is set)"; exit 1; }
  echo "▸ Skipping the shader extractor (GAMEY_SKIP_EXTRACTOR=1)"
else
  scripts/shader-extract/build.sh "$APP/Contents/Resources/tools/shader-extract"
fi

echo "▸ Collecting the licenses of what is inside…"
python3 scripts/collect-licenses.py "$APP" "$APP/Contents/Resources/Licenses"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Gamey</string>
  <key>CFBundleDisplayName</key><string>Gamey</string>
  <key>CFBundleIdentifier</key><string>dev.gamey.app</string>
  <key>CFBundleExecutable</key><string>Gamey.App</string>
  <key>CFBundleIconFile</key><string>Gamey</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundleVersion</key><string>${NUMERIC}</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.games</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSRemovableVolumesUsageDescription</key><string>Your games can be kept on an external drive.</string>
  <key>NSDownloadsFolderUsageDescription</key><string>Gamey picks up Apple’s Game Porting Toolkit here after you download it.</string>
  <key>NSAppleEventsUsageDescription</key><string>Gamey asks Finder to move a Mac game to the Trash when you remove it.</string>
  <key>NSMicrophoneUsageDescription</key><string>Games you start with Gamey use the microphone for voice chat.</string>
</dict>
</plist>
PLIST

# ----- signing, from the inside out: every program and library on its own, the app last
# What .NET needs under the hardened runtime is allow-jit. macOS asks the app a game was started from for the microphone.
# apple-events: Finder moves a removed Mac game to the Trash.
ENTITLEMENTS="$OUT/entitlements.plist"
cat > "$ENTITLEMENTS" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>com.apple.security.cs.allow-jit</key><true/>
  <key>com.apple.security.device.audio-input</key><true/>
  <key>com.apple.security.automation.apple-events</key><true/>
</dict>
</plist>
PLIST
if [ -n "$IDENTITY" ]; then
  echo "▸ Signing as ${IDENTITY}…"
  SIGN=(--force --options runtime --sign "$IDENTITY")
  case "$IDENTITY" in "Developer ID"*) SIGN+=(--timestamp) ;; *) SIGN+=(--timestamp=none) ;; esac
else
  echo "▸ Signing for this Mac only (there is no Developer ID certificate)…"
  SIGN=(--force --sign -)   # without the hardened runtime: ad hoc it would refuse the app's own libraries
fi
sign() { codesign "${SIGN[@]}" "$@" 2> "$OUT/sign.log" || { cat "$OUT/sign.log"; echo "✖ signing failed"; exit 1; }; }

PROGRAMS=() PARTS=()
while IFS= read -r -d '' f; do
  case "$(file -b "$f")" in
    *Mach-O*executable*) [ "$f" = "$APP/Contents/MacOS/Gamey.App" ] || PROGRAMS+=("$f") ;;
    *Mach-O*) PARTS+=("$f") ;;
    *) case "$f" in "$APP/Contents/MacOS/"*) PARTS+=("$f") ;; esac ;;   # macOS counts everything next to the program as code
  esac
done < <(find "$APP/Contents/MacOS" "$APP/Contents/Resources" -type f -print0)
# Nothing may need a library that only this Mac has, or a newer macOS than Info.plist promises.
FOREIGN=""
for f in "${PARTS[@]}" "${PROGRAMS[@]}" "$APP/Contents/MacOS/Gamey.App"; do
  needs="$(otool -L "$f" 2>/dev/null | tail -n +2 | awk '{print $1}' | grep -vxF "$(otool -D "$f" 2>/dev/null | tail -n +2)" | grep -E '^/(opt|usr/local|Users)/' || true)"
  least="$(vtool -show-build "$f" 2>/dev/null | awk '/minos/ {print int($2); exit}' || true)"
  [ -z "$needs" ] || FOREIGN+="  ${f#"$APP"/} needs $needs"$'\n'
  [ "${least:-0}" -le 15 ] || FOREIGN+="  ${f#"$APP"/} needs macOS $least"$'\n'
done
[ -z "$FOREIGN" ] || { echo "✖ this app would only work on this Mac:"; printf "%s" "$FOREIGN"; exit 1; }
sign "${PARTS[@]}"
sign --entitlements "$ENTITLEMENTS" "${PROGRAMS[@]}"
sign --entitlements "$ENTITLEMENTS" "$APP"
codesign --verify --deep --strict "$APP"

ZIP="$OUT/Gamey-$VERSION.zip"
zip_app() { rm -f "$ZIP"; ditto -c -k --keepParent "$APP" "$ZIP"; }
echo "▸ Zipping…"
zip_app

if [ -n "$NOTARIZE" ]; then
  echo "▸ Apple checks it (usually a few minutes)…"
  xcrun notarytool submit "$ZIP" --keychain-profile "$PROFILE" --wait --output-format json > "$OUT/notary.json" || true
  STATUS="$(plutil -extract status raw -o - "$OUT/notary.json" 2>/dev/null || true)"
  if [ "$STATUS" != "Accepted" ]; then
    echo "✖ Apple didn't accept it (${STATUS:-no answer}):"
    ID="$(plutil -extract id raw -o - "$OUT/notary.json" 2>/dev/null || true)"
    if [ -n "$ID" ]; then xcrun notarytool log "$ID" --keychain-profile "$PROFILE"; else cat "$OUT/notary.json"; fi
    exit 1
  fi
  xcrun stapler staple -q "$APP"   # so it also opens without internet
  zip_app
fi

# ----- the zip is what people get, so that is what is checked
CHECKED="$(mktemp -d)"
trap 'rm -rf "$CHECKED"' EXIT
ditto -x -k "$ZIP" "$CHECKED"
codesign --verify --deep --strict "$CHECKED/Gamey.app"
[ ! -e "$CHECKED/Gamey.app/Contents/Resources/recipes" ]
"$CHECKED/Gamey.app/Contents/MacOS/gamey" help > /dev/null
[ -s "$CHECKED/Gamey.app/Contents/Resources/Licenses/Gamey.txt" ]
if [ -n "$NOTARIZE" ]; then
  xcrun stapler validate -q "$CHECKED/Gamey.app"
  xattr -w com.apple.quarantine "0081;00000000;Safari;" "$CHECKED/Gamey.app"   # as if it came from the internet
  spctl --assess --type execute --verbose "$CHECKED/Gamey.app"
fi
rm -rf "$PUBLISH" "$ENTITLEMENTS" "$OUT/sign.log" "$OUT/notary.json"

echo "✔ $APP"
echo "✔ $ZIP ($(du -h "$ZIP" | cut -f1))"
[ -n "$NOTARIZE" ] && echo "  Opens on every Mac without a warning." || echo "  For this Mac. For others:  scripts/package-mac.sh <version> --notarize"
echo "  The command line inside it:  $APP/Contents/MacOS/gamey"
