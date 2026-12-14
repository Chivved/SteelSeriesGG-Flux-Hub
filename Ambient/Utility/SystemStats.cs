using System.Runtime.InteropServices;

namespace Ambient;

/// <summary>
/// System monitor readings, sampled once a second on a pool thread and only while the "system" screen
/// is showing (it stops by itself a few seconds after the screen goes away). Everything comes from what
/// Windows already offers to any program, the same sources Task Manager uses. No driver is installed and
/// nothing is injected:
///   CPU %         GetSystemTimes: the share of time the processors were busy over the last second. Plain
///                 and steady on every PC (Task Manager's "utility" number also scales with boost clocks)
///   CPU clock     "% Processor Performance" x "Processor Frequency"
///   RAM           GlobalMemoryStatusEx
///   GPU %, VRAM   counters "GPU Engine" (busiest engine, like Task Manager) and "GPU Adapter Memory",
///                 for the graphics card with the most memory (DXGI)
///   GPU temp      the driver's own report (D3DKMT, what Task Manager shows), or NVIDIA's nvml.dll
///   CPU temp      Windows has no driver-free way to read it, so it comes from HWiNFO's shared memory
///                 when HWiNFO runs with "Shared Memory Support" on (otherwise it isn't shown)
///   FPS           RivaTuner Statistics Server's shared memory, when RTSS runs (MSI Afterburner installs
///                 it), for the game in the foreground (otherwise "--")
/// </summary>
public static class SystemStats
{
    public const int History = 64;

    public sealed record Reading(
        double Cpu, double CpuGhz, double? CpuTemp,
        double Gpu, double? GpuTemp, double VramUsedGb, double VramTotalGb,
        double RamUsedGb, double RamTotalGb,
        double? Fps, string? GpuName);

    private static readonly object Gate = new();
    private static Reading? _last;
    private static readonly Dictionary<string, double[]> Hist = new();
    private static int _histPos;
    private static long _wantedUntil, _nextSample;
    private static volatile bool _busy;
    private static bool _initDone;

    /// <summary>The latest reading (null until the first sample). Calling it keeps sampling on for ~3 s.</summary>
    public static Reading? Get(long nowMs)
    {
        _wantedUntil = nowMs + 3000;
        if (nowMs >= _nextSample && !_busy)
        {
            _busy = true;
            _nextSample = nowMs + 1000;
            Task.Run(() =>
            {
                try { Sample(); }
                catch (Exception ex) { Log.Write("System monitor: " + ex.Message); }
                finally { _busy = false; }
            });
        }
        lock (Gate) return _last;
    }

    /// <summary>The last <see cref="History"/> values of a metric ("cpu", "gpu", "ram", "vram", "fps"), oldest first, 0..1 (fps: raw).</summary>
    public static double[] HistoryOf(string metric)
    {
        lock (Gate)
        {
            var outArr = new double[History];
            if (!Hist.TryGetValue(metric, out var h)) return outArr;
            for (int i = 0; i < History; i++) outArr[i] = h[(_histPos + i) % History];
            return outArr;
        }
    }

    // ---- sampling ----

    private static Pdh? _pdh;
    private static Gpu.Adapter? _gpu;

    private static void Sample()
    {
        if (!_initDone)
        {
            _initDone = true;
            _pdh = Pdh.TryCreate();
            _gpu = Gpu.FindMain();
            if (_gpu is not null) Log.Write($"System monitor: GPU = {_gpu.Name}");
        }

        double cpu = 0, ghz = 0, gpu = 0, vram = 0;
        if (_pdh is not null)
        {
            _pdh.Collect();
            double perf = _pdh.Single(_pdh.CpuPerf), mhz = _pdh.Single(_pdh.CpuFreq);
            ghz = perf * mhz / 100 / 1000;
            if (_gpu is not null)
            {
                gpu = Math.Clamp(_pdh.GpuBusiest(_gpu.PdhLuid), 0, 100);
                vram = _pdh.SumFor(_pdh.GpuMem, _gpu.PdhLuid) / 1e9;
            }
        }

        cpu = CpuBusy();

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        GlobalMemoryStatusEx(ref mem);
        double ramTotal = mem.TotalPhys / 1e9, ramUsed = (mem.TotalPhys - mem.AvailPhys) / 1e9;

        var r = new Reading(cpu, ghz, HwInfo.CpuTemp(), gpu, _gpu?.Temperature(),
            vram, (_gpu?.DedicatedBytes ?? 0) / 1e9, ramUsed, ramTotal, Rtss.ForegroundFps(), _gpu?.Name);

        lock (Gate)
        {
            _last = r;
            Push("cpu", cpu / 100);
            Push("gpu", gpu / 100);
            Push("ram", ramTotal > 0 ? ramUsed / ramTotal : 0);
            Push("vram", r.VramTotalGb > 0 ? vram / r.VramTotalGb : 0);
            Push("fps", r.Fps ?? 0);
            _histPos = (_histPos + 1) % History;
        }
    }

