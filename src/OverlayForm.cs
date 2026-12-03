// ============================================================================
//  OverlayForm —— 左上角悬浮性能面板
//  · 三档尺寸：紧凑（2×2 瓷砖）/ 标准（进度条）/ 统计图（折线走势）
//  · 左上角为更新频率选择（0.5s / 1s / 2s / 5s）
//  · 右上角：主题（深色 / 液态玻璃）、图钉切换置顶、上/下箭头调节尺寸档位
//  · 拖动移动，右键菜单，托盘显示 / 隐藏 / 退出
// ============================================================================

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public sealed class OverlayForm : Form
{
    const int WM_SHOW_MONITOR = 0x8001;

    internal static readonly Color C_BgTop = Color.FromArgb(22, 29, 40);
    internal static readonly Color C_BgBottom = Color.FromArgb(10, 14, 20);
    internal static readonly Color C_Border = Color.FromArgb(40, 51, 66);
    internal static readonly Color C_TextMain = Color.FromArgb(231, 237, 246);
    internal static readonly Color C_TextDim = Color.FromArgb(140, 152, 170);
    internal static readonly Color C_TextFaint = Color.FromArgb(97, 110, 128);
    internal static readonly Color C_Accent = Color.FromArgb(82, 162, 255);
    internal static readonly Color C_Track = Color.FromArgb(31, 41, 55);
    internal static readonly Color C_Warn = Color.FromArgb(255, 94, 109);
    internal static readonly Color C_Live = Color.FromArgb(71, 224, 148);
    internal static readonly Color C_MenuBg = Color.FromArgb(20, 27, 37);
    internal static readonly Color C_MenuHover = Color.FromArgb(36, 48, 66);
    internal static readonly Color C_MenuBorder = Color.FromArgb(48, 61, 78);

    static readonly string[] MetricNames = { "CPU", "GPU", "内存", "磁盘", "网络" };
    static readonly Color[] MetricColors =
    {
        Color.FromArgb(82, 162, 255),
        Color.FromArgb(74, 222, 148),
        Color.FromArgb(173, 139, 255),
        Color.FromArgb(255, 179, 84),
        Color.FromArgb(70, 211, 232)
    };

    // 浅色玻璃背景上加深，保证对比度
    static readonly Color[] GlassMetricColors =
    {
        Color.FromArgb(28, 112, 245),
        Color.FromArgb(16, 154, 100),
        Color.FromArgb(124, 90, 234),
        Color.FromArgb(198, 126, 12),
        Color.FromArgb(6, 144, 172)
    };

    bool Glass { get { return cfg.ThemeMode == 1; } }

    Color BgTop { get { return Glass ? Color.FromArgb(252, 254, 255) : C_BgTop; } }
    Color BgBottom { get { return Glass ? Color.FromArgb(219, 232, 246) : C_BgBottom; } }
    Color BorderColor { get { return Glass ? Color.FromArgb(255, 255, 255, 205) : C_Border; } }
    Color TextMain { get { return Glass ? Color.FromArgb(24, 34, 48) : C_TextMain; } }
    Color TextDim { get { return Glass ? Color.FromArgb(82, 97, 118) : C_TextDim; } }
    Color TextFaint { get { return Glass ? Color.FromArgb(118, 133, 152) : C_TextFaint; } }
    Color AccentColor { get { return Glass ? Color.FromArgb(28, 110, 246) : C_Accent; } }
    Color TrackColor { get { return Glass ? Color.FromArgb(201, 215, 230) : C_Track; } }
    Color WarnColor { get { return Glass ? Color.FromArgb(226, 55, 74) : C_Warn; } }
    Color LiveColor { get { return Glass ? Color.FromArgb(10, 160, 102) : C_Live; } }
    Color MetricColor(int i) { return Glass ? GlassMetricColors[i] : MetricColors[i]; }
    Color HoverTint { get { return Glass ? Color.FromArgb(40, 80, 120) : Color.White; } }
    int CornerRadius
    {
        get { return S(Glass ? 18 : 16); }
    }

    readonly Config cfg;
    readonly Sampler sampler;
    readonly Timer ticker;

    NotifyIcon tray;
    Icon trayIcon;
    ContextMenuStrip menu;
    ContextMenuStrip freqMenu;
    ToolStripMenuItem showItem, topItem;
    ToolStripMenuItem modeMiniItem, modeBarsItem, modeChartItem;

    Font fLabel, fPct, fTileValue, fFreq, fDetail, fFooter, fLive;
    Font fIcon, fIconSmall;

    readonly double[] target = new double[5];
    readonly double[] shown = new double[5];
    readonly bool[] available = new bool[5];
    readonly string[] detailText = new string[5];

    const int HistoryPoints = 60;
    readonly double[][] history = new double[5][];
    readonly int[] histHead = new int[5];
    readonly int[] histCount = new int[5];

    long lastSampleId = -1;
    bool sampleReady;
    string gpuName = "";
    readonly string cpuShort;
    DateTime lastTrayText = DateTime.MinValue;

    bool hoverTheme, hoverPin, hoverFreq, hoverUp, hoverDown, hoverScale;
    bool pressedTheme, pressedPin, pressedFreq, pressedUp, pressedDown, pressedScale;
    bool dragging;
    bool dragMoved;
    Point dragStartCursor;
    Point dragStartLocation;

    bool stopped;
    DateTime nextTrimAt = DateTime.UtcNow.AddSeconds(12);
    bool startupTrimDone;
    int trimRunning;

    public OverlayForm(Config config)
    {
        cfg = config;

        Text = "性能监控";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = C_BgBottom;
        DoubleBuffered = true;
        TopMost = cfg.TopMost;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        BuildFonts();
        cpuShort = ChipInfo.ShortChip(ChipInfo.CpuName());
        for (int i = 0; i < detailText.Length; i++) detailText[i] = "正在采样…";
        for (int i = 0; i < history.Length; i++) history[i] = new double[HistoryPoints];
        BuildMenu();
        BuildFreqMenu();
        ApplyInitialLayout();
        ApplyTheme();

        sampler = new Sampler();
        sampler.IntervalMs = cfg.UpdateMs;
        sampler.Start();

        BuildTray();

        ticker = new Timer();
        ticker.Interval = 40;
        ticker.Tick += OnTick;
        ticker.Start();
    }

    protected override bool ShowWithoutActivation
    {
        get { return true; }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    // ------------------------------------------------------------------
    //  初始化
    // ------------------------------------------------------------------
    void BuildFonts()
    {
        fLabel = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        fPct = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        fTileValue = new Font("Segoe UI", 13f, FontStyle.Bold);
        fFreq = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Bold);
        fDetail = new Font("Microsoft YaHei UI", 7.5f);
        fFooter = new Font("Microsoft YaHei UI", 7.2f);
        fLive = new Font("Segoe UI", 7f, FontStyle.Bold);

        bool hasIconFont = false;
        foreach (FontFamily family in FontFamily.Families)
        {
            if (string.Equals(family.Name, "Segoe MDL2 Assets", StringComparison.OrdinalIgnoreCase))
            {
                hasIconFont = true;
                break;
            }
        }
        if (hasIconFont)
        {
            fIcon = new Font("Segoe MDL2 Assets", 9.5f);
            fIconSmall = new Font("Segoe MDL2 Assets", 7.5f);
        }
    }

    void BuildMenu()
    {
        menu = new ContextMenuStrip();
        menu.Font = new Font("Microsoft YaHei UI", 9f);
        menu.Renderer = new MonitorMenuRenderer();
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = true;
        menu.BackColor = C_MenuBg;
        menu.ForeColor = C_TextMain;
        menu.Padding = new Padding(3);
        menu.DropShadowEnabled = true;

        showItem = new ToolStripMenuItem("隐藏监控");
        showItem.Click += delegate { ToggleVisible(); };

        ToolStripMenuItem modeMenu = new ToolStripMenuItem("显示模式");
        modeMiniItem = new ToolStripMenuItem("紧凑（2×2）");
        modeMiniItem.Click += delegate { SetMode(0); };
        modeBarsItem = new ToolStripMenuItem("标准（进度条）");
        modeBarsItem.Click += delegate { SetMode(1); };
        modeChartItem = new ToolStripMenuItem("统计图（折线）");
        modeChartItem.Click += delegate { SetMode(2); };
        modeMenu.DropDownItems.Add(modeMiniItem);
        modeMenu.DropDownItems.Add(modeBarsItem);
        modeMenu.DropDownItems.Add(modeChartItem);

        topItem = new ToolStripMenuItem("始终置顶");
        topItem.Click += delegate { ToggleTopMost(); };

        ToolStripMenuItem resetItem = new ToolStripMenuItem("重置到屏幕左上角");
        resetItem.Click += delegate { ResetPosition(); };

        ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += delegate { Close(); };

        menu.Items.Add(showItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(modeMenu);
        menu.Items.Add(topItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(resetItem);
        menu.Items.Add(exitItem);
        menu.Opening += delegate { UpdateMenuState(); };

        ContextMenuStrip = menu;
        UpdateMenuState();
    }

    void BuildTray()
    {
        try { trayIcon = CreateAppIcon(); }
        catch { trayIcon = (Icon)SystemIcons.Application.Clone(); }

        Icon = trayIcon;
        tray = new NotifyIcon();
        tray.Icon = trayIcon;
        tray.Text = "性能监控";
        tray.Visible = true;
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { ToggleVisible(); };
    }

    void ApplyInitialLayout()
    {
        Size size = MeasureSize(cfg.SizeMode);
        int left, top;

        bool valid = cfg.Positioned
            && IsOnAnyScreen(new Rectangle(cfg.X, cfg.Y, size.Width, size.Height));

        if (valid)
        {
            left = cfg.X;
            top = cfg.Y;
        }
        else
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            left = wa.Left + S(16);
            top = wa.Top + S(16);
            cfg.Positioned = true;
            cfg.X = left;
            cfg.Y = top;
            cfg.Save();
        }

        ClampToScreen(ref left, ref top, size);

        SetBounds(left, top, size.Width, size.Height);
        UpdateRoundedRegion();
    }

    // ------------------------------------------------------------------
    //  尺寸与布局
    // ------------------------------------------------------------------
    int S(int value)
    {
        return (int)Math.Round(value * DeviceDpi / 96.0);
    }

    int HeaderHeight { get { return S(42); } }
    int FooterHeight { get { return S(27); } }
    int PadX { get { return S(15); } }

    int LineHeight { get { return Math.Max(fLabel.Height, fPct.Height); } }

    int RowHeight
    {
        get { return S(6) + LineHeight + S(4) + S(5) + S(3) + fDetail.Height + S(6); }
    }

    int ChartHeight { get { return S(34); } }

    int ChartRowHeight
    {
        get { return S(4) + LineHeight + S(2) + ChartHeight + S(8); }
    }

    int TileHeight { get { return S(54); } }
    int TileGap { get { return S(8); } }

    Size MeasureSize(int mode)
    {
        if (mode <= 0)
            return new Size(S(250), HeaderHeight + S(4) + TileHeight * 2 + TileGap + S(6));
        int width = S(mode >= 2 ? 280 : 250);
        if (mode >= 2)
            return new Size(width, HeaderHeight + S(2) + ChartRowHeight * 5 + FooterHeight);
        return new Size(width, HeaderHeight + S(2) + RowHeight * 5 + FooterHeight);
    }

    int BtnSize { get { return S(24); } }

    Rectangle RightSlot
    {
        get { return new Rectangle(Width - PadX - BtnSize, (HeaderHeight - BtnSize) / 2, BtnSize, BtnSize); }
    }

    Rectangle PrevSlot(Rectangle r)
    {
        return new Rectangle(r.Left - BtnSize - S(4), r.Top, BtnSize, BtnSize);
    }

    // 紧凑档：下(放大)；标准档：上(缩小) + 下(放大)；统计图档：仅上
    Rectangle DownRect { get { return cfg.SizeMode <= 1 ? RightSlot : Rectangle.Empty; } }

    Rectangle UpRect
    {
        get
        {
            if (cfg.SizeMode == 2) return RightSlot;
            if (cfg.SizeMode == 1) return PrevSlot(RightSlot);
            return Rectangle.Empty;
        }
    }

    Rectangle PinRect
    {
        get { return cfg.SizeMode == 1 ? PrevSlot(PrevSlot(RightSlot)) : PrevSlot(RightSlot); }
    }

    Rectangle ThemeRect
    {
        get { return PrevSlot(PinRect); }
    }

    Rectangle FreqRect
    {
        get
        {
            int x = PadX + S(26);
            int textW = TextRenderer.MeasureText(FreqLabel(), fFreq,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            // 图标 + 数字 + 小箭头随文字宽度收紧
            int w = S(3) + S(11) + S(2) + textW + S(3) + S(11) + S(1);
            int max = ThemeRect.Left - S(6) - x;
            if (w > max) w = Math.Max(S(28), max);
            int h = S(21);
            return new Rectangle(x, (HeaderHeight - h) / 2, w, h);
        }
    }

    // 统计图档专属：折线刻度 自适应 / 固定 0-100% 切换
    Rectangle ScaleRect
    {
        get
        {
            if (cfg.SizeMode != 2) return Rectangle.Empty;
            int w = S(38);
            int h = S(21);
            Rectangle theme = ThemeRect;
            int left = theme.Left - w - S(4);
            if (left < FreqRect.Right + S(4)) return Rectangle.Empty;
            return new Rectangle(left, (HeaderHeight - h) / 2, w, h);
        }
    }

    bool IsOnAnyScreen(Rectangle r)
    {
        foreach (Screen screen in Screen.AllScreens)
        {
            Rectangle hit = Rectangle.Intersect(r, screen.WorkingArea);
            if (hit.Width >= 40 && hit.Height >= 20) return true;
        }
        return false;
    }

    void ClampToScreen(ref int left, ref int top, Size size)
    {
        Point probe = new Point(left + Math.Min(S(20), Math.Max(0, size.Width / 2)),
            top + Math.Min(S(20), Math.Max(0, size.Height / 2)));
        Screen screen = Screen.FromPoint(probe);
        if (screen == null) screen = Screen.PrimaryScreen;

        Rectangle wa = screen.WorkingArea;
        left = Math.Max(wa.Left, Math.Min(left, wa.Right - size.Width));
        top = Math.Max(wa.Top, Math.Min(top, wa.Bottom - size.Height));
    }

    void UpdateRoundedRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using (GraphicsPath path = RoundedRect(new Rectangle(0, 0, Width, Height), CornerRadius))
        {
            Region old = Region;
            Region = new Region(path);
            if (old != null) old.Dispose();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRoundedRegion();
    }

    // ------------------------------------------------------------------
    //  数据刷新
    // ------------------------------------------------------------------
    void OnTick(object sender, EventArgs e)
    {
        if (!Visible) return;

        if (DateTime.UtcNow >= nextTrimAt)
        {
            nextTrimAt = DateTime.UtcNow.AddSeconds(120);
            TrimMemory(!startupTrimDone);
            startupTrimDone = true;
        }

        MetricSnapshot snap = sampler.Latest;
        bool redraw = false;

        if (snap.Id != lastSampleId)
        {
            lastSampleId = snap.Id;
            sampleReady = snap.Ready;

            target[0] = snap.CpuPercent;
            target[1] = snap.GpuPercent;
            target[2] = snap.RamPercent;
            target[3] = snap.DiskPercent;
            target[4] = snap.NetPercent;

            available[0] = snap.Ready;
            available[1] = snap.GpuAvailable;
            available[2] = snap.Ready;
            available[3] = snap.DiskAvailable;
            available[4] = snap.NetAvailable;

            if (!string.IsNullOrEmpty(snap.GpuName)) gpuName = snap.GpuName;
            if (cfg.SizeMode >= 1) BuildDetails(snap);

            for (int i = 0; i < 5; i++)
            {
                history[i][histHead[i]] = available[i] ? Clamp(target[i], 0, 100) : 0;
                histHead[i] = (histHead[i] + 1) % HistoryPoints;
                if (histCount[i] < HistoryPoints) histCount[i]++;
            }
            redraw = true;
        }

        for (int i = 0; i < shown.Length; i++)
        {
            double diff = target[i] - shown[i];
            if (Math.Abs(diff) <= 0.01) continue;
            if (Math.Abs(diff) < 0.3) shown[i] = target[i];
            else shown[i] += diff * 0.28;
            redraw = true;
        }

        if (redraw) Invalidate();

        if (sampleReady && (DateTime.UtcNow - lastTrayText).TotalSeconds >= 2.5)
            UpdateTrayText(snap);
    }

    void BuildDetails(MetricSnapshot snap)
    {
        if (!snap.Ready)
        {
            for (int i = 0; i < detailText.Length; i++) detailText[i] = "正在采样…";
            return;
        }

        detailText[0] = snap.CpuThreads + " 个逻辑处理器";

        if (!snap.GpuAvailable)
        {
            detailText[1] = string.IsNullOrEmpty(snap.GpuNote) ? "GPU 数据不可用" : snap.GpuNote;
        }
        else
        {
            string gpu = "";
            if (snap.GpuMemValid)
                gpu = "显存 " + F1(snap.GpuMemUsedGb) + " / " + F1(snap.GpuMemTotalGb) + " GB";
            if (snap.GpuTempValid)
                gpu += (gpu.Length > 0 ? " · " : "") + F0(snap.GpuTempC) + " °C";
            if (gpu.Length == 0) gpu = "GPU 实时利用率";
            detailText[1] = gpu;
        }

        detailText[2] = "已用 " + F1(snap.RamUsedGb) + " / " + F1(snap.RamTotalGb) + " GB";

        if (snap.DiskAvailable)
            detailText[3] = "读 " + F1(snap.DiskReadMbps) + " MB/s · 写 " + F1(snap.DiskWriteMbps) + " MB/s";
        else
            detailText[3] = "磁盘计数器不可用";

        if (snap.NetAvailable)
            detailText[4] = "↓ " + F1(snap.NetDownMbps) + " Mbps   ↑ " + F1(snap.NetUpMbps) + " Mbps";
        else
            detailText[4] = "无活动网络";
    }

    void UpdateTrayText(MetricSnapshot snap)
    {
        lastTrayText = DateTime.UtcNow;
        if (tray == null) return;

        string gpu = snap.GpuAvailable ? Pct(snap.GpuPercent) : "—";
        string text = "性能监控 · CPU " + Pct(snap.CpuPercent)
            + " · GPU " + gpu + " · 内存 " + Pct(snap.RamPercent);
        if (text.Length > 63) text = text.Substring(0, 63);
        try { tray.Text = text; }
        catch { }
    }

    // ------------------------------------------------------------------
    //  绘制
    // ------------------------------------------------------------------
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using (GraphicsPath path = RoundedRect(outer, CornerRadius))
        {
            using (LinearGradientBrush bg = new LinearGradientBrush(
                new Rectangle(0, 0, Width, Height), BgTop, BgBottom, Glass ? 120f : 90f))
                g.FillPath(bg, path);

            if (Glass)
            {
                GraphicsState state = g.Save();
                g.SetClip(path);

                // 左上镜面光斑
                using (GraphicsPath bloom = new GraphicsPath())
                {
                    bloom.AddEllipse(-Width * 0.25f, -Height * 0.35f, Width * 1.1f, Height * 0.8f);
                    using (PathGradientBrush pb = new PathGradientBrush(bloom))
                    {
                        pb.CenterColor = Color.FromArgb(85, 255, 255, 255);
                        pb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                        g.FillPath(pb, bloom);
                    }
                }

                // 右下冷色液态折射
                using (GraphicsPath tint = new GraphicsPath())
                {
                    tint.AddEllipse(Width * 0.45f, Height * 0.45f, Width * 0.9f, Height * 0.8f);
                    using (PathGradientBrush pb = new PathGradientBrush(tint))
                    {
                        pb.CenterColor = Color.FromArgb(26, 120, 190, 255);
                        pb.SurroundColors = new Color[] { Color.FromArgb(0, 120, 190, 255) };
                        g.FillPath(pb, tint);
                    }
                }

                g.Restore(state);
            }

            using (Pen border = new Pen(BorderColor, 1f))
                g.DrawPath(border, path);
        }

        Color sheen = Glass ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(16, 255, 255, 255);
        using (Pen highlight = new Pen(sheen, 1f))
            g.DrawLine(highlight, S(24), 0.5f, Width - S(24), 0.5f);

        DrawHeader(g);
        if (cfg.SizeMode == 0) DrawCompactGrid(g);
        else if (cfg.SizeMode >= 2) DrawCharts(g);
        else DrawRows(g);
        if (cfg.SizeMode > 0) DrawFooter(g);
    }

    void DrawHeader(Graphics g)
    {
        int pad = PadX;
        int headerH = HeaderHeight;

        Color sepColor = Glass ? Color.FromArgb(36, 70, 105, 145) : Color.FromArgb(30, 255, 255, 255);
        using (Pen line = new Pen(sepColor, 1f))
            g.DrawLine(line, pad, headerH - 0.5f, Width - pad, headerH - 0.5f);

        int logoSize = S(18);
        Rectangle logoRect = new Rectangle(pad, (headerH - logoSize) / 2, logoSize, logoSize);
        using (GraphicsPath lp = RoundedRect(logoRect, S(5)))
        {
            using (SolidBrush lb = new SolidBrush(Glass
                ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(30, 40, 55)))
                g.FillPath(lb, lp);
            if (Glass)
                using (Pen lbp = new Pen(Color.FromArgb(170, 255, 255, 255), 1f))
                    g.DrawPath(lbp, lp);
        }
        int baseY = logoRect.Bottom - S(4);
        DrawMiniBar(g, logoRect.Left + S(4), baseY, S(2), S(5), MetricColor(0));
        DrawMiniBar(g, logoRect.Left + S(8), baseY, S(2), S(9), MetricColor(1));
        DrawMiniBar(g, logoRect.Left + S(12), baseY, S(2), S(7), MetricColor(2));

        DrawFreqSelector(g);
        DrawScaleToggle(g);

        int themeAlpha = pressedTheme ? 34 : (hoverTheme ? 22 : (Glass ? 26 : 0));
        if (themeAlpha > 0)
        {
            using (GraphicsPath p = RoundedRect(ThemeRect, S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(themeAlpha, AccentColor)))
                g.FillPath(b, p);
        }

        int pinAlpha = cfg.TopMost ? 42 : (hoverPin ? 22 : 0);
        if (pressedPin) pinAlpha = Math.Min(70, pinAlpha + 18);
        if (pinAlpha > 0)
        {
            using (GraphicsPath p = RoundedRect(PinRect, S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(pinAlpha, AccentColor)))
                g.FillPath(b, p);
        }

        if (!UpRect.IsEmpty && (hoverUp || pressedUp))
        {
            int alpha = pressedUp ? 30 : 16;
            using (GraphicsPath p = RoundedRect(UpRect, S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, HoverTint)))
                g.FillPath(b, p);
        }
        if (!DownRect.IsEmpty && (hoverDown || pressedDown))
        {
            int alpha = pressedDown ? 30 : 16;
            using (GraphicsPath p = RoundedRect(DownRect, S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, HoverTint)))
                g.FillPath(b, p);
        }

        Color themeColor = (hoverTheme || pressedTheme) ? TextMain
            : (Glass ? AccentColor : TextDim);
        DrawThemeIcon(g, ThemeRect, themeColor);

        Color pinColor = cfg.TopMost ? AccentColor : (hoverPin ? TextMain : TextDim);
        DrawPin(g, PinRect, pinColor);

        if (!UpRect.IsEmpty)
            DrawChevron(g, UpRect, (hoverUp || pressedUp) ? TextMain : TextDim, true);
        if (!DownRect.IsEmpty)
            DrawChevron(g, DownRect, (hoverDown || pressedDown) ? TextMain : TextDim, false);
    }

    // 更新频率选择：⟳ 1 秒 ▾
    void DrawFreqSelector(Graphics g)
    {
        Rectangle r = FreqRect;
        if (r.IsEmpty) return;

        int alpha = pressedFreq ? 30 : (hoverFreq ? 16 : 0);
        if (alpha > 0)
        {
            using (GraphicsPath p = RoundedRect(r, S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, HoverTint)))
                g.FillPath(b, p);
        }

        Color c = (hoverFreq || pressedFreq) ? TextMain : TextDim;

        int iconSize = S(11);
        Rectangle iconRect = new Rectangle(r.Left + S(3), r.Top + (r.Height - iconSize) / 2, iconSize, iconSize);
        if (fIconSmall != null)
        {
            TextRenderer.DrawText(g, "\uE72C", fIconSmall, iconRect, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        else
        {
            using (Pen pen = new Pen(c, 1f))
                g.DrawArc(pen, iconRect.Left + 1, iconRect.Top + 1, iconSize - 2, iconSize - 2, -60, 300);
        }

        int caretW = S(11);
        Rectangle caretRect = new Rectangle(r.Right - caretW - S(1), r.Top, caretW, r.Height);
        int cx = caretRect.Left + caretRect.Width / 2;
        int cy = caretRect.Top + caretRect.Height / 2;
        using (SolidBrush cb = new SolidBrush(c))
            g.FillPolygon(cb, new Point[]
            {
                new Point(cx - S(3), cy - S(1)),
                new Point(cx + S(3), cy - S(1)),
                new Point(cx, cy + S(2))
            });

        Rectangle textRect = new Rectangle(iconRect.Right + S(2), r.Top,
            Math.Max(0, caretRect.Left - iconRect.Right - S(4)), r.Height);
        TextRenderer.DrawText(g, FreqLabel(), fFreq, textRect, c,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    string FreqLabel()
    {
        if (cfg.UpdateMs < 1000) return "0.5";
        return (cfg.UpdateMs / 1000).ToString(CultureInfo.InvariantCulture);
    }

    // 刻度假定：亮起 = 固定 0-100%，熄灭 = 自适应量程
    void DrawScaleToggle(Graphics g)
    {
        Rectangle r = ScaleRect;
        if (r.IsEmpty) return;

        bool on = cfg.ChartFixed;
        int alpha = pressedScale ? 34 : (hoverScale ? 22 : (on ? 34 : 0));
        if (alpha > 0)
        {
            using (GraphicsPath p = RoundedRect(r, S(6)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha,
                on ? AccentColor : HoverTint)))
                g.FillPath(b, p);
        }

        Color c = on ? AccentColor : ((hoverScale || pressedScale) ? TextMain : TextDim);
        TextRenderer.DrawText(g, "100%", fFreq, r, c,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    void DrawRows(Graphics g)
    {
        int pad = PadX;
        int inner = Width - pad * 2;
        int y = HeaderHeight + S(2);
        int rowH = RowHeight;
        int lineH = LineHeight;
        int top = S(6);
        int barGap = S(4);
        int barH = S(5);
        Font labelFont = fLabel;
        Font pctFont = fPct;

        for (int i = 0; i < MetricNames.Length; i++)
        {
            int lineY = y + top;
            int barY = lineY + lineH + barGap;

            float capsuleH = Math.Min(S(12), lineH - S(4));
            RectangleF marker = new RectangleF(pad, lineY + (lineH - capsuleH) / 2f, S(3), capsuleH);
            using (GraphicsPath mp = RoundedRect(marker, Math.Max(1f, S(2) / 2f)))
            using (SolidBrush mb = new SolidBrush(Color.FromArgb(190, MetricColor(i))))
                g.FillPath(mb, mp);

            int textX = pad + S(10);
            int labelW = inner - S(10) - S(52);
            TextRenderer.DrawText(g, MetricNames[i], labelFont,
                new Rectangle(textX, lineY, labelW, lineH), TextMain,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            bool hasValue = sampleReady && available[i];
            string pctText = hasValue ? Pct(shown[i]) : "—";
            Color pctColor = !hasValue ? TextFaint
                : (shown[i] >= 90 ? WarnColor : MetricColor(i));
            TextRenderer.DrawText(g, pctText, pctFont,
                new Rectangle(pad, lineY, inner, lineH), pctColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            Rectangle trackRect = new Rectangle(pad, barY, inner, barH);
            using (GraphicsPath tp = RoundedRect(trackRect, barH / 2f))
            using (SolidBrush tb = new SolidBrush(TrackColor))
                g.FillPath(tb, tp);

            double value = hasValue ? Clamp(shown[i], 0, 100) : 0;
            int fillW = (int)Math.Round(inner * value / 100.0);
            if (fillW > 0)
            {
                fillW = Math.Max(barH, fillW);
                if (fillW > inner) fillW = inner;
                Rectangle fillRect = new Rectangle(pad, barY, fillW, barH);
                Color fillColor = hasValue && shown[i] >= 90 ? WarnColor : MetricColor(i);
                Color fillLight = Lighten(fillColor, Glass ? 24 : 34);
                using (GraphicsPath fp = RoundedRect(fillRect, barH / 2f))
                using (LinearGradientBrush fb = new LinearGradientBrush(
                    new Rectangle(fillRect.X, fillRect.Y, fillRect.Width, Math.Max(1, fillRect.Height)),
                    fillLight, fillColor, 90f))
                    g.FillPath(fb, fp);
            }

            int detailY = barY + barH + S(3);
            TextRenderer.DrawText(g, detailText[i] ?? "", fDetail,
                new Rectangle(textX, detailY, inner - S(10), fDetail.Height + S(2)),
                TextDim, TextFormatFlags.Left | TextFormatFlags.Top
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            y += rowH;
        }
    }

    // 紧凑档：2×2 瓷砖网格（CPU / GPU / 内存 / 磁盘）
    void DrawCompactGrid(Graphics g)
    {
        int pad = PadX;
        int inner = Width - pad * 2;
        int cellW = (inner - TileGap) / 2;
        int top = HeaderHeight + S(4);

        for (int i = 0; i < 4; i++)
        {
            Rectangle cell = new Rectangle(
                pad + (i % 2) * (cellW + TileGap),
                top + (i / 2) * (TileHeight + TileGap),
                cellW, TileHeight);
            DrawTile(g, cell, i);
        }
    }

    void DrawTile(Graphics g, Rectangle cell, int idx)
    {
        using (GraphicsPath tp = RoundedRect(cell, S(10)))
        {
            using (SolidBrush tb = new SolidBrush(Glass
                ? Color.FromArgb(54, 255, 255, 255)
                : Color.FromArgb(13, 255, 255, 255)))
                g.FillPath(tb, tp);
            if (Glass)
                using (Pen bp = new Pen(Color.FromArgb(110, 255, 255, 255), 1f))
                    g.DrawPath(bp, tp);
        }

        int x = cell.Left + S(11);
        int lineY = cell.Top + S(7);

        float capsuleH = Math.Min(S(11), fLabel.Height - S(4));
        RectangleF marker = new RectangleF(x, lineY + (fLabel.Height - capsuleH) / 2f, S(3), capsuleH);
        using (GraphicsPath mp = RoundedRect(marker, Math.Max(1f, S(2) / 2f)))
        using (SolidBrush mb = new SolidBrush(Color.FromArgb(190, MetricColor(idx))))
            g.FillPath(mb, mp);

        TextRenderer.DrawText(g, MetricNames[idx], fLabel,
            new Rectangle(x + S(8), lineY, cell.Width - S(19), fLabel.Height), TextMain,
            TextFormatFlags.Left | TextFormatFlags.Top
            | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        bool hasValue = sampleReady && available[idx];
        string pctText = hasValue ? Pct(shown[idx]) : "—";
        Color pctColor = !hasValue ? TextFaint
            : (shown[idx] >= 90 ? WarnColor : MetricColor(idx));
        int valueY = lineY + fLabel.Height + S(1);
        TextRenderer.DrawText(g, pctText, fTileValue,
            new Rectangle(x - S(1), valueY, cell.Width - S(19), cell.Bottom - S(5) - valueY),
            pctColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPadding);
    }

    // 统计图档：每项一条最近 HistoryPoints 个采样点的折线走势
    void DrawCharts(Graphics g)
    {
        int pad = PadX;
        int inner = Width - pad * 2;
        int y = HeaderHeight + S(2);

        for (int i = 0; i < MetricNames.Length; i++)
        {
            int lineY = y + S(4);

            float capsuleH = Math.Min(S(12), LineHeight - S(4));
            RectangleF marker = new RectangleF(pad, lineY + (LineHeight - capsuleH) / 2f, S(3), capsuleH);
            using (GraphicsPath mp = RoundedRect(marker, Math.Max(1f, S(2) / 2f)))
            using (SolidBrush mb = new SolidBrush(Color.FromArgb(190, MetricColor(i))))
                g.FillPath(mb, mp);

            int textX = pad + S(10);
            int labelW = inner - S(10) - S(52);
            TextRenderer.DrawText(g, MetricNames[i], fLabel,
                new Rectangle(textX, lineY, labelW, LineHeight), TextMain,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            int labelWidth = TextRenderer.MeasureText(g, MetricNames[i], fLabel,
                new Size(int.MaxValue, LineHeight),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            int detailX = textX + labelWidth + S(6);
            int detailW = pad + inner - S(52) - detailX;
            if (detailW > S(20))
                TextRenderer.DrawText(g, detailText[i] ?? "", fDetail,
                    new Rectangle(detailX, lineY, detailW, LineHeight), TextDim,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            bool hasValue = sampleReady && available[i];
            string pctText = hasValue ? Pct(shown[i]) : "—";
            Color pctColor = !hasValue ? TextFaint
                : (shown[i] >= 90 ? WarnColor : MetricColor(i));
            TextRenderer.DrawText(g, pctText, fPct,
                new Rectangle(pad, lineY, inner, LineHeight), pctColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            Rectangle chartRect = new Rectangle(pad, lineY + LineHeight + S(2), inner, ChartHeight);
            DrawChart(g, chartRect, i);

            y += ChartRowHeight;
        }
    }

    void DrawChart(Graphics g, Rectangle rect, int idx)
    {
        bool hot = sampleReady && available[idx] && shown[idx] >= 90;
        Color col = hot ? WarnColor : MetricColor(idx);

        using (GraphicsPath bgp = RoundedRect(rect, S(6)))
        {
            using (SolidBrush bg = new SolidBrush(Glass
                ? Color.FromArgb(40, 255, 255, 255)
                : Color.FromArgb(12, 255, 255, 255)))
                g.FillPath(bg, bgp);
            using (Pen bp = new Pen(Color.FromArgb(Glass ? 90 : 75, col), 1f))
                g.DrawPath(bp, bgp);
        }

        using (Pen grid = new Pen(Color.FromArgb(Glass ? 22 : 16, TrackColor), 1f))
        {
            for (int k = 1; k <= 3; k++)
            {
                float gy = rect.Top + rect.Height * k / 4f;
                g.DrawLine(grid, rect.Left + S(4), gy, rect.Right - S(4), gy);
            }
        }

        int count = histCount[idx];
        if (count < 2) return;

        double peak = 0;
        for (int j = 0; j < count; j++)
        {
            double v = HistAt(idx, j);
            if (v > peak) peak = v;
        }
        double ymax;
        if (cfg.ChartFixed)
        {
            ymax = 100;
        }
        else
        {
            ymax = Math.Ceiling(Math.Max(peak, 1.0) / 10.0) * 10.0;
            if (ymax < 10) ymax = 10;
            if (ymax > 100) ymax = 100;
        }

        float inset = S(3);
        float plotH = rect.Height - inset * 2f;
        float baseY = rect.Bottom - inset;
        float step = (rect.Width - S(8)) / (float)(HistoryPoints - 1);
        float x0 = rect.Right - S(4) - step * (count - 1);

        PointF[] pts = new PointF[count];
        for (int j = 0; j < count; j++)
        {
            double v = Clamp(HistAt(idx, j), 0, ymax);
            pts[j] = new PointF(x0 + step * j, baseY - (float)(v / ymax) * plotH);
        }

        using (GraphicsPath fp = new GraphicsPath())
        {
            fp.AddLines(pts);
            fp.AddLine(pts[count - 1], new PointF(pts[count - 1].X, baseY));
            fp.AddLine(new PointF(pts[count - 1].X, baseY), new PointF(pts[0].X, baseY));
            fp.CloseFigure();
            Rectangle gradRect = new Rectangle(rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height));
            using (LinearGradientBrush fb = new LinearGradientBrush(
                gradRect, Color.FromArgb(Glass ? 50 : 66, col), Color.FromArgb(0, col), 90f))
                g.FillPath(fb, fp);
        }

        using (Pen line = new Pen(col, 1.6f))
        {
            line.LineJoin = LineJoin.Round;
            line.StartCap = LineCap.Round;
            line.EndCap = LineCap.Round;
            g.DrawLines(line, pts);
        }

        PointF head = pts[count - 1];
        using (SolidBrush hb = new SolidBrush(col))
            g.FillEllipse(hb, head.X - S(2), head.Y - S(2), S(4), S(4));
    }

    double HistAt(int idx, int j)
    {
        int n = histCount[idx];
        int start = (histHead[idx] - n + HistoryPoints) % HistoryPoints;
        return history[idx][(start + j) % HistoryPoints];
    }

    void ClearHistory()
    {
        for (int i = 0; i < 5; i++)
        {
            histHead[i] = 0;
            histCount[i] = 0;
            Array.Clear(history[i], 0, HistoryPoints);
        }
    }

    void DrawFooter(Graphics g)
    {
        int pad = PadX;
        int footerY = Height - FooterHeight;
        Color lineColor = Glass ? Color.FromArgb(30, 70, 105, 145) : Color.FromArgb(24, 255, 255, 255);
        using (Pen line = new Pen(lineColor, 1f))
            g.DrawLine(line, pad, footerY + 0.5f, Width - pad, footerY + 0.5f);

        string gpuShort = ChipInfo.ShortChip(gpuName);
        string text = "系统性能监控";
        if (cpuShort.Length > 0 && gpuShort.Length > 0)
            text = "CPU " + cpuShort + " · GPU " + gpuShort;
        TextRenderer.DrawText(g, text, fFooter,
            new Rectangle(pad, footerY, Width - pad * 2 - S(48), FooterHeight), TextFaint,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        int liveW = S(30);
        Rectangle liveRect = new Rectangle(Width - pad - liveW, footerY, liveW, FooterHeight);
        using (SolidBrush dot = new SolidBrush(LiveColor))
            g.FillEllipse(dot, liveRect.Left - S(8), footerY + FooterHeight / 2f - S(2), S(4), S(4));
        TextRenderer.DrawText(g, "LIVE", fLive, liveRect, LiveColor,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    static void DrawMiniBar(Graphics g, int x, int bottom, int w, int h, Color color)
    {
        using (GraphicsPath p = RoundedRect(new RectangleF(x, bottom - h, w, h), w / 2f))
        using (SolidBrush b = new SolidBrush(color))
            g.FillPath(b, p);
    }

    void DrawPin(Graphics g, Rectangle rect, Color color)
    {
        if (fIcon != null)
        {
            TextRenderer.DrawText(g, "\uE718", fIcon, rect, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            return;
        }

        // 字体缺失时的简易图钉
        int cx = rect.Left + rect.Width / 2;
        int cy = rect.Top + rect.Height / 2;
        using (SolidBrush b = new SolidBrush(color))
        {
            g.FillRectangle(b, cx - S(4), cy - S(5), S(8), S(3));
            g.FillRectangle(b, cx - S(1), cy - S(2), S(2), S(7));
        }
    }

    void DrawThemeIcon(Graphics g, Rectangle rect, Color color)
    {
        if (fIcon != null)
        {
            TextRenderer.DrawText(g, "\uE790", fIcon, rect, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            return;
        }

        // 字体缺失时的简易色板图标
        int cx = rect.Left + rect.Width / 2;
        int cy = rect.Top + rect.Height / 2;
        using (SolidBrush b = new SolidBrush(color))
        {
            g.FillEllipse(b, cx - S(6), cy - S(5), S(5), S(5));
            g.FillEllipse(b, cx + S(1), cy - S(5), S(5), S(5));
            g.FillEllipse(b, cx - S(3), cy + S(1), S(5), S(5));
        }
    }

    void DrawChevron(Graphics g, Rectangle rect, Color color, bool up)
    {
        int cx = rect.Left + rect.Width / 2;
        int cy = rect.Top + rect.Height / 2;
        int apex = up ? cy - S(2) : cy + S(2);
        int side = up ? cy + S(2) : cy - S(2);
        using (Pen pen = new Pen(color, Math.Max(1.4f, S(2) * 0.8f)))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            g.DrawLines(pen, new Point[]
            {
                new Point(cx - S(4), side),
                new Point(cx, apex),
                new Point(cx + S(4), side)
            });
        }
    }

    // ------------------------------------------------------------------
    //  交互
    // ------------------------------------------------------------------
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragging)
        {
            Point now = Cursor.Position;
            int dx = now.X - dragStartCursor.X;
            int dy = now.Y - dragStartCursor.Y;
            if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) dragMoved = true;
            Location = new Point(dragStartLocation.X + dx, dragStartLocation.Y + dy);
            Cursor = Cursors.SizeAll;
            return;
        }

        bool overTheme = !ThemeRect.IsEmpty && ThemeRect.Contains(e.Location);
        bool overPin = !PinRect.IsEmpty && PinRect.Contains(e.Location);
        bool overFreq = !FreqRect.IsEmpty && FreqRect.Contains(e.Location);
        bool overUp = !UpRect.IsEmpty && UpRect.Contains(e.Location);
        bool overDown = !DownRect.IsEmpty && DownRect.Contains(e.Location);
        bool overScale = !ScaleRect.IsEmpty && ScaleRect.Contains(e.Location);
        if (overTheme != hoverTheme || overPin != hoverPin || overFreq != hoverFreq
            || overUp != hoverUp || overDown != hoverDown || overScale != hoverScale)
        {
            hoverTheme = overTheme;
            hoverPin = overPin;
            hoverFreq = overFreq;
            hoverUp = overUp;
            hoverDown = overDown;
            hoverScale = overScale;
            Invalidate();
        }
        Cursor = (overTheme || overPin || overFreq || overUp || overDown || overScale)
            ? Cursors.Hand : Cursors.SizeAll;
        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (!ThemeRect.IsEmpty && ThemeRect.Contains(e.Location))
            {
                pressedTheme = true;
                Invalidate();
            }
            else if (!PinRect.IsEmpty && PinRect.Contains(e.Location))
            {
                pressedPin = true;
                Invalidate();
            }
            else if (!FreqRect.IsEmpty && FreqRect.Contains(e.Location))
            {
                pressedFreq = true;
                Invalidate();
            }
            else if (!UpRect.IsEmpty && UpRect.Contains(e.Location))
            {
                pressedUp = true;
                Invalidate();
            }
            else if (!DownRect.IsEmpty && DownRect.Contains(e.Location))
            {
                pressedDown = true;
                Invalidate();
            }
            else if (!ScaleRect.IsEmpty && ScaleRect.Contains(e.Location))
            {
                pressedScale = true;
                Invalidate();
            }
            else
            {
                dragging = true;
                dragMoved = false;
                dragStartCursor = Cursor.Position;
                dragStartLocation = Location;
                Capture = true;
                Cursor = Cursors.SizeAll;
            }
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (pressedTheme)
            {
                pressedTheme = false;
                if (ThemeRect.Contains(e.Location)) ToggleTheme();
                else Invalidate();
            }
            else if (pressedPin)
            {
                pressedPin = false;
                if (PinRect.Contains(e.Location)) ToggleTopMost();
                else Invalidate();
            }
            else if (pressedFreq)
            {
                pressedFreq = false;
                if (FreqRect.Contains(e.Location)) ShowFreqMenu();
                else Invalidate();
            }
            else if (pressedUp)
            {
                pressedUp = false;
                if (UpRect.Contains(e.Location)) SetMode(cfg.SizeMode - 1);
                else Invalidate();
            }
            else if (pressedDown)
            {
                pressedDown = false;
                if (DownRect.Contains(e.Location)) SetMode(cfg.SizeMode + 1);
                else Invalidate();
            }
            else if (pressedScale)
            {
                pressedScale = false;
                if (ScaleRect.Contains(e.Location)) ToggleChartFixed();
                else Invalidate();
            }
            else if (dragging)
            {
                dragging = false;
                Capture = false;
                if (dragMoved)
                {
                    cfg.Positioned = true;
                    cfg.X = Left;
                    cfg.Y = Top;
                    cfg.Save();
                }
                dragMoved = false;
                Cursor = Cursors.SizeAll;
            }
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (!dragging)
        {
            hoverTheme = hoverPin = hoverFreq = hoverUp = hoverDown = hoverScale = false;
            pressedTheme = pressedPin = pressedFreq = pressedUp = pressedDown = pressedScale = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_SHOW_MONITOR)
        {
            ShowMonitor();
            return;
        }
        base.WndProc(ref m);
    }

    void ToggleVisible()
    {
        if (Visible)
        {
            Hide();
            ticker.Stop();
            TrimMemory(true);
        }
        else
        {
            ShowMonitor();
        }
        UpdateMenuState();
    }

    void ShowMonitor()
    {
        if (!Visible) Show();
        TopMost = cfg.TopMost;
        lastSampleId = -1;
        ticker.Start();
        BringToFront();
        Invalidate();
        UpdateMenuState();
    }

    void SetMode(int mode)
    {
        if (mode < 0) mode = 0;
        if (mode > 2) mode = 2;
        if (cfg.SizeMode == mode)
        {
            Invalidate();
            return;
        }

        Size size = MeasureSize(mode);
        Screen screen = Screen.FromControl(this);
        Rectangle wa = screen.WorkingArea;
        int left = Math.Max(wa.Left, Math.Min(Left, wa.Right - size.Width));
        int top = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - size.Height));

        cfg.SizeMode = mode;
        cfg.Positioned = true;
        cfg.X = left;
        cfg.Y = top;
        SetBounds(left, top, size.Width, size.Height);
        UpdateRoundedRegion();
        cfg.Save();

        UpdateMenuState();
        Invalidate();
    }

    void BuildFreqMenu()
    {
        freqMenu = new ContextMenuStrip();
        freqMenu.Font = new Font("Microsoft YaHei UI", 9f);
        freqMenu.Renderer = new MonitorMenuRenderer();
        freqMenu.ShowImageMargin = false;
        freqMenu.ShowCheckMargin = true;
        freqMenu.BackColor = C_MenuBg;
        freqMenu.ForeColor = C_TextMain;
        freqMenu.Padding = new Padding(3);
        freqMenu.DropShadowEnabled = true;

        string[] labels = { "0.5 秒", "1 秒", "2 秒", "5 秒" };
        int[] values = { 500, 1000, 2000, 5000 };
        for (int i = 0; i < labels.Length; i++)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(labels[i]);
            item.Tag = values[i];
            item.Click += delegate(object sender, EventArgs e)
            {
                ToolStripMenuItem mi = sender as ToolStripMenuItem;
                if (mi != null) SetUpdateMs((int)mi.Tag);
            };
            freqMenu.Items.Add(item);
        }
        freqMenu.Opening += delegate
        {
            foreach (ToolStripItem item in freqMenu.Items)
            {
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi != null) mi.Checked = (int)mi.Tag == cfg.UpdateMs;
            }
        };
    }

    void ShowFreqMenu()
    {
        if (freqMenu == null) return;
        Rectangle r = FreqRect;
        freqMenu.Show(this, new Point(r.Left - S(4), HeaderHeight + S(2)));
    }

    void ToggleChartFixed()
    {
        cfg.ChartFixed = !cfg.ChartFixed;
        cfg.Save();
        Invalidate();
    }

    void SetUpdateMs(int ms)
    {
        if (ms == cfg.UpdateMs) return;
        cfg.UpdateMs = ms;
        if (sampler != null) sampler.IntervalMs = ms;
        ClearHistory();
        cfg.Save();
        Invalidate();
    }

    void ApplyTheme()
    {
        Opacity = Glass ? 0.82 : 1.0;
        BackColor = Glass ? Color.FromArgb(235, 242, 250) : C_BgBottom;
        UpdateRoundedRegion();
    }

    void ToggleTheme()
    {
        cfg.ThemeMode = Glass ? 0 : 1;
        ApplyTheme();
        cfg.Save();
        Invalidate();
    }

    void ToggleTopMost()
    {
        cfg.TopMost = !cfg.TopMost;
        TopMost = cfg.TopMost;
        if (cfg.TopMost) BringToFront();
        cfg.Save();
        UpdateMenuState();
        Invalidate();
    }

    void ResetPosition()
    {
        Screen screen = Screen.FromControl(this);
        Rectangle wa = screen.WorkingArea;
        int left = wa.Left + S(16);
        int top = wa.Top + S(16);

        cfg.Positioned = true;
        cfg.X = left;
        cfg.Y = top;
        Location = new Point(left, top);
        cfg.Save();
        Invalidate();
    }

    void UpdateMenuState()
    {
        if (menu == null) return;
        showItem.Text = Visible ? "隐藏监控" : "显示监控";
        modeMiniItem.Checked = cfg.SizeMode == 0;
        modeBarsItem.Checked = cfg.SizeMode == 1;
        modeChartItem.Checked = cfg.SizeMode == 2;
        topItem.Checked = cfg.TopMost;
    }

    // ------------------------------------------------------------------
    //  托盘图标与退出
    // ------------------------------------------------------------------
    static Icon CreateAppIcon()
    {
        using (Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Rectangle rect = new Rectangle(1, 1, 30, 30);
                using (GraphicsPath path = RoundedRect(rect, 8f))
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        rect, Color.FromArgb(30, 40, 55), Color.FromArgb(10, 15, 22), 90f))
                        g.FillPath(bg, path);
                    using (Pen pen = new Pen(Color.FromArgb(58, 74, 94), 1f))
                        g.DrawPath(pen, path);
                }

                DrawMiniBar(g, 7, 25, 4, 8, MetricColors[0]);
                DrawMiniBar(g, 14, 25, 4, 14, MetricColors[1]);
                DrawMiniBar(g, 21, 25, 4, 10, MetricColors[2]);
            }

            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using (Icon temp = Icon.FromHandle(hIcon))
                    return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!stopped)
        {
            cfg.Positioned = true;
            cfg.X = Left;
            cfg.Y = Top;
            cfg.Save();
        }
        StopRuntime();
        base.OnFormClosing(e);
    }

    void StopRuntime()
    {
        if (stopped) return;
        stopped = true;

        if (ticker != null) ticker.Stop();
        if (sampler != null) sampler.Dispose();
        if (tray != null)
        {
            try { tray.Visible = false; tray.Dispose(); }
            catch { }
            tray = null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopRuntime();
            if (ticker != null) ticker.Dispose();
            if (menu != null) { menu.Dispose(); menu = null; }
            if (trayIcon != null) { trayIcon.Dispose(); trayIcon = null; }
            DisposeFont(ref fLabel);
            DisposeFont(ref fPct);
            DisposeFont(ref fTileValue);
            DisposeFont(ref fFreq);
            DisposeFont(ref fDetail);
            DisposeFont(ref fFooter);
            DisposeFont(ref fLive);
            DisposeFont(ref fIcon);
            DisposeFont(ref fIconSmall);
            if (freqMenu != null) { freqMenu.Dispose(); freqMenu = null; }
        }
        base.Dispose(disposing);
    }

    static void DisposeFont(ref Font f)
    {
        if (f != null) { f.Dispose(); f = null; }
    }

    // 把不常用的驻留页还给系统（提交内存不变），任务管理器里占用明显下降
    void TrimMemory(bool collect)
    {
        if (System.Threading.Interlocked.Exchange(ref trimRunning, 1) == 1) return;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (collect)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true);
                }
                EmptyWorkingSet(GetCurrentProcess());
            }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref trimRunning, 0); }
        });
    }

    // ------------------------------------------------------------------
    //  小工具
    // ------------------------------------------------------------------
    static string Pct(double v)
    {
        int n = (int)Math.Round(Clamp(v, 0, 100));
        return n.ToString(CultureInfo.InvariantCulture) + "%";
    }

    static string F1(double v)
    {
        return v.ToString("0.0", CultureInfo.InvariantCulture);
    }

    static string F0(double v)
    {
        return v.ToString("0", CultureInfo.InvariantCulture);
    }

    static double Clamp(double v, double min, double max)
    {
        return v < min ? min : (v > max ? max : v);
    }

    static Color Lighten(Color c, int amount)
    {
        return Color.FromArgb(c.A,
            Math.Min(255, c.R + amount),
            Math.Min(255, c.G + amount),
            Math.Min(255, c.B + amount));
    }

    internal static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        GraphicsPath path = new GraphicsPath();
        float d = radius * 2f;
        if (d <= 0.1f)
        {
            path.AddRectangle(r);
            return path;
        }
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;

        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static GraphicsPath RoundedRect(Rectangle r, float radius)
    {
        return RoundedRect(new RectangleF(r.X, r.Y, r.Width, r.Height), radius);
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
}

