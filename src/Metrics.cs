// ============================================================================
//  Metrics —— 后台采样 CPU / 内存 / 磁盘 / 网络 / GPU
//  GPU 优先直读 NVIDIA NVML；没有 NVML 时退回到 Windows GPU Engine 计数器。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

public class MetricSnapshot
{
    public long Id;
    public bool Ready;
    public int CpuThreads;

    public double CpuPercent;

    public double RamPercent;
    public double RamUsedGb;
    public double RamTotalGb;

    public bool GpuAvailable;
    public string GpuName = "";
    public double GpuPercent;
    public bool GpuMemValid;
    public double GpuMemUsedGb;
    public double GpuMemTotalGb;
    public bool GpuTempValid;
    public double GpuTempC;
    public string GpuNote = "";

    public bool DiskAvailable;
    public double DiskPercent;
    public double DiskReadMbps;
    public double DiskWriteMbps;

    public bool NetAvailable;
    public double NetPercent;
    public double NetDownMbps;
    public double NetUpMbps;
}

public sealed class Sampler : IDisposable
{
    volatile int intervalMs = 1000;

    public int IntervalMs
    {
        get { return intervalMs; }
        set
        {
            if (value < 250) value = 250;
            else if (value > 10000) value = 10000;
            intervalMs = value;
        }
    }

    readonly object gate = new object();
    readonly ManualResetEvent stopEvent = new ManualResetEvent(false);
    MetricSnapshot latest = new MetricSnapshot();
    Thread thread;
    bool disposeRequested;

    ulong prevIdle, prevKernel, prevUser;
    bool cpuPrimed;

    bool diskInitTried;
    bool diskOk;
    PerformanceCounter diskIdle, diskRead, diskWrite;

    bool prevNetPrimed;
    long prevNetRx, prevNetTx;
    long prevNetTick;

    NvmlGpu nvml;
    GpuEngineFallback gpuFallback;
    string gpuName = "";
    string gpuNote = "";

    public MetricSnapshot Latest
    {
        get { lock (gate) { return latest; } }
    }

    public void Start()
    {
        if (thread != null) return;
        thread = new Thread(Run);
        thread.IsBackground = true;
        thread.Name = "PerfSampler";
        thread.Start();
    }

    void Run()
    {
        try { PrimeCpu(); }
        catch { }
        try { InitDisk(); }
        catch { diskOk = false; }
        try { PrimeNetwork(); }
        catch { }
        try { InitGpu(); }
        catch { }

        Thread.Sleep(350);
        try { Publish(Sample()); }
        catch { }

        while (!stopEvent.WaitOne(intervalMs))
        {
            try { Publish(Sample()); }
            catch { }
        }

        Cleanup();
    }

    void Publish(MetricSnapshot s)
    {
        lock (gate)
        {
            s.Id = latest.Id + 1;
            latest = s;
        }
    }

    MetricSnapshot Sample()
    {
        MetricSnapshot s = new MetricSnapshot();
        s.CpuThreads = Environment.ProcessorCount;

        try { s.CpuPercent = SampleCpu(); }
        catch { }

        try { SampleMemory(s); }
        catch { }

        try { SampleDisk(s); }
        catch { s.DiskAvailable = false; }

        try { SampleNetwork(s); }
        catch { s.NetAvailable = false; }

        try { SampleGpu(s); }
        catch
        {
            s.GpuAvailable = false;
            s.GpuNote = "GPU 读取失败";
        }

        s.GpuName = gpuName;
        s.Ready = true;
        return s;
    }

    // ------------------------------------------------------------------
    //  CPU
    // ------------------------------------------------------------------
    void PrimeCpu()
    {
        FileTime idle, kernel, user;
        if (GetSystemTimes(out idle, out kernel, out user))
        {
            prevIdle = ToU64(idle);
            prevKernel = ToU64(kernel);
            prevUser = ToU64(user);
            cpuPrimed = true;
        }
    }