    private static void Push(string key, double v)
    {
        if (!Hist.TryGetValue(key, out var h)) Hist[key] = h = new double[History];
        h[_histPos] = v;
    }

    /// <summary>--probe: one reading as text, for checking what this PC reports.</summary>
    public static string Probe()
    {
        Get(0);
        Thread.Sleep(1200);
        _nextSample = 0;
        Get(0);
        Thread.Sleep(600);
        var r = Get(0);
        return r is null ? "no reading" :
            $"CPU {r.Cpu:F0}% {r.CpuGhz:F2} GHz temp {(r.CpuTemp?.ToString("F0") ?? "n/a (needs HWiNFO shared memory)")}\n" +
            $"GPU {r.GpuName ?? "none"}: {r.Gpu:F0}% temp {(r.GpuTemp?.ToString("F0") ?? "n/a")} VRAM {r.VramUsedGb:F1}/{r.VramTotalGb:F1} GB\n" +
            $"RAM {r.RamUsedGb:F1}/{r.RamTotalGb:F1} GB\n" +
            $"FPS {(r.Fps?.ToString("F0") ?? "n/a (needs RTSS and a game in front)")}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private static long _idle, _busyTotal, _timesAt;
    private static double _cpu;

    /// <summary>CPU busy % since the previous sample (kernel time includes idle time, so busy = kernel + user - idle).
    /// After a pause (the screen was away) the first sample only restarts the count.</summary>
    private static double CpuBusy()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return _cpu;
        long total = kernel + user, now = Environment.TickCount64;
        if (_timesAt != 0 && now - _timesAt < 3000)
        {
            long dTotal = total - _busyTotal, dIdle = idle - _idle;
            if (dTotal > 0) _cpu = Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
        }
        _idle = idle; _busyTotal = total; _timesAt = now;
        return _cpu;
    }
}

/// <summary>Windows performance counters through pdh.dll (wildcard counters pick up new processes by themselves).</summary>
internal sealed class Pdh
{
    private readonly IntPtr _q;
    public readonly IntPtr CpuUtility, CpuPerf, CpuFreq, GpuEngine, GpuMem;

    private Pdh(IntPtr q, IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e) { _q = q; CpuUtility = a; CpuPerf = b; CpuFreq = c; GpuEngine = d; GpuMem = e; }

