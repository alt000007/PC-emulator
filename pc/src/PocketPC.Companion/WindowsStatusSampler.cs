using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Status;

namespace PocketPC.Companion;

/// <summary>
/// The PC's load and temperatures, read only while a phone watches (<see cref="Start"/> … <see cref="Stop"/>):
/// <list type="bullet">
/// <item>CPU: <c>GetSystemTimes</c>; RAM: <c>GlobalMemoryStatusEx</c>.</item>
/// <item>GPU load and memory: the "GPU Engine" and "GPU Adapter Memory" performance counters Task Manager uses (any
/// brand). Load is the busiest engine type, summed over all programs.</item>
/// <item>GPU temperature: the graphics driver's performance data (what Task Manager shows; WDDM 2.4+ drivers).</item>
/// <item>CPU temperature needs a kernel driver, which PocketPC doesn't install: it's read from LibreHardwareMonitor
/// (or Open Hardware Monitor) or HWiNFO when one of them is running, else it's unknown.</item>
/// <item>StreamPilot: whether its process is running.</item>
/// </list>
/// </summary>
internal sealed class WindowsStatusSampler : IStatusSampler, IDisposable
{
    private static readonly TimeSpan SensorRetry = TimeSpan.FromSeconds(30);
    private static readonly string[] HwInfoCpuLabels = ["CPU (Tctl/Tdie)", "CPU Package", "CPU (Tdie)", "CPU Die (average)", "CPU (Tctl)", "Core Max", "CPU"];
    private static readonly string[] LhmCpuNames = ["Core (Tctl/Tdie)", "CPU Package", "Core (Tdie)", "Core (Tctl)", "Core Max", "Core Average"];

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private ulong _lastIdle;
    private ulong _lastTotal;
    private IntPtr _query;
    private IntPtr _engineCounter;
    private IntPtr _memoryCounter;
    private bool _pdhPrimed;
    private List<uint>? _adapters;
    private long _sensorsCheckedAt = long.MinValue;
    private string? _wmiNamespace;
    private bool _hwinfo;

    public WindowsStatusSampler(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;

    /// <summary>Why GPU load can't be read (no counters on this PC…), for diagnostics.</summary>
    public string? GpuError { get; private set; }

    public void Start()
    {
        lock (_lock)
        {
            _lastIdle = _lastTotal = 0;
            OpenPdh();
            OpenAdapters();
            _sensorsCheckedAt = long.MinValue;
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            ClosePdh();
            CloseAdapters();
        }
    }

    public void Dispose() => Stop();

    public StatusSample Sample()
    {
        lock (_lock)
        {
            var (used, total) = Memory();
            var (gpu, gpuMemory) = Gpu();
            var (cpuTemp, source) = CpuTemperature();
            return new StatusSample
            {
                Cpu = Cpu(),
                RamUsedMb = used,
                RamTotalMb = total,
                Gpu = gpu,
                GpuMemoryUsedMb = gpuMemory,
                GpuTemp = GpuTemperature(),
                CpuTemp = cpuTemp,
                CpuTempSource = source,
                StreamPilot = Running("StreamPilot"),
            };
        }
    }

    // ---- CPU and RAM ----

    private double? Cpu()
    {
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            return null;
        }

        var idle = idleTime.Value;
        var total = kernelTime.Value + userTime.Value; // kernel time includes idle time
        double? load = null;
        if (_lastTotal != 0 && total > _lastTotal)
        {
            var busy = 1.0 - ((double)(idle - _lastIdle) / (total - _lastTotal));
            load = Math.Clamp(busy * 100, 0, 100);
        }

        _lastIdle = idle;
        _lastTotal = total;
        return load;
    }

    private static (long? UsedMb, long? TotalMb) Memory()
    {
        var status = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            return (null, null);
        }