// ---------------------------------------------------------------------------
//  暗色右键菜单
// ---------------------------------------------------------------------------
sealed class MonitorColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return OverlayForm.C_MenuBg; } }
    public override Color ImageMarginGradientBegin { get { return OverlayForm.C_MenuBg; } }
    public override Color ImageMarginGradientMiddle { get { return OverlayForm.C_MenuBg; } }
    public override Color ImageMarginGradientEnd { get { return OverlayForm.C_MenuBg; } }
    public override Color MenuBorder { get { return OverlayForm.C_MenuBorder; } }
    public override Color MenuItemSelected { get { return OverlayForm.C_MenuHover; } }
    public override Color MenuItemBorder { get { return OverlayForm.C_MenuHover; } }
    public override Color MenuItemSelectedGradientBegin { get { return OverlayForm.C_MenuHover; } }
    public override Color MenuItemSelectedGradientEnd { get { return OverlayForm.C_MenuHover; } }
    public override Color MenuItemPressedGradientBegin { get { return OverlayForm.C_MenuHover; } }
    public override Color MenuItemPressedGradientEnd { get { return OverlayForm.C_MenuHover; } }
    public override Color SeparatorDark { get { return OverlayForm.C_MenuBorder; } }
    public override Color SeparatorLight { get { return OverlayForm.C_MenuBorder; } }
    public override Color ToolStripBorder { get { return OverlayForm.C_MenuBorder; } }
}

sealed class MonitorMenuRenderer : ToolStripProfessionalRenderer
{
    public MonitorMenuRenderer() : base(new MonitorColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(OverlayForm.C_MenuBg);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        Rectangle r = e.AffectedBounds;
        using (Pen pen = new Pen(OverlayForm.C_MenuBorder, 1f))
            e.Graphics.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(OverlayForm.C_MenuBg);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        Rectangle r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
        using (GraphicsPath path = OverlayForm.RoundedRect(r, 4f))
        using (SolidBrush b = new SolidBrush(OverlayForm.C_MenuHover))
            e.Graphics.FillPath(b, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? OverlayForm.C_TextMain : OverlayForm.C_TextFaint;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle r = e.ImageRectangle;
        if (r.Width <= 0 || r.Height <= 0)
            r = new Rectangle(9, e.Item.Bounds.Top, 16, e.Item.Bounds.Height);

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int cy = r.Top + r.Height / 2;
        using (Pen pen = new Pen(OverlayForm.C_Accent, 1.7f))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            e.Graphics.DrawLines(pen, new Point[]
            {
                new Point(r.Left + 3, cy),
                new Point(r.Left + 7, cy + 4),
                new Point(r.Left + r.Width - 2, cy - 5)
            });
        }
    }
}
