// ============================================================================
//  MonitorSetup —— 性能监控 安装 / 卸载程序
//  安装: 复制内嵌的 Monitor.exe 到安装目录, 建开始菜单/桌面快捷方式,
//        写卸载信息(设置-应用)与开机自启项, 可选安装后启动。
//        运行参数: --silent 静默安装, --dir=路径, --startup=yes|no,
//                  --desktop=yes|no, --norun
//  卸载: 以 "--uninstall" 运行, 清理以上全部内容后自删除。
// ============================================================================

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

static class SetupCore
{
    public const string AppName = "性能监控";
    public const string Version = "1.0.0";
    public const string IniName = "Monitor.ini";
    const string RunValueName = "性能监控";
    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PerfMonitor";

    public static string DefaultDir
    {
        get
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\PerfMonitor");
        }
    }

    public static string StartMenuLnk
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); }
    }

    public static string DesktopLnk
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
    }

    // 返回 null 表示成功, 否则为错误信息
    public static string Install(string dir, bool startup, bool desktop, bool run)
    {
        try
        {
            dir = Path.GetFullPath(dir.Trim()).TrimEnd('\\', '/');
            string targetExe = Path.Combine(dir, "Monitor.exe");
            string seedIni = FindRunningIni();

            StopInstances(dir);
            Directory.CreateDirectory(dir);
            Extract("payload", targetExe);

            // 目标没有配置时, 沿用正在运行的旧实例的配置(位置/主题等)
            string ini = Path.Combine(dir, IniName);
            if (!File.Exists(ini) && seedIni != null)
            {
                try { File.Copy(seedIni, ini, false); } catch { }
            }

            WriteShortcut(StartMenuLnk, targetExe);
            if (desktop) WriteShortcut(DesktopLnk, targetExe);
            else TryDelete(DesktopLnk);

            SetStartup(startup, targetExe);
            WriteUninstallEntry(dir, targetExe);

            string self = Application.ExecutablePath;
            string dst = Path.Combine(dir, "Uninstall.exe");
            if (!string.Equals(self, dst, StringComparison.OrdinalIgnoreCase))
                File.Copy(self, dst, true);

            if (run) Process.Start(targetExe);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // 返回 null 表示完成或用户取消, 否则为错误信息
    public static string Uninstall(string dir, bool silent)
    {
        try { dir = Path.GetFullPath(dir.Trim()).TrimEnd('\\', '/'); }
        catch { }
        if (!silent)
        {
            DialogResult r = MessageBox.Show(
                "确定要卸载 " + AppName + " 吗？\n程序文件和设置都会被删除。",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return null;
        }
        try
        {
            StopInstances(dir);
            TryDelete(StartMenuLnk);
            TryDelete(DesktopLnk);

            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (k != null) k.DeleteValue(RunValueName, false);
                }
            }
            catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false); } catch { }

            TryDelete(Path.Combine(dir, IniName));
            TryDelete(Path.Combine(dir, "Monitor.exe"));

            string self = Application.ExecutablePath;
            string un = Path.Combine(dir, "Uninstall.exe");
            bool selfInside = string.Equals(self, un, StringComparison.OrdinalIgnoreCase);
            if (!selfInside) TryDelete(un);

            ScheduleDirCleanup(un, dir);
            if (!silent)
                MessageBox.Show("已卸载 " + AppName + "。", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    static void ScheduleDirCleanup(string uninstallerPath, string dir)
    {
        // 卸载器自身还在运行时无法自删, 延迟交给 cmd 清理
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(
                "cmd.exe",
                "/c ping -n 2 127.0.0.1 >nul & del /f /q \"" + uninstallerPath + "\" & rmdir \"" + dir + "\"");
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }
        catch { }
    }

    static string FindRunningIni()
    {
        foreach (Process p in Process.GetProcessesByName("Monitor"))
        {
            try
            {
                string ini = Path.Combine(Path.GetDirectoryName(p.MainModule.FileName), IniName);
                if (File.Exists(ini)) return ini;
            }
            catch { }
        }
        return null;
    }

    static void StopInstances(string dir)
    {
        foreach (Process p in Process.GetProcessesByName("Monitor"))
        {
            try
            {
                string pdir = Path.GetDirectoryName(p.MainModule.FileName);
                if (!string.Equals(pdir, dir, StringComparison.OrdinalIgnoreCase)) continue;
                p.CloseMainWindow();
                if (!p.WaitForExit(2500)) p.Kill();
            }
            catch { }
        }
    }

    static void Extract(string resource, string path)
    {
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        {
            if (s == null) throw new InvalidOperationException("安装包缺少内嵌文件: " + resource);
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
                s.CopyTo(fs);
        }
    }

    static void SetStartup(bool on, string exe)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (k == null) return;
                if (on) k.SetValue(RunValueName, "\"" + exe + "\"");
                else k.DeleteValue(RunValueName, false);
            }
        }
        catch { }
    }

    static void WriteUninstallEntry(string dir, string exe)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKeyPath))
        {
            if (k == null) return;
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\" --uninstall --dir=\"" + dir + "\"");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            try
            {
                int kb = (int)Math.Max(1L, new FileInfo(exe).Length / 1024);
                k.SetValue("EstimatedSize", kb, RegistryValueKind.DWord);
            }
            catch { }
        }
    }

    static void WriteShortcut(string lnkPath, string targetExe)
    {
        try
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { targetExe });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(targetExe) });
            lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { targetExe + ",0" });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { AppName });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, new object[0]);
        }
        catch { }
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        bool silent = Has(args, "--silent");
        bool uninstall = Has(args, "--uninstall");
        string dir = GetValue(args, "--dir");
        if (dir == null || dir.Trim().Length == 0)
            dir = uninstall ? Application.StartupPath : SetupCore.DefaultDir;
        bool startup = GetBool(args, "--startup", true);
        bool desktop = GetBool(args, "--desktop", false);
        bool run = !Has(args, "--norun");

        if (uninstall)
        {
            string err = SetupCore.Uninstall(dir, silent);
            if (err != null)
                MessageBox.Show("卸载失败：" + err, SetupCore.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return err == null ? 0 : 1;
        }

        if (silent)
        {
            string err = SetupCore.Install(dir, startup, desktop, run);
            return err == null ? 0 : 1;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new InstallForm(dir));
        return 0;
    }

    static bool Has(string[] a, string name)
    {
        foreach (string s in a)
            if (string.Equals(s, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static string GetValue(string[] a, string name)
    {
        foreach (string s in a)
            if (s.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) return s.Substring(name.Length + 1);
        return null;
    }

    static bool GetBool(string[] a, string name, bool dflt)
    {
        string v = GetValue(a, name);
        if (v == null) return dflt;
        v = v.Trim().ToLowerInvariant();
        return v == "1" || v == "yes" || v == "on" || v == "true";
    }
}

class InstallForm : Form
{
    readonly TextBox txtDir;
    readonly CheckBox chkStartup;
    readonly CheckBox chkDesktop;
    readonly Label lblStatus;
    readonly Button btnGo;
    readonly Button btnCancel;
    bool done;

    public InstallForm(string initialDir)
    {
        Text = SetupCore.AppName + " 安装程序";
        Font = new Font("Microsoft YaHei UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(440, 232);
        BackColor = Color.FromArgb(250, 251, 253);
        AutoScaleMode = AutoScaleMode.None;
        try
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("appicon"))
                if (s != null) Icon = new Icon(s);
        }
        catch { }

        Label lblTitle = new Label();
        lblTitle.Text = SetupCore.AppName;
        lblTitle.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
        lblTitle.ForeColor = Color.FromArgb(24, 34, 48);
        lblTitle.SetBounds(20, 14, 400, 32);

        Label lblSub = new Label();
        lblSub.Text = "轻量的系统性能悬浮窗 · CPU / GPU / 内存 / 磁盘 / 网络";
        lblSub.ForeColor = Color.FromArgb(110, 122, 140);
        lblSub.SetBounds(22, 48, 400, 20);

        Label lblDir = new Label();
        lblDir.Text = "安装位置";
        lblDir.ForeColor = Color.FromArgb(60, 72, 90);
        lblDir.SetBounds(20, 82, 400, 18);

        txtDir = new TextBox();
        txtDir.Text = initialDir;
        txtDir.SetBounds(22, 102, 318, 24);

        Button btnBrowse = new Button();
        btnBrowse.Text = "浏览...";
        btnBrowse.SetBounds(346, 100, 74, 27);
        btnBrowse.Click += delegate
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择安装位置";
                dlg.SelectedPath = txtDir.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) txtDir.Text = dlg.SelectedPath;
            }
        };

        chkStartup = new CheckBox();
        chkStartup.Text = "开机自动启动";
        chkStartup.Checked = true;
        chkStartup.ForeColor = Color.FromArgb(40, 52, 70);
        chkStartup.SetBounds(20, 140, 190, 22);

        chkDesktop = new CheckBox();
        chkDesktop.Text = "创建桌面快捷方式";
        chkDesktop.ForeColor = Color.FromArgb(40, 52, 70);
        chkDesktop.SetBounds(222, 140, 200, 22);

        lblStatus = new Label();
        lblStatus.ForeColor = Color.FromArgb(60, 72, 90);
        lblStatus.SetBounds(22, 170, 400, 20);

        btnGo = new Button();
        btnGo.Text = "安装";
        btnGo.SetBounds(248, 194, 84, 28);
        btnGo.Click += OnGo;

        btnCancel = new Button();
        btnCancel.Text = "取消";
        btnCancel.SetBounds(340, 194, 84, 28);
        btnCancel.Click += delegate { Close(); };

        Controls.Add(lblTitle);
        Controls.Add(lblSub);
        Controls.Add(lblDir);
        Controls.Add(txtDir);
        Controls.Add(btnBrowse);
        Controls.Add(chkStartup);
        Controls.Add(chkDesktop);
        Controls.Add(lblStatus);
        Controls.Add(btnGo);
        Controls.Add(btnCancel);

        AcceptButton = btnGo;
        CancelButton = btnCancel;
    }

    void OnGo(object sender, EventArgs e)
    {
        if (done) { Close(); return; }
        btnGo.Enabled = false;
        btnCancel.Enabled = false;
        string dir = txtDir.Text.Trim();
        if (dir.Length == 0) dir = SetupCore.DefaultDir;
        lblStatus.ForeColor = Color.FromArgb(60, 72, 90);
        lblStatus.Text = "正在安装...";
        Update();

        string err = SetupCore.Install(dir, chkStartup.Checked, chkDesktop.Checked, true);
        if (err != null)
        {
            lblStatus.ForeColor = Color.FromArgb(190, 40, 60);
            lblStatus.Text = "安装失败：" + err;
            btnGo.Text = "关闭";
            btnGo.Enabled = true;
            btnCancel.Visible = false;
            return;
        }
        done = true;
        lblStatus.ForeColor = Color.FromArgb(0, 140, 85);
        lblStatus.Text = "安装完成，程序已启动。";
        btnGo.Text = "完成";
        btnGo.Enabled = true;
        btnCancel.Visible = false;
        btnGo.Focus();
    }
}