    public static Pdh? TryCreate()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out var q) != 0) return null;
        IntPtr Add(string path) => PdhAddEnglishCounter(q, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;
        var p = new Pdh(q,
            Add(@"\Processor Information(_Total)\% Processor Utility"),
            Add(@"\Processor Information(_Total)\% Processor Performance"),
            Add(@"\Processor Information(_Total)\Processor Frequency"),
            Add(@"\GPU Engine(*)\Utilization Percentage"),
            Add(@"\GPU Adapter Memory(*)\Dedicated Usage"));
        PdhCollectQueryData(q); // rates need two samples; the first real one comes a second later
        return p;
    }

    public void Collect() => PdhCollectQueryData(_q);

    public double Single(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return 0;
        return PdhGetFormattedCounterValue(counter, FmtDouble | FmtNoCap, out _, out var v) == 0 && v.Status == 0 ? v.Value : 0;
    }

    /// <summary>Task Manager's GPU %: per engine, the sum over processes; then the busiest engine.</summary>
    public double GpuBusiest(string luid)
    {
        var perEngine = new Dictionary<string, double>();
        foreach (var (name, v) in Array(GpuEngine))
        {
            if (!name.Contains(luid, StringComparison.OrdinalIgnoreCase)) continue;
            int at = name.IndexOf("_eng_", StringComparison.Ordinal);
            if (at < 0) continue;
            string eng = name[at..];
            perEngine[eng] = perEngine.GetValueOrDefault(eng) + v;
        }
        return perEngine.Count == 0 ? 0 : perEngine.Values.Max();
    }

    public double SumFor(IntPtr counter, string luid) =>
        Array(counter).Where(p => p.name.Contains(luid, StringComparison.OrdinalIgnoreCase)).Sum(p => p.v);

    private List<(string name, double v)> Array(IntPtr counter)
    {
        var list = new List<(string, double)>();
        if (counter == IntPtr.Zero) return list;
        uint size = 0;
        int rc = PdhGetFormattedCounterArray(counter, FmtDouble | FmtNoCap, ref size, out uint count, IntPtr.Zero);
        if (rc != MoreData || size == 0) return list;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, FmtDouble | FmtNoCap, ref size, out count, buf) != 0) return list;
            int stride = IntPtr.Size + 16;
            for (int i = 0; i < count; i++)
            {
                var item = buf + i * stride;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                uint status = (uint)Marshal.ReadInt32(item + IntPtr.Size);
                double val = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + IntPtr.Size + 8));
                if (status == 0) list.Add((name, val));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    private const uint FmtDouble = 0x200, FmtNoCap = 0x8000;
    private const int MoreData = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Explicit)]
    private struct FmtValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
}

/// <summary>The main graphics card: picked through DXGI, temperature from the driver (D3DKMT) or nvml.dll.</summary>
internal static unsafe class Gpu
{
    public sealed class Adapter
    {
        public string Name = "";
        public uint Vendor;
        public uint LuidLow;
        public int LuidHigh;
        public ulong DedicatedBytes;
        public string PdhLuid => $"luid_0x{LuidHigh:X8}_0x{LuidLow:X8}";
        private uint _kmt;
        private bool _kmtTried, _kmtWorks = true;
        private IntPtr _nvml;
        private bool _nvmlTried;

        public double? Temperature()
        {
            if (Vendor == 0x10DE && Nvml() is double n) return n;
            return Kmt();
        }

        private double? Kmt()
        {
            if (!_kmtWorks) return null;
            if (!_kmtTried)
            {
                _kmtTried = true;
                var open = new OpenAdapterFromLuid { LuidLow = LuidLow, LuidHigh = LuidHigh };
                if (D3DKMTOpenAdapterFromLuid(ref open) != 0) { _kmtWorks = false; return null; }
                _kmt = open.Handle;
            }
            var perf = new AdapterPerfData();
            var q = new QueryAdapterInfo { Adapter = _kmt, Type = 62 /* KMTQAITYPE_ADAPTERPERFDATA */, Data = (IntPtr)(&perf), Size = (uint)sizeof(AdapterPerfData) };
            if (D3DKMTQueryAdapterInfo(ref q) != 0) { _kmtWorks = false; return null; }
            return perf.Temperature is > 0 and < 2000 ? perf.Temperature / 10.0 : null;
        }

        private double? Nvml()
        {
            if (!_nvmlTried)
            {
                _nvmlTried = true;
                if (NativeLibrary.TryLoad("nvml.dll", out var lib))
                {
                    var init = (delegate* unmanaged[Stdcall]<int>)NativeLibrary.GetExport(lib, "nvmlInit_v2");
                    if (init() == 0)
                    {
                        var byIndex = (delegate* unmanaged[Stdcall]<uint, IntPtr*, int>)NativeLibrary.GetExport(lib, "nvmlDeviceGetHandleByIndex_v2");
                        IntPtr dev;
                        if (byIndex(0, &dev) == 0) { _nvml = dev; _nvmlLib = lib; }
                    }
                }
            }
            if (_nvml == IntPtr.Zero) return null;
            var temp = (delegate* unmanaged[Stdcall]<IntPtr, int, uint*, int>)NativeLibrary.GetExport(_nvmlLib, "nvmlDeviceGetTemperature");
            uint t;
            return temp(_nvml, 0, &t) == 0 ? t : null;
        }
        private IntPtr _nvmlLib;
    }

