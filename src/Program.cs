// ============================================================================
//  性能监控 —— 程序入口（单实例、崩溃兜底）
// ============================================================================

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main()
    {
        bool created;
        using (System.Threading.Mutex mutex = new System.Threading.Mutex(
            true, "Local\\PerfMonitor.SingleInstance", out created))
        {
            if (!created)
            {
                // 再次启动时，把已经运行的悬浮窗叫出来
                IntPtr hwnd = FindWindow(null, "性能监控");
                if (hwnd != IntPtr.Zero)
                    PostMessage(hwnd, 0x8001, IntPtr.Zero, IntPtr.Zero);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                ReportCrash(e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                ReportCrash(e.ExceptionObject as Exception);
            };

            try
            {
                Application.Run(new OverlayForm(Config.Load()));
            }
            catch (Exception ex)
            {
                ReportCrash(ex);
            }
        }
    }

    static void ReportCrash(Exception ex)
    {
        try
        {
            File.AppendAllText(Path.Combine(Config.DirPath, "Monitor.log"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  "
                + (ex == null ? "未知错误" : ex.ToString()) + Environment.NewLine,
                new UTF8Encoding(false));
        }
        catch { }
        try
        {
            MessageBox.Show("性能监控遇到错误：\n\n" + (ex == null ? "未知错误" : ex.Message),
                "性能监控", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
