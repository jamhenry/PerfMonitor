#!/bin/bash
# ============================================================================
#  一键构建 perfmonitor（需要 gcc + GTK3 开发头文件）
#  Debian/Ubuntu: sudo apt install build-essential libgtk-3-dev
#  Fedora:        sudo dnf install gcc gtk3-devel
#  ============================================================================
set -euo pipefail
cd "$(dirname "$0")"

gcc -O2 -Wall -Wextra -o perfmonitor src/*.c \
    $(pkg-config --cflags --libs gtk+-3.0) -lm

echo "构建完成: $(pwd)/perfmonitor"
echo "运行: $(pwd)/perfmonitor"
