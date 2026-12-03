#!/bin/bash
# 性能监控 Linux 安装脚本：安装可执行文件并注册应用菜单
set -euo pipefail
cd "$(dirname "$0")"

if [ ! -x ./perfmonitor ]; then
    echo "[错误] 未找到可执行文件 perfmonitor" >&2
    exit 1
fi

BINDIR="$HOME/.local/bin"
APPDIR="$HOME/.local/share/applications"
mkdir -p "$BINDIR" "$APPDIR"

install -m 755 ./perfmonitor "$BINDIR/perfmonitor"
sed "s|EXEC_PATH|$BINDIR/perfmonitor|" perfmonitor.desktop > "$APPDIR/perfmonitor.desktop"

echo "已安装: $BINDIR/perfmonitor"
echo "应用菜单中可找到「性能监控」"
case ":$PATH:" in
    *":$BINDIR:"*) ;;
    *) echo "提示: $BINDIR 不在 PATH 中，终端启动前请先加入" ;;
esac
