#!/opt/homebrew/bin/bash
set -euo pipefail

project_dir=$(cd "$(dirname "$0")/.." && pwd)
cd "$project_dir"
version=$(node -p 'require("./package.json").version')
architecture=${FRAME_METER_MAC_ARCH:-$(uname -m)}
case "$architecture" in
  arm64|x86_64) ;;
  *) printf 'Unknown macOS architecture: %s\n' "$architecture" >&2; exit 2 ;;
esac

output_dir=${FRAME_METER_MAC_OUTPUT_DIR:-out}
bundle="$output_dir/Frame Meter Lite.app"
archive="$output_dir/frame-meter-$version-macos-lite-$architecture.zip"
mkdir -p .tmp/macos-lite-build/swift-cache "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
xcrun swiftc -swift-version 5 -target "$architecture-apple-macos13.0" -Osize -warnings-as-errors \
    -module-cache-path .tmp/macos-lite-build/swift-cache -framework AppKit -framework IOKit -framework ServiceManagement \
    -o .tmp/macos-lite-build/FrameMeterLite macos-lite/Sources/*.swift
cp .tmp/macos-lite-build/FrameMeterLite "$bundle/Contents/MacOS/"
cp macos-lite/Info.plist "$bundle/Contents/"
cp macos-lite/FrameMeter.icns "$bundle/Contents/Resources/"
cp localization/en.tsv "$bundle/Contents/Resources/"
/usr/libexec/PlistBuddy -c "Add :CFBundleShortVersionString string $version" "$bundle/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Add :CFBundleVersion string $version" "$bundle/Contents/Info.plist"
codesign --force --sign - "$bundle"
codesign --verify --strict "$bundle"
ditto -c -k --keepParent "$bundle" "$archive"
unzip -tq "$archive"
wc -c "$bundle/Contents/MacOS/FrameMeterLite" "$archive"
