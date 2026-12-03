#!/bin/bash
# ============================================================================
#  一键构建 PerfMonitor.app（需要 macOS + Xcode Command Line Tools）
#  用法: cd mac && ./build.sh
# ============================================================================
set -euo pipefail
cd "$(dirname "$0")"

APP="PerfMonitor.app"
BIN="$APP/Contents/MacOS/PerfMonitor"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp Info.plist "$APP/Contents/Info.plist"

swiftc -O -swift-version 5 \
    src/Config.swift \
    src/Metrics.swift \
    src/OverlayView.swift \
    src/main.swift \
    -o "$BIN" \
    -framework Cocoa -framework IOKit

codesign --force --sign - "$APP" 2>/dev/null || true

echo "构建完成: $(pwd)/$APP"
echo "运行: open \"$(pwd)/$APP\""
