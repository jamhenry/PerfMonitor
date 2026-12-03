// ============================================================================
//  Config —— 窗口状态保存在程序目录的 Monitor.ini
// ============================================================================

using System;
using System.IO;
using System.Text;

public class Config
{
    public bool TopMost = true;
    public int SizeMode = 1;   // 0=紧凑(2×2) 1=标准(进度条) 2=统计图(折线)
    public int UpdateMs = 1000; // 采样 / 刷新频率
    public bool ChartFixed = false; // 折线图固定 0-100% 刻度(否则自适应量程)
    public bool Positioned = false;
    public int X = 16;
    public int Y = 16;
    public int ThemeMode = 0;   // 0=深色 1=液态玻璃

    public static string DirPath
    {
        get { return AppDomain.CurrentDomain.BaseDirectory; }
    }

    public static string FilePath
    {
        get { return Path.Combine(DirPath, "Monitor.ini"); }
    }

    public static Config Load()
    {
        Config c = new Config();
        try
        {
            if (!File.Exists(FilePath)) return c;

            bool hasX = false, hasY = false;
            foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();

                if (key == "topmost") c.TopMost = ParseBool(val, true);
                else if (key == "sizemode")
                {
                    int n;
                    if (int.TryParse(val, out n))
                    {
                        if (n < 0) n = 0;
                        if (n > 2) n = 2;
                        c.SizeMode = n;
                    }
                }
                else if (key == "updatems")
                {
                    int n;
                    if (int.TryParse(val, out n)) c.UpdateMs = SnapUpdateMs(n);
                }
                else if (key == "chartfixed") c.ChartFixed = ParseBool(val, false);
                else if (key == "positioned") c.Positioned = ParseBool(val, false);
                else if (key == "x")
                {
                    int n;
                    if (int.TryParse(val, out n)) { c.X = n; hasX = true; }
                }
                else if (key == "y")
                {
                    int n;
                    if (int.TryParse(val, out n)) { c.Y = n; hasY = true; }
                }
                else if (key == "thememode")
                {
                    int n;
                    if (int.TryParse(val, out n))
                    {
                        if (n < 0) n = 0;
                        if (n > 1) n = 1;
                        c.ThemeMode = n;
                    }
                }
            }
            if (hasX && hasY) c.Positioned = true;
        }
        catch { }
        return c;
    }

    public void Save()
    {
        try
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 性能监控设置");
            sb.AppendLine("TopMost=" + (TopMost ? "1" : "0"));
            sb.AppendLine("SizeMode=" + SizeMode);
            sb.AppendLine("UpdateMs=" + UpdateMs);
            sb.AppendLine("ChartFixed=" + (ChartFixed ? "1" : "0"));
            sb.AppendLine("Positioned=" + (Positioned ? "1" : "0"));
            sb.AppendLine("X=" + X);
            sb.AppendLine("Y=" + Y);
            sb.AppendLine("ThemeMode=" + ThemeMode);
            File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    static bool ParseBool(string v, bool fallback)
    {
        v = (v ?? "").Trim().ToLowerInvariant();
        if (v == "1" || v == "true" || v == "yes" || v == "on") return true;
        if (v == "0" || v == "false" || v == "no" || v == "off") return false;
        return fallback;
    }

    public static int SnapUpdateMs(int ms)
    {
        if (ms <= 750) return 500;
        if (ms <= 1500) return 1000;
        if (ms <= 3500) return 2000;
        return 5000;
    }
}
