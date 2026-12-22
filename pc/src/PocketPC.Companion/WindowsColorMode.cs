using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Display;

namespace PocketPC.Companion;

/// <summary>
/// Windows HDR and "SDR content brightness" per display, through the display configuration API
/// (<c>DisplayConfigGetDeviceInfo</c> / <c>DisplayConfigSetDeviceInfo</c>): the same calls Windows Settings → Display → HDR
/// makes.
/// <list type="bullet">
/// <item>Reading: the Windows 11 24H2+ colour info (HDR, wide colour and SDR told apart), else the older advanced colour info.</item>
/// <item>HDR on/off: Windows 11 24H2+ "set HDR state", else "set advanced colour state" (the older name for the same switch).</item>
/// <item>SDR content brightness: read with the documented call; set with the call Settings' slider uses (not documented,
/// type 0xFFFFFFEE, used the same way by several open-source tools). Every change is read back by the caller.</item>
/// </list>
/// A display is found by its GDI name (<c>\\.\DISPLAY1</c>) through its active path.
/// </summary>
internal sealed class WindowsColorMode : IColorModeControl
{
    /// <summary>Windows' SDR content brightness slider: 80 nits (0) to 480 nits (100).</summary>
    public const int MinSdrWhiteNits = 80;
    public const int MaxSdrWhiteNits = 480;

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private bool _newApiMissing;

