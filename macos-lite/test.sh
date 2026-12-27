#!/opt/homebrew/bin/bash
set -euo pipefail

project_dir=$(cd "$(dirname "$0")/.." && pwd)
cd "$project_dir"
mkdir -p .tmp/macos-lite-tests/swift-cache
xcrun swiftc -swift-version 5 -warnings-as-errors -framework IOKit \
    -module-cache-path .tmp/macos-lite-tests/swift-cache \
    macos-lite/Sources/{DisplayModel,DisplayItem,DisplayPreset,PresetExchange,Telemetry,NetworkTelemetry,CounterWindow,TrendHistory,OverlayPlacement,UiLanguage}.swift \
    macos-lite/Tests/NativeTests.swift -o .tmp/macos-lite-tests/native-tests
.tmp/macos-lite-tests/native-tests "$@"