    double SampleCpu()
    {
        FileTime idleTime, kernelTime, userTime;
        if (!GetSystemTimes(out idleTime, out kernelTime, out userTime)) return 0;

        ulong idle = ToU64(idleTime);
        ulong kernel = ToU64(kernelTime);
        ulong user = ToU64(userTime);

        if (!cpuPrimed)
        {
            prevIdle = idle;
            prevKernel = kernel;
            prevUser = user;
            cpuPrimed = true;
            return 0;
        }

        ulong dIdle = idle - prevIdle;
        ulong dKernel = kernel - prevKernel;
        ulong dUser = user - prevUser;
        prevIdle = idle;
        prevKernel = kernel;
        prevUser = user;

        double total = (double)dKernel + dUser;
        if (total <= 0) return 0;
        double busy = total - dIdle;
        return Clamp(busy * 100.0 / total, 0, 100);
    }

    // ------------------------------------------------------------------
    //  内存
    // ------------------------------------------------------------------
    void SampleMemory(MetricSnapshot s)
    {
        MEMORYSTATUSEX m = new MEMORYSTATUSEX();
        m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        if (!GlobalMemoryStatusEx(ref m) || m.ullTotalPhys == 0) return;

        double total = m.ullTotalPhys;
        double used = total - m.ullAvailPhys;
        s.RamUsedGb = used / 1073741824.0;
        s.RamTotalGb = total / 1073741824.0;
        s.RamPercent = Clamp(used * 100.0 / total, 0, 100);
    }

    // ------------------------------------------------------------------
    //  磁盘
    // ------------------------------------------------------------------
    void InitDisk()
    {
        if (diskInitTried) return;
        diskInitTried = true;
        try
        {
            diskIdle = new PerformanceCounter("PhysicalDisk", "% Idle Time", "_Total", true);
            diskRead = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
            diskWrite = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
            diskIdle.NextValue();
            diskRead.NextValue();
            diskWrite.NextValue();
            diskOk = true;
        }
        catch
        {
            DisposeDiskCounters();
            diskOk = false;
        }
    }

    void SampleDisk(MetricSnapshot s)
    {
        if (!diskInitTried) InitDisk();
        if (!diskOk)
        {
            s.DiskAvailable = false;
            return;
        }

        try
        {
            double idle = diskIdle.NextValue();
            double read = diskRead.NextValue();
            double write = diskWrite.NextValue();
            s.DiskPercent = Clamp(100 - idle, 0, 100);
            s.DiskReadMbps = Math.Max(0, read) / 1048576.0;
            s.DiskWriteMbps = Math.Max(0, write) / 1048576.0;
            s.DiskAvailable = true;
        }
        catch
        {
            diskOk = false;
            DisposeDiskCounters();
            s.DiskAvailable = false;
        }
    }

    void DisposeDiskCounters()
    {
        if (diskIdle != null) { try { diskIdle.Dispose(); } catch { } diskIdle = null; }
        if (diskRead != null) { try { diskRead.Dispose(); } catch { } diskRead = null; }
        if (diskWrite != null) { try { diskWrite.Dispose(); } catch { } diskWrite = null; }
    }

    // ------------------------------------------------------------------
    //  网络
    // ------------------------------------------------------------------
    void PrimeNetwork()
    {
        long rx, tx, link;
        if (GetNetworkTotals(out rx, out tx, out link))
        {
            prevNetRx = rx;
            prevNetTx = tx;
            prevNetTick = Stopwatch.GetTimestamp();
            prevNetPrimed = true;
        }
    }

