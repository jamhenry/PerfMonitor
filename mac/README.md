# 性能监控 · macOS 版（V0.1）

Windows 版「性能监控」的 macOS 对应实现，界面布局、三档尺寸、深色 / 液态玻璃两套主题与交互方式全部保持一致。纯 Swift + AppKit + IOKit，无第三方依赖。

## 模块选择：CPU / 内存 / 磁盘 / 网络（无 GPU）

macOS（尤其是 Apple Silicon）**没有公开的 GPU 利用率接口**：

- `powermetrics` 能取 GPU 占用，但需要 root 权限，不适合一个常驻的轻量悬浮窗；
- Metal 的 `MTLDevice` 不提供利用率统计；
- 只有 Intel Mac 的私有 `IOAccelerator` 统计能读到近似值，跨平台不可用。

因此按 macOS 的实际情况选 4 个模块，正好铺满紧凑档（2×2）：

| 模块 | 数据来源 | 百分比含义 |
|---|---|---|
| CPU | `host_processor_info` 时钟滴答差分 | 所有核心非 idle 占比 |
| 内存 | `host_statistics64`：active + wired + compressor | 已用 / 物理内存 |
| 磁盘 | IOKit `IOBlockStorageDriver` 读写字节差分 | 读写带宽 / 500 MB/s 基准 |
| 网络 | `getifaddrs` 的 `en*` 物理接口字节差分 | 收发速率 / 接口协商速率（默认 1 Gbps） |

> 磁盘百分比是近似值：macOS 不公开磁盘忙时占比，用读写带宽折算；网络百分比按网卡协商速率（Wi-Fi 的 `ifi_baudrate` 即协商速率）折算。

## 构建

要求：macOS 11+，已安装 Xcode Command Line Tools（`xcode-select --install`）。

```bash
cd mac
chmod +x build.sh   # 若从 Windows 拷贝过来，先补执行权限
./build.sh          # 生成 PerfMonitor.app（或用 bash build.sh）
open PerfMonitor.app
```

## 使用

- 左键拖动移动位置；滚轮无效；位置 / 尺寸档位 / 主题 / 频率自动保存。
- 头部按钮（从左到右）：
  - 刷新频率选择（0.5 / 1 / 2 / 5 秒，下拉菜单才显示“秒”字）；
  - `100%`：统计图档固定 0–100% 刻度（否则自适应量程）；
  - 调色盘：深色 ↔ 液态玻璃主题切换；
  - 图钉：始终置顶开关；
  - 上 / 下箭头：三档尺寸切换（紧凑 2×2 → 标准进度条 → 统计图折线）。
- 右键：隐藏 / 显示、显示模式、始终置顶、重置到屏幕左上角、退出。
- 菜单栏：速度表图标，悬停显示当前 CPU / 内存 / 磁盘占比；应用本身不占 Dock（LSUIElement）。

## 配置

与 Windows 版同名的 ini，保存在：

```
~/Library/Application Support/PerfMonitor/Monitor.ini
```

键值：`TopMost`、`SizeMode`（0=紧凑 1=标准 2=统计图）、`UpdateMs`、`ChartFixed`、`Positioned`、`X`、`Y`、`ThemeMode`（0=深色 1=玻璃）。

## 说明

- 单实例保护（flock），重复启动不会开第二个窗口。
- Apple Silicon 上 CPU 型号显示为芯片名（如 `CPU M2 Pro`），Intel 上为细分型号。
- 无 GPU 行；若只面向 Intel Mac 且能接受私有 API，可再扩展 `IOAccelerator` 统计。
- 本工程在 Windows 上无法编译验证，首次构建请在 macOS 上进行。
