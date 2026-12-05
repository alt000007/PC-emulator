using System.Runtime.InteropServices;
using System.Text;

namespace PocketPC.Companion;

/// <summary>One reading from a graphics driver's own interface. Null values: that driver didn't report them.</summary>
internal sealed record GpuReading(double? LoadPercent, long? MemoryUsedMb, long? MemoryTotalMb);

/// <summary>
/// A graphics vendor's own monitoring interface, shipped with its driver: NVIDIA's NVML (<c>nvml.dll</c>) or AMD's ADL
/// (<c>atiadlxx.dll</c>). These keep working when Windows' GPU performance counters are broken, and they read the
/// whole GPU rather than adding up programs. Nothing is installed: when the driver doesn't have it, it isn't used.
/// </summary>
internal interface IGpuVendorReader : IDisposable
{
    /// <summary>"NVIDIA NVML" or "AMD ADL".</summary>
    string Source { get; }

    /// <summary>The GPU's name as its driver gives it.</summary>
    string? Name { get; }

    /// <summary>Why it can't be read (for the phone's note), or null when it can.</summary>
    string? Problem { get; }

    GpuReading? Read();
}

/// <summary>
/// AMD Display Library (<c>atiadlxx.dll</c>, installed with every Radeon driver). Load from OverdriveN (Polaris/Vega,
/// e.g. RX 580) or Overdrive 5/6 (older cards); memory in use from <c>ADL2_Adapter_VRAMUsage_Get</c>; size from
/// <c>ADL2_Adapter_MemoryInfo2_Get</c>. Layouts from AMD's ADL SDK headers (adl_structures.h).
/// Not covered: Overdrive 8 cards (RX 5000 and newer) report load only through a newer call PocketPC doesn't use
/// yet; for them load comes from Windows' counters (or is shown as unavailable with the reason).
/// </summary>
internal sealed class AdlReader : IGpuVendorReader
{
    private const int AmdVendorId = 1002;
    private const int AdapterInfoSize = 1572;

    private readonly IntPtr _library;
    private readonly IntPtr _context;
    private readonly Api _api;
    private readonly int _adapter;
    private readonly int _overdrive;
    private readonly long? _totalMb;

    // ADL keeps this callback for the context's lifetime: static, so the GC never collects it.
    private static readonly Alloc AllocCallback = size => Marshal.AllocHGlobal(size);

    private bool _disposed;

    private AdlReader(IntPtr library, Api api, IntPtr context, int adapter, int overdrive, string? name, long? totalMb, string? problem)
    {
        _library = library;
        _api = api;
        _context = context;
        _adapter = adapter;
        _overdrive = overdrive;
        Name = name;
        _totalMb = totalMb;
        Problem = problem;
    }

    private delegate IntPtr Alloc(int size);

    private delegate int CreateFn(Alloc callback, int connectedOnly, out IntPtr context);

    private delegate int ContextFn(IntPtr context);

    private delegate int CountFn(IntPtr context, out int count);

    private delegate int InfoFn(IntPtr context, IntPtr info, int size);

    private delegate int ActiveFn(IntPtr context, int adapter, out int active);

    private delegate int CapsFn(IntPtr context, int adapter, out int supported, out int enabled, out int version);

    private delegate int IntsFn(IntPtr context, int adapter, [Out] int[] data);

    private delegate int LongsFn(IntPtr context, int adapter, [Out] long[] data);

    private delegate int OneIntFn(IntPtr context, int adapter, out int value);

    public string Source => "AMD ADL";

    public string? Name { get; }

    public string? Problem { get; }

