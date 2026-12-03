# 性能监控 · Linux 版（V0.1）

Windows 版「性能监控」的 Linux 对应实现（C + GTK3 + Cairo 自绘），界面布局、三档尺寸、深色 / 液态玻璃两套主题与交互方式与其他平台保持一致。除 GTK3 外无第三方依赖，指标全部来自 `/proc` 与 `/sys`。

## 模块选择：CPU / 内存 / 磁盘 / 网络（无 GPU）

Linux 没有驱动无关的统一 GPU 利用率接口：

- NVIDIA 要 `nvidia-smi`、AMD 要 `rocm-smi`、Intel 没有通用工具；
- 这些工具默认多数系统不装，闭源驱动版本差异大，不适合一个零依赖的轻量悬浮窗。

因此按 Linux 的实际情况选 4 个模块，正好铺满紧凑档（2×2）：

| 模块 | 数据来源 | 百分比含义 |
|---|---|---|
| CPU | `/proc/stat` 时钟滴答差分 | 所有核心非 idle 占比（不含 guest 重复计入） |
| 内存 | `/proc/meminfo`：MemTotal − MemAvailable | 已用 / 物理内存 |
| 磁盘 | `/proc/diskstats` 扇区差分（仅物理整盘：sd*/vd*/hd*/nvme*n*/mmcblk*） | 读写带宽 / 500 MB/s 基准 |
| 网络 | `/sys/class/net/*/statistics` 字节差分（排除 lo/veth/docker/br-/tun/wg 等虚拟接口） | 收发速率 / 网卡协商速率（`speed`，读不到按 1 Gbps） |

> 磁盘百分比是近似值：Linux 没有现成的“磁盘忙时占比”，用物理整盘读写带宽折算；网络百分比按网卡协商速率折算（Wi-Fi 显示的是当前连接速率）。

## 构建

要求：GTK ≥ 3.22（Ubuntu 20.04+ / Fedora 33+ / Arch 均可）。

```bash
# Debian / Ubuntu
sudo apt install build-essential libgtk-3-dev
# Fedora
sudo dnf install gcc gtk3-devel

cd linux
chmod +x build.sh   # 若从 Windows 拷贝过来，先补执行权限
./build.sh          # 生成 perfmonitor（或用 bash build.sh）
./perfmonitor
```

## 使用

- 左键拖动移动位置；位置 / 尺寸档位 / 主题 / 频率自动保存。
- 头部按钮（从左到右）：
  - 刷新频率选择（0.5 / 1 / 2 / 5 秒，下拉菜单才显示“秒”字）；
  - `100%`：统计图档固定 0–100% 刻度（否则自适应量程）；
  - 调色盘：深色 ↔ 液态玻璃主题切换（玻璃主题整窗 82% 不透明度）；
  - 图钉：始终置顶开关；
  - 上 / 下箭头：三档尺寸切换（紧凑 2×2 → 标准进度条 → 统计图折线）。
- 右键：隐藏 / 显示、显示模式、始终置顶、重置到屏幕左上角、退出。
- 单实例：重复启动会唤醒已有窗口（隐藏后再次启动即恢复显示）。
- 没有托盘图标：Linux 托盘生态不统一（GNOME 需插件、Wayland 下 `GtkStatusIcon` 失效），所以用右键菜单 + 二次启动唤回。

## 配置

与 Windows 版同名的 ini，保存在：

```
~/.config/PerfMonitor/Monitor.ini        # 遵循 $XDG_CONFIG_HOME
```

键值：`TopMost`、`SizeMode`（0=紧凑 1=标准 2=统计图）、`UpdateMs`、`ChartFixed`、`Positioned`、`X`、`Y`、`ThemeMode`（0=深色 1=玻璃）。

## 已知限制

- **Wayland**：合成器不允许应用自行定位/置顶窗口，`gtk_window_move` 与 keep-above 可能无效；建议使用 X11 会话（登录界面选 “Xorg”）。
- 窗口透明圆角依赖合成器（compositor），主流桌面默认开启。
- 多个物理网卡同时活跃（或 bond 与从属口同时存在）时，流量会按接口累加，可能偏大。
- 本工程在 Windows 上无法编译验证，首次构建请在 Linux 上进行。
