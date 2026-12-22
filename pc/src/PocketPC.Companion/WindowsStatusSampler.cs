using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Status;

namespace PocketPC.Companion;

/// <summary>
/// The PC's load and temperatures, read only while a phone watches (<see cref="Start"/> … <see cref="Stop"/>).
/// "Verify, never assume": every reading is either a real value or comes with a note saying why it's missing and the
/// one step that fixes it (<see cref="StatusSample.Notes"/>).
/// <list type="bullet">
/// <item>CPU: <c>GetSystemTimes</c>; RAM: <c>GlobalMemoryStatusEx</c>.</item>
/// <item>GPU load and memory: the graphics vendor's own interface first (AMD ADL, NVIDIA NVML: see
/// <see cref="IGpuVendorReader"/>); Windows' "GPU Engine" / "GPU Adapter Memory" counters only when that has
/// nothing (Intel and other cards), opened only then.</item>
/// <item>GPU temperature: the graphics driver's performance data (what Task Manager shows; WDDM 2.4+ drivers).</item>
/// <item>CPU temperature needs a kernel driver, which PocketPC doesn't install. Best source: LibreHardwareMonitor's
/// web server (<c>http://127.0.0.1:8085/data.json</c>, only on this PC); then LibreHardwareMonitor / Open Hardware
/// Monitor through WMI, or HWiNFO's shared memory.</item>
/// <item>StreamPilot: whether its process is running.</item>
/// </list>
/// </summary>
internal sealed class WindowsStatusSampler : IStatusSampler, IDisposable
{
    public const int DefaultLhmPort = 8085;

    private const string Counters = "Windows counters";
    private const string CountersFix =
        "Windows' GPU counters can be repaired by an administrator: see \"GPU counters\" in PocketPC's README.";

    private static readonly TimeSpan SensorRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WebRetry = TimeSpan.FromSeconds(15);
    private static readonly string[] HwInfoCpuLabels = ["CPU (Tctl/Tdie)", "CPU Package", "CPU (Tdie)", "CPU Die (average)", "CPU (Tctl)", "Core Max", "CPU"];
    private static readonly string[] LhmCpuNames = ["Core (Tctl/Tdie)", "CPU Package", "Core (Tdie)", "Core (Tctl)", "Core Max", "Core Average"];

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly HttpClient _http;
    private ulong _lastIdle;
    private ulong _lastTotal;
    private IntPtr _query;
    private IntPtr _engineCounter;
    private IntPtr _memoryCounter;
    private bool _pdhOpened;
    private bool _pdhPrimed;
    private List<uint>? _adapters;
    private List<IGpuVendorReader> _vendors = [];
    private bool _vendorsOpened;
    private long _sensorsCheckedAt = long.MinValue;
    private long _webFailedAt = long.MinValue;
    private string? _wmiNamespace;
    private bool _hwinfo;

