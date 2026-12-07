using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using PocketPC.Core.Remote.Display;

namespace PocketPC.Companion;

/// <summary>
/// Monitors through Windows' documented APIs:
/// <list type="bullet">
/// <item>Display configuration (<c>QueryDisplayConfig</c>) for each monitor's name, cable and a stable device path.</item>
/// <item>The monitor configuration API (<c>dxva2</c>) for DDC/CI: capabilities, brightness (VCP 10), contrast (12), power (D6).</item>
/// </list>
/// This is the same method PowerToys, Twinkle Tray and Monitorian use. DDC/CI calls are serialised:
/// monitors answer slowly and don't like overlapping requests.
/// </summary>
internal sealed class WindowsDisplayBackend : IDisplayBackend, IDisposable
{
    private readonly object _lock = new();
    private readonly ILogger _logger;
    private readonly Dictionary<string, string> _lastErrors = new(StringComparer.Ordinal);
    private Dictionary<string, IntPtr> _handles = new(StringComparer.Ordinal);

    public WindowsDisplayBackend(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public event EventHandler? DisplaysChanged;

    public IReadOnlyList<MonitorScan> Scan()
    {
        lock (_lock)
        {
            var targets = DisplayTargets();
            var scans = new List<MonitorScan>();
            var handles = new Dictionary<string, IntPtr>(StringComparer.Ordinal);

            foreach (var (hMonitor, info) in DesktopMonitors())
            {
                var device = info.szDevice;
                var onThisSource = targets.Where(t => string.Equals(t.GdiDeviceName, device, StringComparison.OrdinalIgnoreCase)).ToList();
                var (physical, error) = PhysicalMonitors(hMonitor);
                var count = Math.Max(1, Math.Max(physical.Length, onThisSource.Count));

                for (var i = 0; i < count; i++)
                {
                    var target = i < onThisSource.Count ? onThisSource[i] : null;
                    var handle = i < physical.Length ? physical[i].hPhysicalMonitor : IntPtr.Zero;
                    var id = MonitorId(target?.DevicePath, device, i);
                    var scan = new MonitorScan
                    {
                        Id = id,
                        Name = string.IsNullOrWhiteSpace(target?.FriendlyName) ? $"Monitor {scans.Count + 1}" : target!.FriendlyName,
                        Primary = (info.dwFlags & MonitorinfofPrimary) != 0,
                        Left = info.rcMonitor.Left,
                        Top = info.rcMonitor.Top,
                        Width = info.rcMonitor.Right - info.rcMonitor.Left,
                        Height = info.rcMonitor.Bottom - info.rcMonitor.Top,
                        Connection = target is null ? null : ConnectionName(target.OutputTechnology),
                        GdiDevice = device, // \\.\DISPLAYn: privacy mode's gamma dimming works on it
                    };

                    if (target is not null && IsBuiltIn(target.OutputTechnology))
                    {
                        scan = scan with { NoDdcReason = "built_in" };
                    }
                    else if (target is not null && IsVirtual(target.OutputTechnology))
                    {
                        scan = scan with { NoDdcReason = "virtual" };
                    }
                    else if (handle == IntPtr.Zero)
                    {
                        scan = scan with { NoDdcReason = error == 0 ? "no_handle" : $"no_handle (Windows error 0x{error:X8})" };
                    }
                    else
                    {
                        scan = ReadDdc(handle, scan);
                    }

                    if (handle != IntPtr.Zero)
                    {
                        // Kept even without a DDC/CI answer: a monitor in standby often doesn't answer reads but
                        // still accepts "turn on", which privacy mode needs to restore it.
                        if (!handles.ContainsKey(id))
                        {
                            handles[id] = handle;
                        }
                        else
                        {
                            DestroyPhysicalMonitor(handle);
                        }
                    }

                    scans.Add(scan);
                }
            }

            foreach (var old in _handles.Values)
            {
                DestroyPhysicalMonitor(old);
            }

            _handles = handles;
            _lastErrors.Clear();
            return scans;
        }
    }

    /// <summary>Native struct sizes, checked by CI against the Windows SDK (72, 64, 84, 420 bytes).</summary>
    public static IReadOnlyDictionary<string, int> StructSizes() => new Dictionary<string, int>
    {
        ["DISPLAYCONFIG_PATH_INFO"] = Marshal.SizeOf<DISPLAYCONFIG_PATH_INFO>(),
        ["DISPLAYCONFIG_MODE_INFO"] = Marshal.SizeOf<DISPLAYCONFIG_MODE_INFO>(),
        ["DISPLAYCONFIG_SOURCE_DEVICE_NAME"] = Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
        ["DISPLAYCONFIG_TARGET_DEVICE_NAME"] = Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
        ["PHYSICAL_MONITOR"] = Marshal.SizeOf<PHYSICAL_MONITOR>(),
    };

    public bool SetVcp(string monitorId, byte code, uint value)
    {
        int error;
        lock (_lock)
        {
            if (!_handles.TryGetValue(monitorId, out var handle))
            {
                _lastErrors[monitorId] = "Windows gave no DDC/CI handle for this monitor at the last scan";
                return false;
            }

            if (SetVCPFeature(handle, code, value))
            {
                _lastErrors.Remove(monitorId);
                return true;
            }

            error = Marshal.GetLastWin32Error();
            _lastErrors[monitorId] = DescribeError(error);
        }

        _logger.LogDebug("SetVCPFeature {Code:X2} = {Value} failed: {Error}", code, value, DescribeError(error));
        if (StaleHandle(error))
        {
            DisplaysChanged?.Invoke(this, EventArgs.Empty); // the handle went stale: find the monitor again
        }

        return false;
    }

    public VcpReading? GetVcp(string monitorId, byte code)
    {
        lock (_lock)
        {
            if (!_handles.TryGetValue(monitorId, out var handle))
            {
                return null;
            }

            var reading = Vcp(handle, code, out var error);
            if (reading is null && error != 0)
            {
                _lastErrors[monitorId] = DescribeError(error);
            }

            return reading;
        }
    }

    public string? LastError(string monitorId)
    {
        lock (_lock)
        {
            return _lastErrors.GetValueOrDefault(monitorId);
        }
    }

    /// <summary>
    /// Windows' DDC/CI error codes (winerror.h, ERROR_GRAPHICS_*) in words. The code itself is always included, so it
    /// can be looked up.
    /// </summary>
    public static string DescribeError(int error)
    {
        var code = unchecked((uint)error);
        var meaning = code switch
        {
            0 => "no reason given",
            0xC0262580 => "the graphics driver doesn't offer DDC/CI on this output",
            0xC0262581 => "no DDC/CI device answered on this cable",
            0xC0262582 => "the graphics driver couldn't send it to the monitor",
            0xC0262583 => "the graphics driver couldn't read the monitor's answer",
            0xC0262584 => "the monitor says it doesn't support that setting",
            0xC0262585 => "the monitor's answer was invalid",
            0xC0262586 => "the monitor answered with an invalid timing status",
            0xC0262588 => "internal error in Windows' monitor configuration",
            0xC0262589 or 0xC026258A or 0xC026258B => "the monitor's answer was garbled",
            0xC026258C => "the monitor handle is no longer valid",
            0xC026258D => "the monitor is no longer connected",
            0x1F => "a device attached to the system is not functioning",
            _ => null,
        };
        return string.Create(CultureInfo.InvariantCulture, $"Windows error 0x{code:X8}") + (meaning is null ? "" : ": " + meaning);
    }

    private static bool StaleHandle(int error) => unchecked((uint)error) is 0xC026258C or 0xC026258D or 0x6; // 6: invalid handle

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        lock (_lock)
        {
            foreach (var handle in _handles.Values)
            {
                DestroyPhysicalMonitor(handle);
            }

            _handles.Clear();
        }
    }