        const long Mb = 1024 * 1024;
        return ((long)(status.TotalPhys - status.AvailPhys) / Mb, (long)status.TotalPhys / Mb);
    }

    // ---- GPU load and memory (performance counters) ----

    private void OpenPdh()
    {
        ClosePdh();
        GpuError = null;
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
        {
            GpuError = "no performance counters";
            _query = IntPtr.Zero;
            return;
        }

        // English names, whatever language Windows is in. "*" picks up programs that start using the GPU later.
        if (PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engineCounter) != 0)
        {
            GpuError = "no GPU engine counters (old driver or Windows)";
            _engineCounter = IntPtr.Zero;
        }

        if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _memoryCounter) != 0)
        {
            _memoryCounter = IntPtr.Zero;
        }

        _pdhPrimed = PdhCollectQueryData(_query) == 0; // load is a rate: the first reading only sets the start
    }

    private void ClosePdh()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }

        _engineCounter = _memoryCounter = IntPtr.Zero;
        _pdhPrimed = false;
    }

    private (double? Load, long? MemoryMb) Gpu()
    {
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0)
        {
            return (null, null);
        }

        if (!_pdhPrimed)
        {
            _pdhPrimed = true;
            return (null, null);
        }

        double? load = null;
        if (_engineCounter != IntPtr.Zero && Values(_engineCounter) is { } engines)
        {
            // "pid_1234_luid_0x…_0x…_phys_0_eng_3_engtype_3D": add up every program per GPU and engine type, then
            // take the busiest, like Task Manager's "GPU" column.
            var byEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in engines)
            {
                var luid = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                var type = name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                var phys = name.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
                if (luid < 0 || type < 0 || phys < luid)
                {
                    continue;
                }

                var key = name[luid..phys] + "|" + name[(type + 8)..];
                byEngine[key] = byEngine.GetValueOrDefault(key) + value;
            }

            load = byEngine.Count == 0 ? 0 : Math.Clamp(byEngine.Values.Max(), 0, 100);
        }

        long? memory = null;
        if (_memoryCounter != IntPtr.Zero && Values(_memoryCounter) is { Count: > 0 } adapters)
        {
            memory = (long)(adapters.Max(a => a.Value) / (1024 * 1024));
        }

        return (load, memory);
    }

    private static List<(string Name, double Value)>? Values(IntPtr counter)
    {
        uint size = 0;
        uint count;
        var status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble | PdhFmtNoCap100, ref size, out count, IntPtr.Zero);
        if (status != PdhMoreData || size == 0)
        {
            return status == 0 ? [] : null;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble | PdhFmtNoCap100, ref size, out count, buffer) != 0)
            {
                return null;
            }

            var items = new List<(string, double)>((int)count);
            var itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_W>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_W>(buffer + (i * itemSize));
                if (item.Value.CStatus is 0 or 1 && Marshal.PtrToStringUni(item.Name) is { } name)
                {
                    items.Add((name, item.Value.DoubleValue));
                }
            }

            return items;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // ---- GPU temperature (driver performance data) ----

    private void OpenAdapters()
    {
        CloseAdapters();
        try
        {
            var enumerate = new D3DKMT_ENUMADAPTERS2();
            if (D3DKMTEnumAdapters2(ref enumerate) != 0 || enumerate.NumAdapters == 0)
            {
                return;
            }

            var size = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
            enumerate.Adapters = Marshal.AllocHGlobal(size * (int)enumerate.NumAdapters);
            try
            {
                if (D3DKMTEnumAdapters2(ref enumerate) != 0)
                {
                    return;
                }

                _adapters = [];
                for (var i = 0; i < enumerate.NumAdapters; i++)
                {
                    _adapters.Add(Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(enumerate.Adapters + (i * size)).Adapter);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(enumerate.Adapters);
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            _adapters = null; // older Windows
        }
    }

    private void CloseAdapters()
    {
        foreach (var adapter in _adapters ?? [])
        {
            var close = new D3DKMT_CLOSEADAPTER { Adapter = adapter };
            D3DKMTCloseAdapter(ref close);
        }

        _adapters = null;
    }

    /// <summary>The hottest graphics adapter that reports a temperature (deci-degrees from the driver); null if none.</summary>
    private double? GpuTemperature()
    {
        double? hottest = null;
        foreach (var adapter in _adapters ?? [])
        {
            if (AdapterTemperature(adapter) is { } celsius && (hottest is null || celsius > hottest))
            {
                hottest = celsius;
            }
        }

        return hottest;
    }

    private static double? AdapterTemperature(uint adapter)
    {
        var size = Marshal.SizeOf<D3DKMT_ADAPTER_PERFDATA>();
        var data = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new D3DKMT_ADAPTER_PERFDATA { PhysicalAdapterIndex = 0 }, data, false);
            var query = new D3DKMT_QUERYADAPTERINFO
            {
                Adapter = adapter,
                Type = KmtQaiTypeAdapterPerfData,
                PrivateDriverData = data,
                PrivateDriverDataSize = (uint)size,
            };
            if (D3DKMTQueryAdapterInfo(ref query) != 0)
            {
                return null; // software adapter, or a driver older than WDDM 2.4
            }

            var temperature = Marshal.PtrToStructure<D3DKMT_ADAPTER_PERFDATA>(data).Temperature / 10.0;
            return temperature is > 0 and < 150 ? temperature : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    // ---- CPU temperature (LibreHardwareMonitor / HWiNFO) ----

    private (double? Celsius, string? Source) CpuTemperature()
    {
        // A tool found earlier is read every time; while none is found, look again every 30 s (not every reading).
        if (_wmiNamespace is { } known)
        {
            if (WmiCpuTemperature(known) is { } value)
            {
                return (value, SourceName(known));
            }

            _wmiNamespace = null;
        }

        if (_hwinfo)
        {
            if (HwInfoCpuTemperature() is { } value)
            {
                return (value, "HWiNFO");
            }

            _hwinfo = false;
        }

        var now = Stopwatch.GetTimestamp();
        if (_sensorsCheckedAt != long.MinValue && Stopwatch.GetElapsedTime(_sensorsCheckedAt, now) < SensorRetry)
        {
            return (null, null);
        }

        _sensorsCheckedAt = now;
        foreach (var ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
        {
            if (WmiCpuTemperature(ns) is { } value)
            {
                _wmiNamespace = ns;
                return (value, SourceName(ns));
            }
        }

        if (HwInfoCpuTemperature() is { } hw)
        {
            _hwinfo = true;
            return (hw, "HWiNFO");
        }

        return (null, null);
    }

    private static string SourceName(string ns) =>
        ns.EndsWith("LibreHardwareMonitor", StringComparison.Ordinal) ? "LibreHardwareMonitor" : "Open Hardware Monitor";

    private double? WmiCpuTemperature(string ns)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(ns, "SELECT Name, Value, Parent FROM Sensor WHERE SensorType='Temperature'");
            searcher.Options.Timeout = TimeSpan.FromSeconds(1);
            var cpu = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var sensor in searcher.Get())
            {
                using (sensor)
                {
                    var parent = sensor["Parent"] as string ?? "";
                    if (parent.Contains("cpu", StringComparison.OrdinalIgnoreCase) && sensor["Name"] is string name && sensor["Value"] is float value)
                    {
                        cpu[name] = value;
                    }
                }
            }

            foreach (var name in LhmCpuNames)
            {
                if (cpu.TryGetValue(name, out var value) && value is > 0 and < 150)
                {
                    return value;
                }
            }

            return cpu.Values.Where(v => v is > 0 and < 150).Select(v => (double?)v).Max();
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException)
        {
            _logger.LogTrace(e, "No CPU temperature from {Namespace}", ns);
            return null;
        }
    }

    /// <summary>HWiNFO's shared memory (Settings → "Shared Memory Support"), layout from HWiNFO's public SDK.</summary>
    private double? HwInfoCpuTemperature()
    {
        try
        {
            using var file = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
            using var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != 0x53695748) // "HWiS"
            {
                return null;
            }

            var offset = view.ReadUInt32(32);
            var size = view.ReadUInt32(36);
            var count = Math.Min(view.ReadUInt32(40), 10000u);
            var readings = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var label = new byte[128];
            for (uint i = 0; i < count; i++)
            {
                long at = offset + (i * size);
                if (view.ReadUInt32(at) != 1) // temperature
                {
                    continue;
                }

                view.ReadArray(at + 12, label, 0, label.Length); // szLabelOrig
                var length = Array.IndexOf(label, (byte)0);
                var text = Encoding.ASCII.GetString(label, 0, length < 0 ? label.Length : length);
                readings.TryAdd(text, view.ReadDouble(at + 284)); // Value
            }

            foreach (var name in HwInfoCpuLabels)
            {
                if (readings.TryGetValue(name, out var value) && value is > 0 and < 150)
                {
                    return value;
                }
            }

            return null;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // HWiNFO isn't running (or its shared memory is off)
        }
    }

    private static bool Running(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    // ---- Win32 ----

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;
    private const uint PdhMoreData = 0x800007D2;
    private const int KmtQaiTypeAdapterPerfData = 62;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;

        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM_W
    {
        public IntPtr Name;
        public PDH_FMT_COUNTERVALUE Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ENUMADAPTERS2
    {
        public uint NumAdapters;
        public IntPtr Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTERINFO
    {
        public uint Adapter;
        public uint LuidLow;
        public int LuidHigh;
        public uint NumOfSources;
        public int PrecisePresentRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint Adapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint Adapter;
        public int Type;
        public IntPtr PrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    /// <summary>d3dkmthk.h (WDDM 2.4): temperature in tenths of a degree.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 enumerate);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO query);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER close);
}