    void SampleNetwork(MetricSnapshot s)
    {
        if (!prevNetPrimed) PrimeNetwork();

        long rx, tx, link;
        if (!GetNetworkTotals(out rx, out tx, out link))
        {
            s.NetAvailable = false;
            prevNetPrimed = false;
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double seconds = (now - prevNetTick) / (double)Stopwatch.Frequency;
        if (seconds < 0.05) seconds = 0.05;

        double dRx = rx >= prevNetRx ? rx - prevNetRx : 0;
        double dTx = tx >= prevNetTx ? tx - prevNetTx : 0;

        s.NetDownMbps = dRx * 8.0 / seconds / 1000000.0;
        s.NetUpMbps = dTx * 8.0 / seconds / 1000000.0;
        double linkBps = link > 0 ? link : 1000000000.0;
        s.NetPercent = Clamp((dRx + dTx) * 8.0 / seconds * 100.0 / linkBps, 0, 100);
        s.NetAvailable = true;

        prevNetRx = rx;
        prevNetTx = tx;
        prevNetTick = now;
        prevNetPrimed = true;
    }

    static bool GetNetworkTotals(out long rx, out long tx, out long linkBps)
    {
        rx = 0;
        tx = 0;
        linkBps = 0;

        List<NetworkInterface> nics = new List<NetworkInterface>();
        bool hasGateway = false;
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsRealAdapter(ni)) continue;
                nics.Add(ni);
                try
                {
                    if (ni.GetIPProperties().GatewayAddresses.Count > 0) hasGateway = true;
                }
                catch { }
            }
        }
        catch { return false; }

        if (nics.Count == 0) return false;

        bool any = false;
        foreach (NetworkInterface ni in nics)
        {
            if (hasGateway)
            {
                try
                {
                    if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue;
                }
                catch { continue; }
            }

            try
            {
                IPInterfaceStatistics st = ni.GetIPStatistics();
                rx += st.BytesReceived;
                tx += st.BytesSent;
                if (ni.Speed > 0) linkBps += ni.Speed;
                any = true;
            }
            catch { }
        }

        if (!any)
        {
            // 网关筛选把所有网卡都排除了（少见），退回汇总全部候选网卡
            foreach (NetworkInterface ni in nics)
            {
                try
                {
                    IPInterfaceStatistics st = ni.GetIPStatistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                    if (ni.Speed > 0) linkBps += ni.Speed;
                    any = true;
                }
                catch { }
            }
        }
        return any;
    }

    static bool IsRealAdapter(NetworkInterface ni)
    {
        if (ni.OperationalStatus != OperationalStatus.Up) return false;
        NetworkInterfaceType t = ni.NetworkInterfaceType;
        if (t == NetworkInterfaceType.Loopback || t == NetworkInterfaceType.Tunnel) return false;

        string text = ((ni.Name ?? "") + " " + (ni.Description ?? "")).ToLowerInvariant();
        string[] virtualWords =
        {
            "virtual", "vmware", "virtualbox", "hyper-v", "vethernet",
            "parsec", "gameviewer", "wjidd", "bluetooth", "teredo",
            "isatap", "wi-fi direct", "npcap loopback"
        };
        foreach (string w in virtualWords)
            if (text.IndexOf(w, StringComparison.Ordinal) >= 0) return false;
        return true;
    }

    // ------------------------------------------------------------------
    //  GPU
    // ------------------------------------------------------------------
    void InitGpu()
    {
        try
        {
            nvml = new NvmlGpu();
            gpuName = nvml.Name;
            gpuNote = "";
            return;
        }
        catch
        {
            nvml = null;
        }

        try
        {
            gpuFallback = new GpuEngineFallback();
            if (gpuFallback.Available)
            {
                gpuName = "系统 GPU 计数器";
                gpuNote = "";
            }
            else
            {
                gpuNote = "未检测到可用 GPU";
            }
        }
        catch
        {
            gpuFallback = null;
            gpuNote = "未检测到可用 GPU";
        }
    }

    void SampleGpu(MetricSnapshot s)
    {
        if (nvml != null)
        {
            double gpu, memUsed, memTotal, temp;
            if (nvml.TrySample(out gpu, out memUsed, out memTotal, out temp))
            {
                s.GpuAvailable = true;
                s.GpuPercent = Clamp(gpu, 0, 100);
                s.GpuMemValid = memTotal > 0;
                s.GpuMemUsedGb = memUsed / 1024.0;
                s.GpuMemTotalGb = memTotal / 1024.0;
                s.GpuTempValid = temp >= 0;
                s.GpuTempC = temp;
                return;
            }
            s.GpuAvailable = false;
            s.GpuNote = "GPU 读取失败";
            return;
        }

        if (gpuFallback != null && gpuFallback.Available)
        {
            double pct;
            if (gpuFallback.TrySample(out pct))
            {
                s.GpuAvailable = true;
                s.GpuPercent = Clamp(pct, 0, 100);
                return;
            }
            s.GpuAvailable = false;
            s.GpuNote = "GPU 计数器读取失败";
            return;
        }

        s.GpuAvailable = false;
        s.GpuNote = gpuNote.Length > 0 ? gpuNote : "未检测到可用 GPU";
    }

    void Cleanup()
    {
        DisposeDiskCounters();
        if (nvml != null) { try { nvml.Dispose(); } catch { } nvml = null; }
        if (gpuFallback != null) { try { gpuFallback.Dispose(); } catch { } gpuFallback = null; }
    }

    public void Dispose()
    {
        if (disposeRequested) return;
        disposeRequested = true;
        stopEvent.Set();
        try { if (thread != null) thread.Join(1500); }
        catch { }
        try { stopEvent.Close(); }
        catch { }
    }

    static double Clamp(double v, double min, double max)
    {
        return v < min ? min : (v > max ? max : v);
    }

    // ------------------------------------------------------------------
    //  Win32
    // ------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    static ulong ToU64(FileTime ft)
    {
        return ((ulong)ft.High << 32) | ft.Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}