    /// <summary>The hardware adapter with the most dedicated memory (the graphics card, not the CPU's own graphics).</summary>
    public static Adapter? FindMain()
    {
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(&iid, out IntPtr factory) != 0) return null;
            Adapter? best = null;
            try
            {
                var vt = *(IntPtr**)factory;
                var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vt[12];
                for (uint i = 0; ; i++)
                {
                    IntPtr adapter;
                    if (enumAdapters1(factory, i, &adapter) != 0) break;
                    var avt = *(IntPtr**)adapter;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)avt[10];
                    AdapterDesc1 d;
                    if (getDesc1(adapter, &d) == 0 && (d.Flags & 2) == 0 /* not software */)
                    {
                        var a = new Adapter
                        {
                            Name = new string(d.Description).TrimEnd('\0'),
                            Vendor = d.VendorId, LuidLow = d.LuidLow, LuidHigh = d.LuidHigh,
                            DedicatedBytes = (ulong)d.DedicatedVideoMemory,
                        };
                        if (best is null || a.DedicatedBytes > best.DedicatedBytes) best = a;
                    }
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint>)avt[2])(adapter);
                }
            }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)factory)[2])(factory); }
            return best;
        }
        catch (Exception ex) { Log.Write("System monitor: no GPU info: " + ex.Message); return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapterFromLuid { public uint LuidLow; public int LuidHigh; public uint Handle; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapterInfo { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterPerfData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
        public uint FanRPM, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(Guid* riid, out IntPtr factory);
    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapterFromLuid a);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref QueryAdapterInfo q);
}

/// <summary>CPU temperature from HWiNFO's shared memory ("Shared Memory Support" in HWiNFO's settings), if it's there.</summary>
internal static class HwInfo
{
    private static long _nextTry;

    public static double? CpuTemp()
    {
        if (Environment.TickCount64 < _nextTry) return null;
        try
        {
            using var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read);
            using var v = mmf.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
            if (v.ReadUInt32(0) != 0x53695748) return null; // "HWiS"
            uint readOff = v.ReadUInt32(32), readSize = v.ReadUInt32(36), readCount = v.ReadUInt32(40);
            double? best = null;
            int bestRank = 99;
            var label = new byte[128];
            for (uint i = 0; i < readCount; i++)
            {
                long at = readOff + i * (long)readSize;
                if (v.ReadUInt32(at) != 1) continue; // SENSOR_TYPE_TEMP
                v.ReadArray(at + 12, label, 0, 128);
                string name = System.Text.Encoding.ASCII.GetString(label).TrimEnd('\0');
                int z = name.IndexOf('\0'); if (z >= 0) name = name[..z];
                int rank = name.StartsWith("CPU (Tctl/Tdie)") ? 0 : name.StartsWith("CPU Package") ? 1 : name.StartsWith("CPU Die (average)") ? 2 : name == "CPU" ? 3 : 99;
                if (rank < bestRank) { bestRank = rank; best = v.ReadDouble(at + 12 + 128 + 128 + 16); }
            }
            return best;
        }
        catch { _nextTry = Environment.TickCount64 + 15_000; return null; } // not running: look again in 15 s
    }
}

/// <summary>Frame rate of the foreground game from RivaTuner Statistics Server's shared memory, if RTSS runs.</summary>
internal static class Rtss
{
    private static long _nextTry;

    public static double? ForegroundFps()
    {
        if (Environment.TickCount64 < _nextTry) return null;
        try
        {
            using var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read);
            using var v = mmf.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
            if (v.ReadUInt32(0) != 0x52545353 || v.ReadUInt32(4) < 0x00020000) return null; // "RTSS" v2+
            uint entrySize = v.ReadUInt32(8), arrOff = v.ReadUInt32(12), arrSize = v.ReadUInt32(16);
            GetWindowThreadProcessId(GetForegroundWindow(), out uint fg);
            for (uint i = 0; i < arrSize; i++)
            {
                long at = arrOff + i * (long)entrySize;
                if (v.ReadUInt32(at) != fg || fg == 0) continue;
                uint t0 = v.ReadUInt32(at + 268), t1 = v.ReadUInt32(at + 272), frames = v.ReadUInt32(at + 276);
                return t1 > t0 && frames > 0 ? 1000.0 * frames / (t1 - t0) : null;
            }
            return null;
        }
        catch { _nextTry = Environment.TickCount64 + 15_000; return null; }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