    /// <summary>The first active AMD GPU, or null when there's no Radeon driver.</summary>
    public static AdlReader? Open()
    {
        if (!NativeLibrary.TryLoad("atiadlxx.dll", out var library))
        {
            return null;
        }

        Api api;
        try
        {
            api = new Api(library);
        }
        catch (EntryPointNotFoundException)
        {
            NativeLibrary.Free(library);
            return null;
        }

        if (api.Create(AllocCallback, 1, out var context) != 0)
        {
            NativeLibrary.Free(library);
            return null;
        }

        try
        {
            if (api.Count(context, out var count) != 0 || count <= 0)
            {
                api.Destroy(context);
                NativeLibrary.Free(library);
                return null;
            }

            var buffer = Marshal.AllocHGlobal(AdapterInfoSize * count);
            try
            {
                if (api.Info(context, buffer, AdapterInfoSize * count) != 0)
                {
                    api.Destroy(context);
                    NativeLibrary.Free(library);
                    return null;
                }

                for (var i = 0; i < count; i++)
                {
                    var info = buffer + (i * AdapterInfoSize);
                    var index = Marshal.ReadInt32(info, 4);
                    var vendor = Marshal.ReadInt32(info, 276);
                    var name = Marshal.PtrToStringAnsi(info + 280)?.Trim();
                    if (vendor != AmdVendorId || api.Active(context, index, out var active) != 0 || active == 0)
                    {
                        continue;
                    }

                    var version = api.Caps(context, index, out var supported, out _, out var v) == 0 && supported != 0 ? v : 0;
                    long? total = null;
                    if (api.MemoryInfo2 is { } memoryInfo)
                    {
                        var memory = new long[66];
                        if (memoryInfo(context, index, memory) == 0 && memory[0] > 0)
                        {
                            total = memory[0] / (1024 * 1024);
                        }
                    }

                    var problem = version is 5 or 6 or 7 ? null : $"This card's AMD interface (Overdrive {version}) doesn't report load to PocketPC.";
                    return new AdlReader(library, api, context, index, version, name, total, problem);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception e) when (e is AccessViolationException or SEHException)
        {
            // never seen; don't take PocketPC down for a driver quirk
        }

        api.Destroy(context);
        NativeLibrary.Free(library);
        return null;
    }

    public GpuReading? Read()
    {
        if (_disposed)
        {
            return null;
        }

        double? load = null;
        if (_overdrive == 7 && _api.OverdriveNStatus is { } status)
        {
            var values = new int[18];
            if (status(_context, _adapter, values) == 0 && values[6] is >= 0 and <= 100)
            {
                load = values[6]; // iGPUActivityPercent
            }
        }
        else if (_overdrive is 5 or 6 && _api.Overdrive5Activity is { } activity)
        {
            var values = new int[10];
            values[0] = 40; // iSize
            if (activity(_context, _adapter, values) == 0 && values[4] is >= 0 and <= 100)
            {
                load = values[4]; // iActivityPercent
            }
        }

        long? used = null;
        if (_api.VramUsage is { } vram && vram(_context, _adapter, out var mb) == 0 && mb >= 0)
        {
            used = mb;
        }

        return load is null && used is null ? null : new GpuReading(load, used, _totalMb);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _api.Destroy(_context);
        NativeLibrary.Free(_library);
    }

    private sealed class Api
    {
        public Api(IntPtr library)
        {
            Create = Export<CreateFn>(library, "ADL2_Main_Control_Create")!;
            Destroy = Export<ContextFn>(library, "ADL2_Main_Control_Destroy")!;
            Count = Export<CountFn>(library, "ADL2_Adapter_NumberOfAdapters_Get")!;
            Info = Export<InfoFn>(library, "ADL2_Adapter_AdapterInfo_Get")!;
            Active = Export<ActiveFn>(library, "ADL2_Adapter_Active_Get")!;
            Caps = Export<CapsFn>(library, "ADL2_Overdrive_Caps")!;
            if (Create is null || Destroy is null || Count is null || Info is null || Active is null || Caps is null)
            {
                throw new EntryPointNotFoundException("ADL2 basics missing");
            }

            OverdriveNStatus = Export<IntsFn>(library, "ADL2_OverdriveN_PerformanceStatus_Get");
            Overdrive5Activity = Export<IntsFn>(library, "ADL2_Overdrive5_CurrentActivity_Get");
            VramUsage = Export<OneIntFn>(library, "ADL2_Adapter_VRAMUsage_Get");
            MemoryInfo2 = Export<LongsFn>(library, "ADL2_Adapter_MemoryInfo2_Get");
        }

        public CreateFn Create { get; }

        public ContextFn Destroy { get; }

        public CountFn Count { get; }

        public InfoFn Info { get; }

        public ActiveFn Active { get; }

        public CapsFn Caps { get; }

        public IntsFn? OverdriveNStatus { get; }

        public IntsFn? Overdrive5Activity { get; }

        public OneIntFn? VramUsage { get; }

        public LongsFn? MemoryInfo2 { get; }

        private static T? Export<T>(IntPtr library, string name)
            where T : Delegate =>
            NativeLibrary.TryGetExport(library, name, out var address) ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;
    }
}

/// <summary>
/// NVIDIA Management Library (<c>nvml.dll</c>, installed with the GeForce driver in System32 or
/// <c>Program Files\NVIDIA Corporation\NVSMI</c>): GPU load (<c>nvmlDeviceGetUtilizationRates</c>) and memory
/// (<c>nvmlDeviceGetMemoryInfo</c>) of the first GPU. Written from NVIDIA's documented API; this PC has no NVIDIA card,
/// so it couldn't be tried here.
/// </summary>
internal sealed class NvmlReader : IGpuVendorReader
{
    private readonly IntPtr _library;
    private readonly IntPtr _device;
    private readonly UtilizationFn _utilization;
    private readonly MemoryFn _memory;
    private readonly NoArgsFn _shutdown;
    private bool _disposed;

    private NvmlReader(IntPtr library, IntPtr device, UtilizationFn utilization, MemoryFn memory, NoArgsFn shutdown, string? name)
    {
        _library = library;
        _device = device;
        _utilization = utilization;
        _memory = memory;
        _shutdown = shutdown;
        Name = name;
    }

    private delegate int NoArgsFn();

    private delegate int CountFn(out uint count);

    private delegate int HandleFn(uint index, out IntPtr device);

    private delegate int UtilizationFn(IntPtr device, out NvmlUtilization utilization);

    private delegate int MemoryFn(IntPtr device, out NvmlMemory memory);

    private delegate int NameFn(IntPtr device, [Out] byte[] name, uint length);

    public string Source => "NVIDIA NVML";

    public string? Name { get; }

    public string? Problem => null;

    public static NvmlReader? Open()
    {
        var library = IntPtr.Zero;
        var nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
        if (!NativeLibrary.TryLoad("nvml.dll", out library) && !(File.Exists(nvsmi) && NativeLibrary.TryLoad(nvsmi, out library)))
        {
            return null;
        }

        try
        {
            var init = Export<NoArgsFn>(library, "nvmlInit_v2");
            var shutdown = Export<NoArgsFn>(library, "nvmlShutdown");
            var count = Export<CountFn>(library, "nvmlDeviceGetCount_v2");
            var handle = Export<HandleFn>(library, "nvmlDeviceGetHandleByIndex_v2");
            var utilization = Export<UtilizationFn>(library, "nvmlDeviceGetUtilizationRates");
            var memory = Export<MemoryFn>(library, "nvmlDeviceGetMemoryInfo");
            var getName = Export<NameFn>(library, "nvmlDeviceGetName");
            if (init is null || shutdown is null || count is null || handle is null || utilization is null || memory is null)
            {
                NativeLibrary.Free(library);
                return null;
            }

            if (init() != 0)
            {
                NativeLibrary.Free(library);
                return null;
            }

            if (count(out var devices) != 0 || devices == 0 || handle(0, out var device) != 0)
            {
                shutdown();
                NativeLibrary.Free(library);
                return null;
            }

            string? name = null;
            if (getName is not null)
            {
                var buffer = new byte[96];
                if (getName(device, buffer, (uint)buffer.Length) == 0)
                {
                    var end = Array.IndexOf(buffer, (byte)0);
                    name = Encoding.ASCII.GetString(buffer, 0, end < 0 ? buffer.Length : end);
                }
            }

            return new NvmlReader(library, device, utilization, memory, shutdown, name);
        }
        catch (Exception e) when (e is AccessViolationException or SEHException)
        {
            NativeLibrary.Free(library);
            return null;
        }
    }

    public GpuReading? Read()
    {
        if (_disposed)
        {
            return null;
        }

        double? load = _utilization(_device, out var rates) == 0 && rates.Gpu <= 100 ? rates.Gpu : null;
        long? used = null, total = null;
        if (_memory(_device, out var memory) == 0 && memory.Total > 0)
        {
            used = (long)(memory.Used / (1024 * 1024));
            total = (long)(memory.Total / (1024 * 1024));
        }

        return load is null && used is null ? null : new GpuReading(load, used, total);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown();
        NativeLibrary.Free(_library);
    }

    private static T? Export<T>(IntPtr library, string name)
        where T : Delegate =>
        NativeLibrary.TryGetExport(library, name, out var address) ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }
}
