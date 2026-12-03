# 性能监控 · PerfMonitor

轻量级桌面性能监控悬浮窗（仿 MSI Afterburner 风格），纯系统 API 实现、零第三方依赖。三档尺寸、深色 / 液态玻璃双主题，支持 Windows、macOS、Linux。

- **Windows：v1.0**（完整版，含 GPU 模块）
- **macOS / Linux：V0.2**（提供可执行安装包，四模块）

## 截图

### 紧凑档（2×2 大数字）

| 深色 | 液态玻璃 |
|:---:|:---:|
| ![紧凑-深色](docs/screenshots/01-compact-dark.png) | ![紧凑-玻璃](docs/screenshots/02-compact-glass.png) |

### 标准档（进度条 + 明细）

| 深色 | 液态玻璃 |
|:---:|:---:|
| ![标准-深色](docs/screenshots/03-standard-dark.png) | ![标准-玻璃](docs/screenshots/04-standard-glass.png) |

### 统计图档（60 点历史折线）

| 深色 | 液态玻璃 |
|:---:|:---:|
| ![统计图-深色](docs/screenshots/05-charts-dark.png) | ![统计图-玻璃](docs/screenshots/06-charts-glass.png) |

## 特性

- 无边框圆角悬浮窗，始终置顶，拖动移动并记忆位置
- 三档尺寸一键切换：紧凑 2×2 / 标准进度条 / 统计图折线
- 两套主题：深色、液态玻璃（整体 82% 不透明度）
- Windows 五模块：CPU / GPU / 内存 / 磁盘 / 网络
- 底部实时显示 CPU / GPU 型号与运行状态
- 低占用：常驻内存约 11 MB，GDI+ 双缓冲自绘
- 托盘图标、右键菜单、开机自启（安装器可选）

## 平台对比

| 平台 | 模块 | 技术栈 | 构建方式 | 状态 |
|---|---|---|---|---|
| Windows | CPU / GPU / 内存 / 磁盘 / 网络 | C#（WinForms，.NET Framework 4.x） | `build.bat`（系统自带 csc，无需安装工具链） | **v1.0** |
| macOS | CPU / 内存 / 磁盘 / 网络 | Swift + AppKit + IOKit | [mac/build.sh](mac/build.sh)（swiftc） | V0.2 |
| Linux | CPU / 内存 / 磁盘 / 网络 | C + GTK3 + Cairo | [linux/build.sh](linux/build.sh)（gcc + gtk+-3.0） | V0.2 |

> macOS / Linux 没有驱动无关的统一 GPU 利用率接口（`powermetrics` 需 root，`nvidia-smi` / `rocm-smi` 为厂商专用），因此按平台实际情况提供四个模块，详见 [mac/README.md](mac/README.md) 与 [linux/README.md](linux/README.md)。

## 三档尺寸

| 档位 | SizeMode | 尺寸 | 内容 |
|---|---|---|---|
| 紧凑（2×2） | `0` | 250×168 | CPU / GPU / 内存 / 磁盘 四宫格大数字 |
| 标准（进度条） | `1` | 250×351 | 五模块进度条 + 明细（线程数、显存、温度、读写速度） |
| 统计图（折线） | `2` | 280×406 | 五模块 60 点历史折线，支持固定 0–100% 刻度或自适应量程 |

## 交互

- **左键拖动**：移动窗口，位置自动保存
- **标题栏按钮**：刷新频率（0.5 / 1 / 2 / 5 秒）、统计图量程切换、主题切换、始终置顶、档位切换
- **右键菜单**：显示 / 隐藏、档位切换、置顶、重置到屏幕左上角、退出
- **托盘图标**：悬停查看实时状态，菜单同右键

## 配置文件

各平台均在程序数据目录维护 `Monitor.ini`（Windows 为程序所在目录；macOS 为 `~/Library/Application Support/PerfMonitor`；Linux 为 `~/.config/PerfMonitor`）：

| 键 | 含义 | 默认 |
|---|---|---|
| `TopMost` | 始终置顶 | `1` |
| `SizeMode` | 档位：0 紧凑 / 1 标准 / 2 统计图 | `1` |
| `UpdateMs` | 采样间隔，自动吸附 500 / 1000 / 2000 / 5000 | `1000` |
| `ChartFixed` | 统计图固定 0–100% 刻度（0 为自适应） | `0` |
| `Positioned` / `X` / `Y` | 窗口位置记忆 | 屏幕左上 |
| `ThemeMode` | 0 深色 / 1 液态玻璃 | `0` |

## 构建

### Windows

```bat
build.bat        :: 生成 Monitor.exe（系统自带 csc，无需安装任何东西）
setup\build.bat  :: 生成 MonitorSetup.exe 安装包（内嵌 Monitor.exe）
```

### macOS

```sh
cd mac
chmod +x build.sh
./build.sh       # 生成 PerfMonitor.app
```

### Linux

```sh
sudo apt install build-essential libgtk-3-dev   # Debian / Ubuntu
cd linux
./build.sh       # 生成 PerfMonitor
```

## 安装（Windows）

双击 `MonitorSetup.exe` 安装到 `%LOCALAPPDATA%\Programs\PerfMonitor`，可选开机自启与桌面快捷方式；支持静默参数 `--silent`、`--startup=yes|no`、`--desktop=yes|no`、`--norun`。

## 安装（macOS / Linux）

预编译安装包由 GitHub Actions 在对应平台原生构建，见 [Releases](https://github.com/jamhenry/PerfMonitor/releases)。

- **macOS**：下载 `PerfMonitor-Mac-V0.2.zip`（通用二进制，Apple Silicon / Intel），解压后将 `PerfMonitor.app` 拖入「应用程序」。首次打开如被 Gatekeeper 拦截：右键 → 打开，或执行 `xattr -dr com.apple.quarantine /Applications/PerfMonitor.app`。
- **Linux**：下载 `PerfMonitor-Linux-x86_64-V0.2.tar.gz`，解压后执行 `./install.sh`（安装到 `~/.local/bin` 并注册应用菜单）。需要 GTK3 运行库（`sudo apt install libgtk-3-0`）与 glibc ≥ 2.35（Ubuntu 22.04+ / Debian 12+）。

## 实现原理

```
系统 API（注册表 / PDH / NVML / PerformanceCounter）
        │  每 1s（可调）采样
        ▼
   采样线程 ──► Snapshot 快照
        │
        ▼
   UI 定时器 30fps · 数值缓动逼近 ──► GDI+ 双缓冲自绘
```

## 目录结构

```
Monitor/
├─ src/                 Windows 源码（C#）
├─ setup/               自研安装器源码（C#）
├─ build.bat            Windows 构建脚本
├─ mac/                 macOS 源码（Swift + AppKit）
├─ linux/               Linux 源码（C + GTK3）
└─ docs/screenshots/    界面截图
```

## FAQ

**为什么 macOS / Linux 没有 GPU 模块？**
两个平台都没有驱动无关的公开利用率接口；私有 / 厂商工具需要 root 或额外安装，不适合零依赖的轻量悬浮窗。

**磁盘百分比怎么算？**
读写吞吐相对 500 MB/s 基线折算；Windows 取系统物理磁盘计数器。

**网络百分比怎么算？**
当前收发速率相对网卡协商速率的占比。

**会不会很吃内存？**
常驻工作集约 11 MB，并定期压缩回收。

**Linux 下窗口压不住 / 位置偏移？**
Wayland 会忽略窗口定位与置顶请求，建议在 X11 会话下运行。