// ---------------------------------------------------------------------------
//  NVML：直接读取 NVIDIA 显卡（不启动 nvidia-smi 子进程）
// ---------------------------------------------------------------------------
sealed class NvmlGpu : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlInit();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetName(IntPtr device, [Out] byte[] name, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo memory);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temperature);

    readonly IntPtr device;
    bool initialized;

    public string Name = "NVIDIA GPU";

    public NvmlGpu()
    {
        int rc;
        try { rc = nvmlInit_v2(); }
        catch (EntryPointNotFoundException) { rc = nvmlInit(); }
        if (rc != 0) throw new InvalidOperationException("NVML 初始化失败");

        initialized = true;
        if (nvmlDeviceGetHandleByIndex_v2(0, out device) != 0)
        {
            Dispose();
            throw new InvalidOperationException("没有可用的 NVIDIA 设备");
        }

        byte[] buf = new byte[128];
        if (nvmlDeviceGetName(device, buf, (uint)buf.Length) == 0)
        {
            string name = Encoding.ASCII.GetString(buf).TrimEnd('\0').Trim();
            if (name.Length > 0) Name = name;
        }
    }

    public bool TrySample(out double gpuPercent, out double memUsedMb, out double memTotalMb, out double tempC)
    {
        gpuPercent = 0;
        memUsedMb = 0;
        memTotalMb = 0;
        tempC = -1;

        Utilization u;
        if (nvmlDeviceGetUtilizationRates(device, out u) != 0) return false;
        gpuPercent = u.Gpu;

        MemoryInfo m;
        if (nvmlDeviceGetMemoryInfo(device, out m) == 0 && m.Total > 0)
        {
            memUsedMb = m.Used / 1048576.0;
            memTotalMb = m.Total / 1048576.0;
        }

        uint t;
        if (nvmlDeviceGetTemperature(device, 0, out t) == 0) tempC = t;
        return true;
    }

    public void Dispose()
    {
        if (!initialized) return;
        initialized = false;
        try { nvmlShutdown(); }
        catch { }
    }
}