    public WindowsColorMode(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;

    /// <summary>Native struct sizes, checked by CI against the Windows SDK (32, 36, 24, 24, 24, 28 bytes).</summary>
    public static IReadOnlyDictionary<string, int> StructSizes() => new Dictionary<string, int>
    {
        ["DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO"] = Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(),
        ["DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2"] = Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(),
        ["DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE"] = Marshal.SizeOf<DISPLAYCONFIG_SET_STATE>(),
        ["DISPLAYCONFIG_SET_HDR_STATE"] = Marshal.SizeOf<DISPLAYCONFIG_SET_STATE>(),
        ["DISPLAYCONFIG_SDR_WHITE_LEVEL"] = Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>(),
        ["DISPLAYCONFIG_SET_SDR_WHITE_LEVEL"] = Marshal.SizeOf<DISPLAYCONFIG_SET_SDR_WHITE_LEVEL>(),
    };

    public DisplayColorMode? Read(string gdiDevice)
    {
        lock (_lock)
        {
            if (FindTarget(gdiDevice) is not { } target)
            {
                return null;
            }

            int? sdrWhite = null;
            var white = new DISPLAYCONFIG_SDR_WHITE_LEVEL();
            white.header = Header(DisplayconfigDeviceInfoGetSdrWhiteLevel, Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>(), target);
            if (DisplayConfigGetDeviceInfo(ref white) == 0 && white.SDRWhiteLevel > 0)
            {
                // 1000 = 80 nits.
                sdrWhite = (int)Math.Round(white.SDRWhiteLevel * 80.0 / 1000);
            }

            if (!_newApiMissing)
            {
                var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2();
                info2.header = Header(DisplayconfigDeviceInfoGetAdvancedColorInfo2, Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(), target);
                if (DisplayConfigGetDeviceInfo(ref info2) == 0)
                {
                    // Bits: advancedColorSupported, advancedColorActive, reserved, limitedByPolicy, highDynamicRangeSupported,
                    // highDynamicRangeUserEnabled, wideColorSupported, wideColorUserEnabled.
                    return new DisplayColorMode
                    {
                        HdrSupported = (info2.value & (1u << 4)) != 0,
                        HdrOn = info2.activeColorMode == 2,
                        WideColorOn = info2.activeColorMode == 1,
                        SdrWhiteNits = sdrWhite,
                        BitsPerChannel = info2.bitsPerColorChannel is > 0 and < 64 ? (int)info2.bitsPerColorChannel : null,
                    };
                }

                _newApiMissing = true; // before Windows 11 24H2: the older call from now on
                _logger.LogDebug("Windows 11 24H2 colour info not available; using the older advanced colour info");
            }

            var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
            info.header = Header(DisplayconfigDeviceInfoGetAdvancedColorInfo, Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(), target);
            if (DisplayConfigGetDeviceInfo(ref info) != 0)
            {
                return null;
            }

            // Bits: advancedColorSupported, advancedColorEnabled, wideColorEnforced, advancedColorForceDisabled.
            var supported = (info.value & 1u) != 0;
            var enabled = (info.value & 2u) != 0;
            var wideEnforced = (info.value & 4u) != 0;
            return new DisplayColorMode
            {
                HdrSupported = supported && !wideEnforced,
                HdrOn = enabled && !wideEnforced,
                WideColorOn = enabled && wideEnforced,
                SdrWhiteNits = sdrWhite,
                BitsPerChannel = info.bitsPerColorChannel is > 0 and < 64 ? (int)info.bitsPerColorChannel : null,
            };
        }
    }

    public bool SetHdr(string gdiDevice, bool on)
    {
        lock (_lock)
        {
            if (FindTarget(gdiDevice) is not { } target)
            {
                return false;
            }

            var state = new DISPLAYCONFIG_SET_STATE { value = on ? 1u : 0u };
            if (!_newApiMissing)
            {
                state.header = Header(DisplayconfigDeviceInfoSetHdrState, Marshal.SizeOf<DISPLAYCONFIG_SET_STATE>(), target);
                var status = DisplayConfigSetDeviceInfo(ref state);
                if (status == 0)
                {
                    return true;
                }

                _logger.LogDebug("Set HDR state answered {Status}; trying the older advanced colour switch", status);
            }

            state.header = Header(DisplayconfigDeviceInfoSetAdvancedColorState, Marshal.SizeOf<DISPLAYCONFIG_SET_STATE>(), target);
            var older = DisplayConfigSetDeviceInfo(ref state);
            if (older != 0)
            {
                _logger.LogInformation("Windows refused to switch HDR {State} on {Display} (error {Status})", on ? "on" : "off", gdiDevice, older);
            }

            return older == 0;
        }
    }

    public bool SetSdrWhiteNits(string gdiDevice, int nits)
    {
        lock (_lock)
        {
            if (FindTarget(gdiDevice) is not { } target)
            {
                return false;
            }

            var level = new DISPLAYCONFIG_SET_SDR_WHITE_LEVEL
            {
                header = Header(DisplayconfigDeviceInfoSetSdrWhiteLevel, Marshal.SizeOf<DISPLAYCONFIG_SET_SDR_WHITE_LEVEL>(), target),
                SDRWhiteLevel = (uint)Math.Round(Math.Clamp(nits, MinSdrWhiteNits, MaxSdrWhiteNits) * 1000.0 / 80),
                finalValue = 1,
            };
            var status = DisplayConfigSetDeviceInfo(ref level);
            if (status != 0)
            {
                _logger.LogInformation("Windows refused the SDR content brightness {Nits} nits on {Display} (error {Status})", nits, gdiDevice, status);
            }

            return status == 0;
        }
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header(uint type, int size, (LUID Adapter, uint Id) target) => new()
    {
        type = type,
        size = (uint)size,
        adapterId = target.Adapter,
        id = target.Id,
    };

    /// <summary>The monitor (target) shown on a GDI display, through the active display paths.</summary>
    private (LUID Adapter, uint Id)? FindTarget(string gdiDevice)
    {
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
                    return null;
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
                return null;
            }

            foreach (var path in paths)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = DisplayconfigDeviceInfoGetSourceName;
                source.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                source.header.adapterId = path.sourceInfo.adapterId;
                source.header.id = path.sourceInfo.id;
                if (DisplayConfigGetDeviceInfo(ref source) == 0 && string.Equals(source.viewGdiDeviceName, gdiDevice, StringComparison.OrdinalIgnoreCase))
                {
                    return (path.targetInfo.adapterId, path.targetInfo.id);
                }
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            _logger.LogWarning(e, "Display configuration API unavailable");
        }

        return null;
    }

    // ---- Win32 ----

    private const uint QdcOnlyActivePaths = 0x2;
    private const int ErrorInsufficientBuffer = 122;
    private const uint DisplayconfigDeviceInfoGetSourceName = 1;
    private const uint DisplayconfigDeviceInfoGetAdvancedColorInfo = 9;
    private const uint DisplayconfigDeviceInfoSetAdvancedColorState = 10;
    private const uint DisplayconfigDeviceInfoGetSdrWhiteLevel = 11;
    private const uint DisplayconfigDeviceInfoGetAdvancedColorInfo2 = 15;
    private const uint DisplayconfigDeviceInfoSetHdrState = 16;
    private const uint DisplayconfigDeviceInfoSetSdrWhiteLevel = 0xFFFFFFEE;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public uint colorEncoding;
        public uint bitsPerColorChannel;

        /// <summary>0 SDR, 1 wide colour (WCG), 2 HDR.</summary>
        public uint activeColorMode;
    }

    /// <summary>DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE and DISPLAYCONFIG_SET_HDR_STATE: the header and one bit.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel;
        public byte finalValue;
    }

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
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_STATE setPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_SDR_WHITE_LEVEL setPacket);
}