    /// <summary>"m" + 10 hex digits of the device path's hash: stable, and doesn't reveal serial numbers.</summary>
    private static string MonitorId(string? devicePath, string gdiDevice, int index)
    {
        var key = string.IsNullOrEmpty(devicePath) ? $"{gdiDevice}#{index}" : devicePath.ToLowerInvariant();
        return "m" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..10];
    }

    private MonitorScan ReadDdc(IntPtr handle, MonitorScan scan)
    {
        var caps = MccsCapabilities.Parse(Capabilities(handle));
        var brightness = Vcp(handle, MccsCapabilities.Brightness);
        var contrast = Vcp(handle, MccsCapabilities.Contrast);
        var power = Vcp(handle, MccsCapabilities.PowerMode);

        // Some monitors send no (or a broken) capabilities string but still answer VCP requests.
        var answered = brightness is not null || contrast is not null || power is not null;
        if (!caps.HasVcpList && !answered)
        {
            return scan with { NoDdcReason = "no_reply" };
        }

        uint? powerOff = caps.HasVcpList ? caps.PowerOffValue() : power is not null ? MccsCapabilities.PowerStandby : null;
        var name = scan.Name.StartsWith("Monitor ", StringComparison.Ordinal) && caps.Model is { Length: > 0 } model ? model : scan.Name;
        _logger.LogDebug("DDC/CI {Name}: caps {HasCaps}, brightness {B}, contrast {C}, power {P}", name, caps.HasVcpList, brightness, contrast, power);
        return scan with
        {
            Name = name,
            Ddc = true,
            Brightness = brightness is { Maximum: > 0 } ? brightness : null,
            Contrast = contrast is { Maximum: > 0 } ? contrast : null,
            PowerOffValue = powerOff,
            PoweredOn = power is { } p ? p.Current == MccsCapabilities.PowerOn : null,
        };
    }

    private static string? Capabilities(IntPtr handle)
    {
        if (!GetCapabilitiesStringLength(handle, out var length) || length == 0 || length > 65536)
        {
            return null;
        }

        var buffer = new byte[length];
        if (!CapabilitiesRequestAndCapabilitiesReply(handle, buffer, length))
        {
            return null;
        }

        return Encoding.ASCII.GetString(buffer).TrimEnd('\0');
    }

    /// <summary>Monitors drop DDC/CI replies now and then; try a few times.</summary>
    private static VcpReading? Vcp(IntPtr handle, byte code) => Vcp(handle, code, out _);

    private static VcpReading? Vcp(IntPtr handle, byte code, out int error)
    {
        error = 0;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (GetVCPFeatureAndVCPFeatureReply(handle, code, IntPtr.Zero, out var current, out var maximum))
            {
                return new VcpReading(current, maximum);
            }

            error = Marshal.GetLastWin32Error();
            Thread.Sleep(40);
        }

        return null;
    }

    private static (PHYSICAL_MONITOR[] Monitors, int Error) PhysicalMonitors(IntPtr hMonitor)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count))
        {
            return ([], Marshal.GetLastWin32Error());
        }

        if (count is 0 or > 16)
        {
            return ([], 0);
        }

        var monitors = new PHYSICAL_MONITOR[count];
        return GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors) ? (monitors, 0) : ([], Marshal.GetLastWin32Error());
    }

    private static List<(IntPtr Handle, MONITORINFOEX Info)> DesktopMonitors()
    {
        var handles = new List<IntPtr>();
        MonitorEnumProc proc = (IntPtr h, IntPtr hdc, ref RECT rect, IntPtr data) =>
        {
            handles.Add(h);
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
        GC.KeepAlive(proc);

        var result = new List<(IntPtr, MONITORINFOEX)>();
        foreach (var h in handles)
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(h, ref info))
            {
                result.Add((h, info));
            }
        }

        return result;
    }

    private sealed record DisplayTarget(string GdiDeviceName, string FriendlyName, string DevicePath, uint OutputTechnology);

    /// <summary>Active source → monitor paths, with each monitor's EDID name and device path.</summary>
    private List<DisplayTarget> DisplayTargets()
    {
        var result = new List<DisplayTarget>();
        try
        {
            DISPLAYCONFIG_PATH_INFO[] paths;
            DISPLAYCONFIG_MODE_INFO[] modes;
            int status;
            var attempts = 0;
            do
            {
                status = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount);
                if (status != 0)
                {
                    return result;
                }

                paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                status = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                if (status == 0)
                {
                    Array.Resize(ref paths, (int)pathCount);
                }
            }
            while (status == ErrorInsufficientBuffer && ++attempts < 5);

            if (status != 0)
            {
                return result;
            }

            foreach (var path in paths)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = DisplayconfigDeviceInfoGetSourceName;
                source.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                source.header.adapterId = path.sourceInfo.adapterId;
                source.header.id = path.sourceInfo.id;

                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                target.header.type = DisplayconfigDeviceInfoGetTargetName;
                target.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                target.header.adapterId = path.targetInfo.adapterId;
                target.header.id = path.targetInfo.id;

                if (DisplayConfigGetDeviceInfo(ref source) == 0 && DisplayConfigGetDeviceInfo(ref target) == 0)
                {
                    result.Add(new DisplayTarget(
                        source.viewGdiDeviceName ?? "",
                        target.monitorFriendlyDeviceName ?? "",
                        target.monitorDevicePath ?? "",
                        target.outputTechnology));
                }
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            _logger.LogWarning(e, "Display configuration API unavailable");
        }

        return result;
    }

    private static string? ConnectionName(uint technology) => technology switch
    {
        0 => "VGA",
        4 => "DVI",
        5 => "HDMI",
        10 or 18 => "DisplayPort",
        12 => "UDI",
        15 => "Miracast",
        6 or 11 or 13 or 0x80000000 => "built-in",
        16 or 17 => "virtual",
        _ => null,
    };

    private static bool IsBuiltIn(uint technology) => technology is 6 or 11 or 13 or 0x80000000;

    private static bool IsVirtual(uint technology) => technology is 15 or 16 or 17;

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => DisplaysChanged?.Invoke(this, EventArgs.Empty);

    // ---- Win32 ----

    private const uint MonitorinfofPrimary = 1;
    private const uint QdcOnlyActivePaths = 0x2;
    private const int ErrorInsufficientBuffer = 122;
    private const uint DisplayconfigDeviceInfoGetSourceName = 1;
    private const uint DisplayconfigDeviceInfoGetTargetName = 2;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    /// <summary>Only needed as a buffer for QueryDisplayConfig; its union isn't read.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        [FieldOffset(0)]
        public uint infoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetCapabilitiesStringLength(IntPtr hMonitor, out uint length);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr hMonitor, byte[] buffer, uint length);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, IntPtr codeType, out uint current, out uint maximum);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);
}