// ---------------------------------------------------------------------------
//  GPU Engine 计数器回退（非 NVIDIA 或 NVML 不可用时）
// ---------------------------------------------------------------------------
sealed class GpuEngineFallback : IDisposable
{
    PerformanceCounterCategory category;
    readonly List<PerformanceCounter> counters = new List<PerformanceCounter>();
    DateTime nextRefresh = DateTime.MinValue;

    public bool Available { get; private set; }

    public GpuEngineFallback()
    {
        try
        {
            category = new PerformanceCounterCategory("GPU Engine");
            Available = true;
        }
        catch
        {
            Available = false;
        }
    }

    public bool TrySample(out double percent)
    {
        percent = 0;
        if (!Available) return false;

        if (DateTime.UtcNow >= nextRefresh) Refresh();

        Dictionary<string, double> byEngine = new Dictionary<string, double>();
        foreach (PerformanceCounter pc in counters)
        {
            try
            {
                double v = pc.NextValue();
                string key = EngineKey(pc.InstanceName);
                double old;
                byEngine.TryGetValue(key, out old);
                byEngine[key] = old + Math.Max(0, v);
            }
            catch { }
        }

        double best = 0;
        foreach (double v in byEngine.Values)
            if (v > best) best = v;
        percent = Math.Min(100, best);
        return true;
    }

    void Refresh()
    {
        nextRefresh = DateTime.UtcNow.AddSeconds(12);
        foreach (PerformanceCounter pc in counters)
        {
            try { pc.Dispose(); }
            catch { }
        }
        counters.Clear();
        if (!Available) return;

        string[] names;
        try { names = category.GetInstanceNames(); }
        catch { return; }

        foreach (string name in names)
        {
            if (counters.Count >= 64) break;
            try
            {
                PerformanceCounter pc = new PerformanceCounter(
                    "GPU Engine", "Utilization Percentage", name, true);
                pc.NextValue();
                counters.Add(pc);
            }
            catch { }
        }
    }

    static string EngineKey(string instance)
    {
        if (instance == null) return "";
        int luid = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
        if (luid < 0) return instance;
        int type = instance.IndexOf("_engtype_", luid, StringComparison.OrdinalIgnoreCase);
        return type > luid ? instance.Substring(luid, type - luid) : instance.Substring(luid);
    }

    public void Dispose()
    {
        foreach (PerformanceCounter pc in counters)
        {
            try { pc.Dispose(); }
            catch { }
        }
        counters.Clear();
        Available = false;
    }
}

// ---------------------------------------------------------------------------
//  CPU / GPU 型号缩写（"AMD Ryzen 5 3600 6-Core Processor" → "Ryzen 5 3600"）
// ---------------------------------------------------------------------------
public static class ChipInfo
{
    public static string CpuName()
    {
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                return k == null ? "" : (Convert.ToString(k.GetValue("ProcessorNameString")) ?? "").Trim();
        }
        catch { return ""; }
    }

    public static string ShortChip(string name)
    {
        string s = (name ?? "").Trim().Replace("(R)", "").Replace("(TM)", "");
        string[] prefixes =
        {
            "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ", "AMD ",
            "Intel Core ", "Intel "
        };
        foreach (string p in prefixes)
        {
            if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(p.Length);
                break;
            }
        }

        int cut = s.IndexOf(" CPU @", StringComparison.OrdinalIgnoreCase);
        if (cut > 0) s = s.Substring(0, cut);
        cut = s.IndexOf(" Processor", StringComparison.OrdinalIgnoreCase);
        if (cut > 0) s = s.Substring(0, cut);
        cut = s.IndexOf("-Core", StringComparison.OrdinalIgnoreCase);
        if (cut > 0)
        {
            int space = s.LastIndexOf(' ', cut);
            if (space > 0) s = s.Substring(0, space);
        }
        return s.Trim();
    }
}