    public WindowsStatusSampler(ILogger? logger = null, HttpMessageHandler? handler = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromMilliseconds(700) })
        {
            Timeout = TimeSpan.FromSeconds(1.5),
        };
    }

    /// <summary>Why Windows' GPU counters can't be read (no counters, PDH error…), or null.</summary>
    public string? GpuError { get; private set; }

    /// <summary>LibreHardwareMonitor's web server port (its own setting when readable, else 8085).</summary>
    public int LhmPort { get; private set; } = DefaultLhmPort;

    public void Start()
    {
        lock (_lock)
        {
            _lastIdle = _lastTotal = 0;
            OpenVendors();
            OpenAdapters();
            _sensorsCheckedAt = long.MinValue;
            _webFailedAt = long.MinValue;
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            ClosePdh();
            CloseAdapters();
            CloseVendors();
        }
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
    }

    public StatusSample Sample()
    {
        lock (_lock)
        {
            if (!_vendorsOpened)
            {
                OpenVendors(); // sampled without Start (self-check)
            }

            var notes = new Dictionary<string, MetricNote>(StringComparer.Ordinal);
            var (used, total) = Memory();
            var cpu = Cpu();
            var gpu = GpuLoadAndMemory(notes);
            var gpuTemp = GpuTemperature();
            if (gpuTemp is null)
            {
                notes[StatusSample.GpuTempKey] = MetricNote.Unavailable(
                    _adapters is { Count: > 0 }
                        ? "The graphics driver doesn't report a temperature to Windows."
                        : "Windows doesn't list a graphics driver that reports temperatures (WDDM 2.4 or newer needed).");
            }

            var (cpuTemp, source, cpuTempNote) = CpuTemperature();
            if (cpuTempNote is not null)
            {
                notes[StatusSample.CpuTempKey] = cpuTempNote;
            }

            return new StatusSample
            {
                Cpu = cpu,
                RamUsedMb = used,
                RamTotalMb = total,
                Gpu = gpu.Load,
                GpuMemoryUsedMb = gpu.MemoryMb,
                GpuMemoryTotalMb = gpu.MemoryTotalMb,
                GpuSource = gpu.Source,
                GpuName = gpu.Name,
                GpuTemp = gpuTemp,
                CpuTemp = cpuTemp,
                CpuTempSource = source,
                StreamPilot = Running("StreamPilot"),
                Notes = notes.Count == 0 ? null : notes,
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

    // ---- GPU load and memory: vendor interface, then Windows' counters ----

    private void OpenVendors()
    {
        CloseVendors();
        _vendorsOpened = true;
        foreach (var open in new Func<IGpuVendorReader?>[] { NvmlReader.Open, AdlReader.Open })
        {
            try
            {
                if (open() is { } reader)
                {
                    _vendors.Add(reader);
                    _logger.LogInformation("GPU readings from {Source} ({Name})", reader.Source, reader.Name);
                }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or SEHException)
            {
                _logger.LogDebug(e, "A GPU vendor interface didn't load");
            }
        }
    }

    private void CloseVendors()
    {
        foreach (var reader in _vendors)
        {
            reader.Dispose();
        }

        _vendors = [];
        _vendorsOpened = false;
    }

    private (double? Load, long? MemoryMb, long? MemoryTotalMb, string? Source, string? Name) GpuLoadAndMemory(Dictionary<string, MetricNote> notes)
    {
        double? load = null;
        long? memory = null, memoryTotal = null;
        string? loadSource = null, memorySource = null, name = null;
        var vendorProblems = new List<string>();
        foreach (var reader in _vendors)
        {
            GpuReading? reading = null;
            try
            {
                reading = reader.Read();
            }
            catch (Exception e) when (e is SEHException or AccessViolationException)
            {
                _logger.LogWarning(e, "{Source} failed", reader.Source);
            }

            if (reader.Problem is { } problem)
            {
                vendorProblems.Add(problem);
            }

            if (reading is null)
            {
                continue;
            }

            name ??= reader.Name;
            if (load is null && reading.LoadPercent is { } l)
            {
                load = l;
                loadSource = reader.Source;
            }

            if (memory is null && reading.MemoryUsedMb is { } m)
            {
                memory = m;
                memoryTotal = reading.MemoryTotalMb;
                memorySource = reader.Source;
            }
        }

        var measuring = false;
        if (load is null || memory is null)
        {
            if (!_pdhOpened)
            {
                OpenPdh();
            }

            var (counterLoad, counterMemory, first) = Gpu();
            measuring = first;
            if (load is null && counterLoad is not null)
            {
                load = counterLoad;
                loadSource = Counters;
            }

            if (memory is null && counterMemory is not null)
            {
                memory = counterMemory;
                memorySource = Counters;
            }
        }
        else
        {
            ClosePdh(); // the vendor interface has both: don't keep Windows' counters open
        }

        if (load is null && !measuring)
        {
            notes[StatusSample.GpuKey] = GpuNote("load", vendorProblems);
        }

        if (memory is null && !measuring)
        {
            notes[StatusSample.GpuMemoryKey] = GpuNote("memory use", vendorProblems);
        }

        var source = loadSource == memorySource || memorySource is null ? loadSource : loadSource is null ? memorySource : loadSource + " + " + memorySource;
        return (load, memory, memoryTotal, source, name);
    }

    private MetricNote GpuNote(string what, List<string> vendorProblems)
    {
        var reason = new StringBuilder();
        if (vendorProblems.Count > 0)
        {
            reason.Append(string.Join(' ', vendorProblems.Distinct())).Append(' ');
        }
        else if (_vendors.Count == 0)
        {
            reason.Append("No NVIDIA or AMD driver interface was found (Intel and other GPUs use Windows' counters). ");
        }
        else
        {
            reason.Append(CultureInfo.InvariantCulture, $"The graphics driver didn't report GPU {what}. ");
        }

        if (GpuError is { } error)
        {
            reason.Append(CultureInfo.InvariantCulture, $"Windows' GPU counters aren't working on this PC ({error}).");
            return MetricNote.Unavailable(reason.ToString().Trim(), CountersFix);
        }

        reason.Append(CultureInfo.InvariantCulture, $"Windows' GPU counters don't list GPU {what} either.");
        return MetricNote.Unavailable(reason.ToString().Trim());
    }

    private void OpenPdh()
    {
        ClosePdh();
        _pdhOpened = true;
        GpuError = null;
        var status = PdhOpenQueryW(null, IntPtr.Zero, out _query);
        if (status != 0)
        {
            GpuError = $"no performance counters, error 0x{status:X8}";
            _query = IntPtr.Zero;
            return;
        }

        // English names, whatever language Windows is in. "*" picks up programs that start using the GPU later.
        status = PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engineCounter);
        if (status != 0)
        {
            GpuError = $"no GPU engine counters, error 0x{status:X8}";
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
        _pdhOpened = false;
    }

    /// <summary>Windows' counters; <c>First</c> is true when this was only the starting reading of a rate.</summary>
    private (double? Load, long? MemoryMb, bool First) Gpu()
    {
        if (_query == IntPtr.Zero)
        {
            return (null, null, false);
        }

        var status = PdhCollectQueryData(_query);
        if (status != 0)
        {
            GpuError = status == PdhNoData ? "PDH_NO_DATA, error 0x800007D5" : $"error 0x{status:X8}";
            return (null, null, false);
        }

        if (!_pdhPrimed)
        {
            _pdhPrimed = true;
            return (null, null, true);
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

        if (load is not null || memory is not null)
        {
            GpuError = null;
        }

        return (load, memory, false);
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

    // ---- CPU temperature: LibreHardwareMonitor's web server, then WMI / HWiNFO ----

    private (double? Celsius, string? Source, MetricNote? Note) CpuTemperature()
    {
        var web = LhmWebCpuTemperature();
        if (web.Celsius is { } fromWeb)
        {
            return (fromWeb, "LibreHardwareMonitor", null);
        }

        // A tool found earlier is read every time; while none is found, look again every 30 s (not every reading).
        if (_wmiNamespace is { } known)
        {
            if (WmiCpuTemperature(known) is { } value)
            {
                return (value, SourceName(known), null);
            }

            _wmiNamespace = null;
        }

        if (_hwinfo)
        {
            if (HwInfoCpuTemperature() is { } value)
            {
                return (value, "HWiNFO", null);
            }

            _hwinfo = false;
        }

        var now = Stopwatch.GetTimestamp();
        if (_sensorsCheckedAt == long.MinValue || Stopwatch.GetElapsedTime(_sensorsCheckedAt, now) >= SensorRetry)
        {
            _sensorsCheckedAt = now;
            foreach (var ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
            {
                if (WmiCpuTemperature(ns) is { } value)
                {
                    _wmiNamespace = ns;
                    return (value, SourceName(ns), null);
                }
            }

            if (HwInfoCpuTemperature() is { } hw)
            {
                _hwinfo = true;
                return (hw, "HWiNFO", null);
            }
        }

        return (null, null, web.Note);
    }

    /// <summary>
    /// CPU temperature from LibreHardwareMonitor's "Remote Web Server" (only asked on this PC, 127.0.0.1). When it
    /// doesn't answer, it's asked again after 15 s, so a missing server never slows the readings down.
    /// </summary>
    private (double? Celsius, MetricNote Note) LhmWebCpuTemperature()
    {
        var lhm = FindLhm();
        LhmPort = lhm.Port ?? DefaultLhmPort;
        var now = Stopwatch.GetTimestamp();
        var skip = _webFailedAt != long.MinValue && Stopwatch.GetElapsedTime(_webFailedAt, now) < WebRetry;
        if (!skip)
        {
            try
            {
                using var response = _http.GetAsync(new Uri($"http://127.0.0.1:{LhmPort}/data.json")).GetAwaiter().GetResult();
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    _webFailedAt = now;
                    return (null, MetricNote.NeedsSetup(
                        "LibreHardwareMonitor's web server asks for a password.",
                        "In LibreHardwareMonitor: Options > Remote Web Server > turn off Authentication."));
                }

                if (response.IsSuccessStatusCode)
                {
                    using var stream = response.Content.ReadAsStream();
                    using var json = JsonDocument.Parse(stream);
                    var reading = LhmData.CpuTemperature(json.RootElement);
                    _webFailedAt = long.MinValue;
                    if (reading.Celsius is { } celsius)
                    {
                        return (celsius, null!);
                    }

                    return (null, MetricNote.NeedsSetup(
                        reading.CpuFound
                            ? "LibreHardwareMonitor sees the CPU but can't read its temperature sensors."
                            : "LibreHardwareMonitor's web server doesn't list the CPU.",
                        "Run LibreHardwareMonitor as administrator (it needs that to read the CPU's sensors)."));
                }

                _webFailedAt = now;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException)
            {
                _webFailedAt = now;
                _logger.LogTrace(e, "LibreHardwareMonitor web server: no answer");
            }
        }

        if (lhm.Running)
        {
            var port = LhmPort == DefaultLhmPort ? "" : $" (port {LhmPort})";
            return (null, MetricNote.NeedsSetup(
                $"LibreHardwareMonitor is running, but its web server{port} isn't answering.",
                "In LibreHardwareMonitor: Options > Remote Web Server > Run."));
        }

        return (null, MetricNote.NeedsSetup(
            "CPU temperature needs LibreHardwareMonitor: Windows can't read it without a driver, and PocketPC doesn't install one.",
            "Start LibreHardwareMonitor as administrator and turn on Options > Remote Web Server > Run."));
    }

    /// <summary>Whether LibreHardwareMonitor runs, and its web server port from its own settings file when readable.</summary>
    private static (bool Running, int? Port) FindLhm()
    {
        var processes = Process.GetProcessesByName("LibreHardwareMonitor");
        try
        {
            if (processes.Length == 0)
            {
                return (false, null);
            }

            // It usually runs as administrator: only the limited query works on it from PocketPC.
            var path = ImagePath(processes[0].Id);
            if (path is null)
            {
                return (true, null);
            }

            var config = Path.Combine(Path.GetDirectoryName(path) ?? "", "LibreHardwareMonitor.config");
            return (true, File.Exists(config) ? ListenerPort(File.ReadAllText(config)) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            return (processes.Length > 0, null);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>The web server port in LibreHardwareMonitor's settings (<c>&lt;add key="listenerPort" value="8085" /&gt;</c>).</summary>
    internal static int? ListenerPort(string config)
    {
        var match = Regex.Match(config, "key=\"listenerPort\"\\s+value=\"(\\d{1,5})\"", RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is > 0 and < 65536 ? port : null;
    }

    private static string? ImagePath(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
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
    private const uint PdhNoData = 0x800007D5;
    private const uint ProcessQueryLimitedInformation = 0x1000;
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 enumerate);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO query);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER close);
}
