#!/opt/homebrew/bin/bash
set -euo pipefail

# Run both native model tests and the Windows Lite build before running this check.
if [[ $# -ne 1 ]]; then
    printf 'Usage: bash test/preset-exchange.sh DOTNET\n' >&2
    exit 2
fi
dotnet_path=$1
if [[ "$dotnet_path" != /* ]]; then dotnet_path="$PWD/$dotnet_path"; fi
cd "$(dirname "$0")/.."
mac=.tmp/macos-lite-tests/native-tests
win=.tmp/windows-lite-build/DisplayTests.dll
fixture=test/fixtures/frame-meter-display.json
work=.tmp/preset-exchange
mkdir -p "$work"
"$mac" --exchange "$fixture" "$work/mac.json"
"$dotnet_path" "$win" --exchange "$work/mac.json" "$work/mac-win.json"
"$mac" --exchange "$work/mac-win.json" "$work/mac-win-mac.json"
"$dotnet_path" "$win" --exchange "$fixture" "$work/win.json"
"$mac" --exchange "$work/win.json" "$work/win-mac.json"
"$dotnet_path" "$win" --exchange "$work/win-mac.json" "$work/win-mac-win.json"
node windows-lite/Tests/compare-presets.cjs "$fixture" "$work/mac-win-mac.json" "$work/win-mac-win.json"
