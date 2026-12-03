<#
.SYNOPSIS
  PocketPC Remote, hardware check (Step 0). Finds out what the Remote tab can control on this PC.

.DESCRIPTION
  Run from PowerShell (no admin needed):
      powershell -ExecutionPolicy Bypass -File .\check-remote-hardware.ps1

  It reports:
    - your monitors, and whether each one answers DDC/CI (hardware brightness/contrast/power control)
    - sound outputs, apps playing sound, and SteelSeries Sonar (channels, mode)
    - Tailscale, network type (Private/Public) and the PocketPC firewall rule
    - OBS / obs-websocket, StreamPilot, GPU/temperature tools and RGB lighting apps

  It changes NOTHING, except for two short monitor tests that it asks about first (answer N to skip):
    1. Dimming: brightness 0 (then also contrast 0) for a few seconds, then back to your values.
    2. Screen off over DDC/CI for about 10 seconds. While it's off, the script moves the mouse,
       taps Shift and takes a screenshot (like an automation tool would), then turns the screen back on.

  At the end the report is saved to your Desktop (PocketPC-hardware-check.txt) and copied to the
  clipboard, so you can paste it into the chat. It contains no serial numbers, IP addresses,
  Wi-Fi names, user names or passwords.

.PARAMETER NoTests
  Never change anything (skips the monitor tests).

.PARAMETER NoPause
  Don't wait for Enter at the end (for automation/CI).

.PARAMETER OutFile
  Where to save the report (default: Desktop\PocketPC-hardware-check.txt).

.PARAMETER SelfTest
  Only check this script's own parsing code against sample monitor data, then exit (for CI).
#>
[CmdletBinding()]
param(
    [switch]$NoTests,
    [switch]$NoPause,
    [string]$OutFile,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$ScriptVersion = '2'

if ($env:OS -ne 'Windows_NT') { throw 'This script runs on Windows only.' }

# ------------------------------------------------------------------------------------------------
# Native helpers (C# 5, so it also compiles in Windows PowerShell 5.1)
# ------------------------------------------------------------------------------------------------
$nativeSource = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace PocketPCCheck
{
    public class MonitorEntry
    {
        public IntPtr HMonitor;
        public string DeviceName;
        public string InterfaceName;
        public int Left;
        public int Top;
        public int Width;
        public int Height;
        public bool Primary;
        public int PhysicalIndex;
        public IntPtr PhysicalHandle;
        public uint DdcCount;
        public int DdcError;
    }

    public class VcpReading
    {
        public bool Ok;
        public uint Current;
        public uint Maximum;
    }

    public class CaptureStats
    {
        public bool Ok;
        public int DistinctColors;
        public double AverageLuma;
    }

    public class AudioEndpointEntry
    {
        public string Id;
        public string Name;
        public bool IsDefault;
        public bool IsDefaultCommunications;
        public int VolumePercent = -1;
        public bool Muted;
    }

    public class AudioSessionEntry
    {
        public string EndpointName;
        public uint ProcessId;
        public string ProcessName;
        public string DisplayName;
        public bool IsSystemSounds;
        public int VolumePercent = -1;
        public bool Muted;
        public bool Active;
    }

    public class HttpResult
    {
        public bool Ok;
        public int Status;
        public string Body;
        public string Error;
    }

    // ---------------------------------------------------------------- monitors, DDC/CI, capture, input
    public static class Displays
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string device, uint devNum, ref DISPLAY_DEVICE dd, uint flags);
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetCapabilitiesStringLength(IntPtr hMonitor, out uint length);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr hMonitor, byte[] buffer, uint length);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, IntPtr codeType, out uint current, out uint maximum);
        [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);

        public static void MakeDpiAware()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; // PER_MONITOR_AWARE_V2 (Windows 10 1703+)
            }
            catch (Exception) { }
            try { SetProcessDPIAware(); } catch (Exception) { }
        }

        /// <summary>All monitors Windows is showing the desktop on. With openDdc, also opens DDC/CI handles.</summary>
        public static List<MonitorEntry> GetMonitors(bool openDdc)
        {
            var handles = new List<IntPtr>();
            MonitorEnumProc proc = delegate(IntPtr h, IntPtr hdc, ref RECT r, IntPtr d) { handles.Add(h); return true; };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            GC.KeepAlive(proc);

            var result = new List<MonitorEntry>();
            foreach (var h in handles)
            {
                var info = new MONITORINFOEX();
                info.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (!GetMonitorInfoW(h, ref info)) continue;

                PHYSICAL_MONITOR[] physical = new PHYSICAL_MONITOR[0];
                uint ddcCount = 0;
                int ddcError = 0;
                if (openDdc)
                {
                    uint n;
                    try
                    {
                        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(h, out n))
                        {
                            ddcError = Marshal.GetLastWin32Error();
                        }
                        else
                        {
                            ddcCount = n;
                            if (n > 0 && n < 16)
                            {
                                physical = new PHYSICAL_MONITOR[n];
                                if (!GetPhysicalMonitorsFromHMONITOR(h, n, physical))
                                {
                                    ddcError = Marshal.GetLastWin32Error();
                                    physical = new PHYSICAL_MONITOR[0];
                                }
                            }
                        }
                    }
                    catch (Exception) { physical = new PHYSICAL_MONITOR[0]; ddcError = -1; }
                }

                int count = Math.Max(1, physical.Length);
                for (int i = 0; i < count; i++)
                {
                    var m = new MonitorEntry();
                    m.HMonitor = h;
                    m.DeviceName = info.szDevice;
                    m.Left = info.rcMonitor.Left;
                    m.Top = info.rcMonitor.Top;
                    m.Width = info.rcMonitor.Right - info.rcMonitor.Left;
                    m.Height = info.rcMonitor.Bottom - info.rcMonitor.Top;
                    m.Primary = (info.dwFlags & 1) != 0;
                    m.PhysicalIndex = i;
                    m.PhysicalHandle = i < physical.Length ? physical[i].hPhysicalMonitor : IntPtr.Zero;
                    m.DdcCount = ddcCount;
                    m.DdcError = ddcError;

                    var dd = new DISPLAY_DEVICE();
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                    // EDD_GET_DEVICE_INTERFACE_NAME (1): DeviceID becomes \\?\DISPLAY#<PnP id>#<instance>#{guid}
                    if (EnumDisplayDevicesW(info.szDevice, (uint)i, ref dd, 1)) m.InterfaceName = dd.DeviceID;
                    result.Add(m);
                }
            }
            return result;
        }

        public static void Release(List<MonitorEntry> monitors)
        {
            if (monitors == null) return;
            foreach (var m in monitors) ReleaseOne(m);
        }

        public static void ReleaseOne(MonitorEntry m)
        {
            if (m == null || m.PhysicalHandle == IntPtr.Zero) return;
            try { DestroyPhysicalMonitor(m.PhysicalHandle); } catch (Exception) { }
            m.PhysicalHandle = IntPtr.Zero;
        }

        public static string GetCapabilities(IntPtr physical)
        {
            if (physical == IntPtr.Zero) return null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    uint length;
                    if (GetCapabilitiesStringLength(physical, out length) && length > 0 && length < 65536)
                    {
                        var buffer = new byte[length];
                        if (CapabilitiesRequestAndCapabilitiesReply(physical, buffer, length))
                        {
                            int end = Array.IndexOf(buffer, (byte)0);
                            if (end < 0) end = buffer.Length;
                            return Encoding.ASCII.GetString(buffer, 0, end);
                        }
                    }
                }
                catch (Exception) { }
                Thread.Sleep(250);
            }
            return null;
        }

        public static VcpReading GetVcp(IntPtr physical, byte code)
        {
            var reading = new VcpReading();
            if (physical == IntPtr.Zero) return reading;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    uint current, maximum;
                    if (GetVCPFeatureAndVCPFeatureReply(physical, code, IntPtr.Zero, out current, out maximum))
                    {
                        reading.Ok = true;
                        reading.Current = current;
                        reading.Maximum = maximum;
                        return reading;
                    }
                }
                catch (Exception) { }
                Thread.Sleep(100);
            }
            return reading;
        }

        public static bool SetVcp(IntPtr physical, byte code, uint value)
        {
            if (physical == IntPtr.Zero) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (SetVCPFeature(physical, code, value))
                    {
                        Thread.Sleep(100); // DDC/CI wants a pause between commands
                        return true;
                    }
                }
                catch (Exception) { }
                Thread.Sleep(150);
            }
            return false;
        }

        // ---- screenshot statistics (plain GDI, works in every PowerShell version)
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize; public int biWidth; public int biHeight; public short biPlanes; public short biBitCount;
            public int biCompression; public int biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public int biClrUsed; public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER Header;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public uint[] Colors;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFO info, uint usage);

        /// <summary>Takes a small screenshot of a desktop area and says how "black" it is.</summary>
        public static CaptureStats Capture(int left, int top, int width, int height)
        {
            var stats = new CaptureStats();
            if (width <= 0 || height <= 0) return stats;
            int w = 192;
            int h = Math.Max(1, (int)((long)height * w / width));
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr memory = CreateCompatibleDC(screen);
            IntPtr bitmap = CreateCompatibleBitmap(screen, w, h);
            IntPtr old = SelectObject(memory, bitmap);
            try
            {
                SetStretchBltMode(memory, 4); // HALFTONE
                // SRCCOPY | CAPTUREBLT (include layered windows, like a normal screenshot)
                if (!StretchBlt(memory, 0, 0, w, h, screen, left, top, width, height, 0x00CC0020 | 0x40000000)) return stats;
                SelectObject(memory, old);
                var info = new BITMAPINFO();
                info.Colors = new uint[256];
                info.Header.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                info.Header.biWidth = w;
                info.Header.biHeight = -h;
                info.Header.biPlanes = 1;
                info.Header.biBitCount = 32;
                var pixels = new byte[w * h * 4];
                if (GetDIBits(memory, bitmap, 0, (uint)h, pixels, ref info, 0) == 0) return stats;
                var colors = new Dictionary<int, bool>();
                double luma = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                    colors[(r << 16) | (g << 8) | b] = true;
                    luma += 0.299 * r + 0.587 * g + 0.114 * b;
                }
                stats.Ok = true;
                stats.DistinctColors = colors.Count;
                stats.AverageLuma = luma / (w * h);
                return stats;
            }
            finally
            {
                SelectObject(memory, old);
                DeleteObject(bitmap);
                DeleteDC(memory);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ---- simulated input, like an automation tool sends
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public INPUTUNION u; }

        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);

        /// <summary>Moves the mouse 1 px and back, and taps Shift. Returns how many events Windows accepted.</summary>
        public static int SimulateInput()
        {
            var inputs = new INPUT[4];
            inputs[0].type = 0; inputs[0].u.mi.dx = 1; inputs[0].u.mi.dwFlags = 0x0001;  // MOUSEEVENTF_MOVE
            inputs[1].type = 0; inputs[1].u.mi.dx = -1; inputs[1].u.mi.dwFlags = 0x0001;
            inputs[2].type = 1; inputs[2].u.ki.wVk = 0x10;                                // VK_SHIFT down
            inputs[3].type = 1; inputs[3].u.ki.wVk = 0x10; inputs[3].u.ki.dwFlags = 0x0002; // KEYEVENTF_KEYUP
            return (int)SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }

    // ---------------------------------------------------------------- Core Audio (read only)
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPVARIANT { public ushort vt; public ushort r1; public ushort r2; public ushort r3; public IntPtr p; public IntPtr p2; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, IntPtr context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, IntPtr context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint processId);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, IntPtr context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    public static class Audio
    {
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT value);

        private const int ERender = 0;
        private const int DeviceStateActive = 1;
        private const int ClsctxAll = 23;

        /// <summary>Active sound outputs. Fills <paramref name="sessions"/> with the apps using each one.</summary>
        public static List<AudioEndpointEntry> GetOutputs(List<AudioSessionEntry> sessions)
        {
            var result = new List<AudioEndpointEntry>();
            var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
            string defaultId = DefaultId(enumerator, 1);         // eMultimedia
            string communicationsId = DefaultId(enumerator, 2);  // eCommunications

            IMMDeviceCollection collection;
            if (enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out collection) != 0 || collection == null) return result;
            uint count;
            collection.GetCount(out count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device;
                if (collection.Item(i, out device) != 0 || device == null) continue;
                var entry = new AudioEndpointEntry();
                string id;
                device.GetId(out id);
                entry.Id = id;
                entry.Name = FriendlyName(device);
                entry.IsDefault = id != null && id == defaultId;
                entry.IsDefaultCommunications = id != null && id == communicationsId;

                object instance;
                Guid volumeIid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref volumeIid, ClsctxAll, IntPtr.Zero, out instance) == 0 && instance != null)
                {
                    var volume = (IAudioEndpointVolume)instance;
                    float level;
                    bool muted;
                    if (volume.GetMasterVolumeLevelScalar(out level) == 0) entry.VolumePercent = (int)Math.Round(level * 100);
                    if (volume.GetMute(out muted) == 0) entry.Muted = muted;
                }

                if (sessions != null) AddSessions(device, entry.Name, sessions);
                result.Add(entry);
            }
            return result;
        }

        private static string DefaultId(IMMDeviceEnumerator enumerator, int role)
        {
            IMMDevice device;
            if (enumerator.GetDefaultAudioEndpoint(ERender, role, out device) != 0 || device == null) return null;
            string id;
            return device.GetId(out id) == 0 ? id : null;
        }

        private static string FriendlyName(IMMDevice device)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(0, out store) != 0 || store == null) return "(unknown)";
            var key = new PROPERTYKEY();
            key.fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"); // PKEY_Device_FriendlyName
            key.pid = 14;
            PROPVARIANT value;
            if (store.GetValue(ref key, out value) != 0) return "(unknown)";
            try
            {
                return value.vt == 31 ? Marshal.PtrToStringUni(value.p) : "(unknown)"; // VT_LPWSTR
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }

        private static void AddSessions(IMMDevice device, string endpointName, List<AudioSessionEntry> sessions)
        {
            object instance;
            Guid managerIid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref managerIid, ClsctxAll, IntPtr.Zero, out instance) != 0 || instance == null) return;
            var manager = (IAudioSessionManager2)instance;
            IAudioSessionEnumerator enumerator;
            if (manager.GetSessionEnumerator(out enumerator) != 0 || enumerator == null) return;
            int count;
            enumerator.GetCount(out count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl2 control;
                if (enumerator.GetSession(i, out control) != 0 || control == null) continue;
                var entry = new AudioSessionEntry();
                entry.EndpointName = endpointName;
                int state;
                if (control.GetState(out state) == 0) entry.Active = state == 1; // AudioSessionStateActive
                string name;
                if (control.GetDisplayName(out name) == 0) entry.DisplayName = name;
                uint pid;
                if (control.GetProcessId(out pid) == 0) entry.ProcessId = pid;
                entry.IsSystemSounds = control.IsSystemSoundsSession() == 0;
                try
                {
                    if (entry.ProcessId != 0) entry.ProcessName = System.Diagnostics.Process.GetProcessById((int)entry.ProcessId).ProcessName;
                }
                catch (Exception) { }

                var simple = control as ISimpleAudioVolume;
                if (simple != null)
                {
                    float level;
                    bool muted;
                    if (simple.GetMasterVolume(out level) == 0) entry.VolumePercent = (int)Math.Round(level * 100);
                    if (simple.GetMute(out muted) == 0) entry.Muted = muted;
                }
                sessions.Add(entry);
            }
        }
    }

    // ---------------------------------------------------------------- local HTTP (SteelSeries GG / Sonar)
    public static class LocalHttp
    {
        /// <summary>GET on this PC only. GG uses a self-signed certificate, which is accepted for loopback addresses only.</summary>
        public static HttpResult Get(string url, int timeoutMs)
        {
            var result = new HttpResult();
            try
            {
                var uri = new Uri(url);
                if (!uri.IsLoopback)
                {
                    result.Error = "not a local address";
                    return result;
                }
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = "GET";
                request.Timeout = timeoutMs;
                request.ReadWriteTimeout = timeoutMs;
                request.Proxy = null;
                request.KeepAlive = false; // Sonar's server hangs on a reused connection
                request.ServerCertificateValidationCallback =
                    delegate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors) { return uri.IsLoopback; };
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    result.Status = (int)response.StatusCode;
                    result.Body = reader.ReadToEnd();
                    result.Ok = result.Status >= 200 && result.Status < 300;
                }
            }
            catch (WebException e)
            {
                var response = e.Response as HttpWebResponse;
                if (response != null) result.Status = (int)response.StatusCode;
                result.Error = e.Message;
            }
            catch (Exception e)
            {
                result.Error = e.Message;
            }
            return result;
        }
    }
}
'@

if (-not ('PocketPCCheck.Displays' -as [type])) {
    # PowerShell 7 prints an "obsolete WebRequest" warning; WebRequest is kept because it also works in 5.1.
    Add-Type -TypeDefinition $nativeSource -Language CSharp -IgnoreWarnings -WarningAction SilentlyContinue
}
[PocketPCCheck.Displays]::MakeDpiAware()
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
} catch { }

# ------------------------------------------------------------------------------------------------
# Report helpers
# ------------------------------------------------------------------------------------------------
$script:Report = New-Object System.Collections.Generic.List[string]

function Add-Section([string]$title) {
    $script:Report.Add('')
    $script:Report.Add("== $title ==")
    Write-Host ''
    Write-Host "== $title ==" -ForegroundColor Cyan
}

function Add-Line([string]$text, [string]$color = 'Gray') {
    $script:Report.Add($text)
    Write-Host $text -ForegroundColor $color
}

function Ask([string]$question) {
    Write-Host ''
    return (Read-Host $question).Trim()
}

function Ask-YesNo([string]$question) {
    return (Ask "$question [y/N]") -match '^[yY]'
}

function Ask-Choice([string]$question, [string[]]$options) {
    Write-Host ''
    Write-Host $question -ForegroundColor White
    for ($i = 0; $i -lt $options.Count; $i++) { Write-Host ("  {0} = {1}" -f ($i + 1), $options[$i]) }
    while ($true) {
        $answer = (Read-Host 'Your answer (number)').Trim()
        $n = 0
        if ([int]::TryParse($answer, [ref]$n) -and $n -ge 1 -and $n -le $options.Count) { return $options[$n - 1] }
    }
}

function Invoke-Safely([string]$what, [scriptblock]$block) {
    try { & $block }
    catch { Add-Line "  ($what failed: $($_.Exception.Message))" 'Yellow' }
}

function ConvertTo-HexByte([int64]$value) { return ('{0:X2}' -f $value) }

# ------------------------------------------------------------------------------------------------
# DDC/CI capability string parsing: "vcp(02 10 12 D6(01 04 05) 60(0F 11))" -> @{ 0x10 = @(); 0xD6 = @(1,4,5) }
# Some monitors leave out the spaces ("vcp(021012D6(010405))"), so hex digits are read in pairs.
# ------------------------------------------------------------------------------------------------
function Get-VcpCodes([string]$caps) {
    $codes = @{}
    if (-not $caps) { return $codes }
    $match = [regex]::Match($caps, '(?i)(?<![a-z_])vcp\(')
    if (-not $match.Success) { return $codes }
    $depth = 1
    $digits = ''
    $lastCode = -1
    for ($i = $match.Index + $match.Length; $i -lt $caps.Length -and $depth -gt 0; $i++) {
        $c = $caps[$i]
        if ($c -match '[0-9A-Fa-f]') {
            $digits += $c
            if ($digits.Length -eq 2) {
                $value = [Convert]::ToInt32($digits, 16)
                if ($depth -eq 1) { $lastCode = $value; $codes[$value] = New-Object System.Collections.Generic.List[int] }
                elseif ($depth -eq 2 -and $lastCode -ge 0) { $codes[$lastCode].Add($value) }
                $digits = ''
            }
        } else {
            if ($digits.Length -eq 1 -and $depth -eq 2 -and $lastCode -ge 0) { $codes[$lastCode].Add([Convert]::ToInt32($digits, 16)) }
            $digits = ''
            if ($c -eq '(') { $depth++ }
            elseif ($c -eq ')') { $depth-- }
        }
    }
    return $codes
}

function Get-CapsField([string]$caps, [string]$name) {
    if (-not $caps) { return $null }
    $m = [regex]::Match($caps, "(?i)(?<![a-z_])$name\(([^()]*)\)")
    if ($m.Success) { return $m.Groups[1].Value.Trim() }
    return $null
}

$pnpVendors = @{
    'ACR' = 'Acer'; 'AOC' = 'AOC'; 'AUS' = 'ASUS'; 'BNQ' = 'BenQ'; 'DEL' = 'Dell'; 'GBT' = 'Gigabyte'; 'GSM' = 'LG';
    'HWP' = 'HP'; 'HPN' = 'HP'; 'IVM' = 'iiyama'; 'LEN' = 'Lenovo'; 'MSI' = 'MSI'; 'MEI' = 'Panasonic'; 'NEC' = 'NEC';
    'PHL' = 'Philips'; 'SAM' = 'Samsung'; 'SNY' = 'Sony'; 'VSC' = 'ViewSonic'; 'XMI' = 'Xiaomi'; 'KTC' = 'KTC';
    'CMN' = 'Chimei Innolux'; 'AUO' = 'AU Optronics'; 'BOE' = 'BOE'; 'SDC' = 'Samsung Display'; 'EIZ' = 'EIZO'; 'ENC' = 'EIZO';
    'HKC' = 'HKC'; 'INN' = 'Innocn'; 'ALI' = 'Alienware'; 'MAG' = 'MAG'; 'SHP' = 'Sharp'; 'TCL' = 'TCL'; 'HSD' = 'HannStar'
}

$connectionTypes = @{
    0 = 'VGA'; 4 = 'DVI'; 5 = 'HDMI'; 6 = 'LVDS (built-in)'; 9 = 'SDI'; 10 = 'DisplayPort'; 11 = 'DisplayPort (built-in)';
    12 = 'UDI'; 13 = 'UDI (built-in)'; 15 = 'Miracast (wireless)'; 16 = 'USB/indirect (e.g. DisplayLink)'
}

function Describe-Capture($stats) {
    if (-not $stats.Ok) { return 'screenshot failed' }
    $kind = if ($stats.DistinctColors -le 2 -and $stats.AverageLuma -lt 3) { 'BLACK' } else { 'real picture' }
    return ('{0} ({1} colors, brightness {2:N0}/255)' -f $kind, $stats.DistinctColors, $stats.AverageLuma)
}

function ConvertFrom-WmiChars($chars) {
    if (-not $chars) { return '' }
    return (-join ($chars | Where-Object { $_ -ne 0 } | ForEach-Object { [char]$_ })).Trim()
}

# ------------------------------------------------------------------------------------------------
if ($SelfTest) {
    $script:failures = 0
    function Assert-Equal($actual, $expected, [string]$what) {
        if ("$actual" -ne "$expected") { Write-Host "FAIL ${what}: got '$actual', expected '$expected'" -ForegroundColor Red; $script:failures++ }
        else { Write-Host "ok   $what" }
    }
    $spaced = Get-VcpCodes '(prot(monitor)type(lcd)model(LG)cmds(01 02 03 0C E3 F3)vcp(02 04 05 08 10 12 14(05 08 0B) 16 18 1A 52 60( 11 12 0F) AC AE B2 B6 C6 C8 C9 D6(01 04 05) DF)mccs_ver(2.1))'
    Assert-Equal $spaced.ContainsKey(0x10) $true 'spaced list: brightness'
    Assert-Equal $spaced.ContainsKey(0x12) $true 'spaced list: contrast'
    Assert-Equal $spaced.ContainsKey(0x0C) $false 'spaced list: cmds() is not vcp()'
    Assert-Equal ($spaced[0xD6] -join ',') '1,4,5' 'spaced list: power values'
    Assert-Equal ($spaced[0x60] -join ',') '17,18,15' 'spaced list: input values'
    $compact = Get-VcpCodes '(prot(monitor)vcp(021012D6(0104)60(0F11)DF)mccs_ver(2.2))'
    Assert-Equal (($compact.Keys | Sort-Object) -join ',') '2,16,18,96,214,223' 'compact list: codes'
    Assert-Equal ($compact[0xD6] -join ',') '1,4' 'compact list: power values'
    Assert-Equal (Get-VcpCodes '(prot(monitor)vcpname(10(Brightness)))').Count 0 'vcpname() is not vcp()'
    Assert-Equal (Get-VcpCodes $null).Count 0 'no capabilities'
    Assert-Equal (Get-CapsField '(prot(monitor)mccs_ver(2.1)model(27GP850))' 'mccs_ver') '2.1' 'mccs_ver field'
    Assert-Equal (Get-CapsField '(prot(monitor)mccs_ver(2.1)model(27GP850))' 'model') '27GP850' 'model field'
    Assert-Equal (ConvertFrom-WmiChars @(76, 71, 0, 0)) 'LG' 'EDID name decoding'
    $stats = New-Object PocketPCCheck.CaptureStats
    $stats.Ok = $true; $stats.DistinctColors = 1; $stats.AverageLuma = 0
    Assert-Equal ((Describe-Capture $stats) -like 'BLACK*') $true 'black screenshot detection'
    $stats.DistinctColors = 900; $stats.AverageLuma = 80
    Assert-Equal ((Describe-Capture $stats) -like 'real picture*') $true 'real screenshot detection'
    if ($script:failures -gt 0) { Write-Host "$($script:failures) self-test(s) failed" -ForegroundColor Red; exit 1 }
    Write-Host 'All self-tests passed.' -ForegroundColor Green
    exit 0
}

# ------------------------------------------------------------------------------------------------
Write-Host 'PocketPC Remote - hardware check' -ForegroundColor Cyan
Write-Host 'Read-only, except for two short monitor tests that ask first.'
$script:Report.Add("PocketPC Remote - hardware check v$ScriptVersion  ($(Get-Date -Format 'yyyy-MM-dd HH:mm'))")

# ------------------------------------------------------------------------------------------------
Add-Section 'Windows'
Invoke-Safely 'Windows version' {
    $os = Get-CimInstance Win32_OperatingSystem
    $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $display = if ($cv.PSObject.Properties['DisplayVersion']) { $cv.DisplayVersion } else { $cv.ReleaseId }
    Add-Line ("{0} {1} (build {2}.{3})" -f $os.Caption, $display, $os.BuildNumber, $cv.UBR)
    Add-Line ("PowerShell {0}" -f $PSVersionTable.PSVersion)
    $cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim()
    $ram = [math]::Round($os.TotalVisibleMemorySize / 1MB)
    Add-Line "CPU: $cpu, RAM: $ram GB"
    foreach ($gpu in Get-CimInstance Win32_VideoController) {
        Add-Line ("GPU: {0} (driver {1})" -f $gpu.Name, $gpu.DriverVersion)
    }
}

# ------------------------------------------------------------------------------------------------
Add-Section 'Monitors'
$monitorRecords = @()
$wmiIds = @()
$wmiConnections = @()
try { $wmiIds = @(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorID -ErrorAction Stop) } catch { }
try { $wmiConnections = @(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorConnectionParams -ErrorAction Stop) } catch { }

$monitors = $null
try {
    $monitors = [PocketPCCheck.Displays]::GetMonitors($true)
    $n = 0
    foreach ($m in $monitors) {
        $n++
        $record = [ordered]@{
            Number = $n; Monitor = $m; Name = "Monitor $n"; Connection = 'unknown'; Ddc = $false; Caps = $null
            Codes = @{}; Brightness = $null; Contrast = $null; Power = $null
        }

        try {
            # Friendly name and cable type from the monitor's EDID (via WMI)
            if ($m.InterfaceName) {
                $parts = $m.InterfaceName.Split('#')
                if ($parts.Count -ge 3) {
                    $key = "DISPLAY\$($parts[1])\$($parts[2])_"
                    $id = $wmiIds | Where-Object { $_.InstanceName.StartsWith($key, [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
                    if ($id) {
                        $vendorCode = ConvertFrom-WmiChars $id.ManufacturerName
                        $vendor = if ($pnpVendors.ContainsKey($vendorCode)) { $pnpVendors[$vendorCode] } else { $vendorCode }
                        $model = ConvertFrom-WmiChars $id.UserFriendlyName
                        if (-not $model) { $model = ConvertFrom-WmiChars $id.ProductCodeID }
                        $record.Name = ("{0} {1}" -f $vendor, $model).Trim()
                        if ($id.YearOfManufacture) { $record.Name += " ($($id.YearOfManufacture))" }
                    }
                    $conn = $wmiConnections | Where-Object { $_.InstanceName.StartsWith($key, [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
                    if ($conn) {
                        # A UInt32 in WMI: 0x80000000 = built-in, 0xFFFFFFFF = "other", 0xFFFFFFFE = unknown
                        $tech = [int64]$conn.VideoOutputTechnology
                        if ($tech -eq 2147483648 -or $tech -eq -2147483648) { $record.Connection = 'built-in screen' }
                        elseif ($tech -ge 0 -and $tech -lt 1000 -and $connectionTypes.ContainsKey([int]$tech)) { $record.Connection = $connectionTypes[[int]$tech] }
                        elseif ($tech -eq 4294967295 -or $tech -eq -1) { $record.Connection = 'other/virtual' }
                        else { $record.Connection = 'unknown cable' }
                    }
                }
            }

            Add-Line ''
            Add-Line ("[{0}] {1} - {2} - {3}x{4} at ({5},{6}){7}" -f $n, $record.Name, $record.Connection, $m.Width, $m.Height,
                $m.Left, $m.Top, $(if ($m.Primary) { ', main display' } else { '' })) 'White'

            if ($m.PhysicalHandle -eq [IntPtr]::Zero) {
                $why = if ($m.DdcError -ne 0) {
                    $message = try { (New-Object System.ComponentModel.Win32Exception($m.DdcError)).Message } catch { '' }
                    'Windows error 0x{0:X8} {1}' -f $m.DdcError, $message
                } else { "Windows reports $($m.DdcCount) DDC/CI-capable monitor(s) behind this display" }
                Add-Line "    DDC/CI: no handle from Windows ($why)" 'Yellow'
                Add-Line '            Usually: built-in screen, virtual display, or the graphics driver does not offer DDC/CI on this output.' 'Yellow'
            } else {
                $caps = [PocketPCCheck.Displays]::GetCapabilities($m.PhysicalHandle)
                $record.Caps = $caps
                $record.Codes = Get-VcpCodes $caps
                $record.Brightness = [PocketPCCheck.Displays]::GetVcp($m.PhysicalHandle, 0x10)
                $record.Contrast = [PocketPCCheck.Displays]::GetVcp($m.PhysicalHandle, 0x12)
                $record.Power = [PocketPCCheck.Displays]::GetVcp($m.PhysicalHandle, 0xD6)
                $record.Ddc = [bool]$caps -or $record.Brightness.Ok

                if (-not $record.Ddc) {
                    Add-Line '    DDC/CI: NO ANSWER. Check the monitor''s on-screen menu for "DDC/CI" (often under System, Setup or Others) and turn it on.' 'Yellow'
                    Add-Line '            Docks, KVM switches, some USB-C/DisplayLink adapters and DisplayPort hubs (MST) can also block it.' 'Yellow'
                } else {
                    $mccs = Get-CapsField $caps 'mccs_ver'
                    $model = Get-CapsField $caps 'model'
                    $type = Get-CapsField $caps 'type'
                    $about = @()
                    if ($mccs) { $about += "MCCS $mccs" }
                    if ($type) { $about += "type $type" }
                    if ($model) { $about += "model $model" }
                    if (-not $caps) { $about += 'no capabilities list (values read directly)' }
                    Add-Line ("    DDC/CI: YES ({0})" -f ($about -join ', ')) 'Green'

                    $b = $record.Brightness
                    $c = $record.Contrast
                    $p = $record.Power
                    Add-Line ("    Brightness (10): {0}" -f $(if ($b.Ok) { "$($b.Current) of $($b.Maximum)" } else { 'not readable' }))
                    Add-Line ("    Contrast (12):   {0}" -f $(if ($c.Ok) { "$($c.Current) of $($c.Maximum)" } else { 'not readable' }))
                    $powerValues = if ($record.Codes.ContainsKey(0xD6)) {
                        $list = $record.Codes[0xD6]
                        if ($list.Count -gt 0) { 'listed values ' + (($list | ForEach-Object { ConvertTo-HexByte $_ }) -join ' ') } else { 'listed' }
                    } elseif ($caps) { 'not listed' } else { 'unknown' }
                    Add-Line ("    Power mode (D6): {0}, now {1}" -f $powerValues, $(if ($p.Ok) { ConvertTo-HexByte $p.Current } else { 'not readable' }))
                    $extras = @()
                    if ($record.Codes.ContainsKey(0x60)) { $extras += 'input select (60)' }
                    if ($record.Codes.ContainsKey(0x62)) { $extras += 'speaker volume (62)' }
                    if ($record.Codes.ContainsKey(0x14)) { $extras += 'color preset (14)' }
                    if ($record.Codes.ContainsKey(0xDC)) { $extras += 'picture mode (DC)' }
                    if ($extras.Count -gt 0) { Add-Line ("    Also offers: {0}" -f ($extras -join ', ')) }
                    if ($caps) { Add-Line ("    Capabilities: {0}" -f $caps) 'DarkGray' }
                }
            }
        } catch {
            Add-Line "    (check of monitor $n failed: $($_.Exception.Message))" 'Yellow'
        }
        $monitorRecords += [pscustomobject]$record
    }
    if ($n -eq 0) { Add-Line 'Windows reported no monitors.' 'Yellow' }
} catch {
    Add-Line "  (monitor check failed: $($_.Exception.Message))" 'Yellow'
}

# ------------------------------------------------------------------------------------------------
# Monitor tests (ask first, always restore)
# ------------------------------------------------------------------------------------------------
function Get-DesktopLayout {
    $list = [PocketPCCheck.Displays]::GetMonitors($false)
    return (($list | ForEach-Object { "{0}:{1},{2},{3}x{4}" -f $_.DeviceName, $_.Left, $_.Top, $_.Width, $_.Height }) | Sort-Object) -join ' | '
}

function Find-PhysicalHandle([string]$interfaceName) {
    # After a monitor turns off and on, Windows may hand out new DDC/CI handles.
    $fresh = [PocketPCCheck.Displays]::GetMonitors($true)
    $match = $fresh | Where-Object { $_.InterfaceName -eq $interfaceName } | Select-Object -First 1
    foreach ($other in $fresh) { if (-not [object]::ReferenceEquals($other, $match)) { [PocketPCCheck.Displays]::ReleaseOne($other) } }
    if ($match) { return $match.PhysicalHandle }
    return [IntPtr]::Zero
}

$ddcMonitors = @($monitorRecords | Where-Object { $_.Ddc })
if ($NoTests) {
    Add-Section 'Monitor tests'
    Add-Line 'Skipped (-NoTests).'
} elseif ($ddcMonitors.Count -gt 0) {
    Add-Section 'Monitor tests'
    Write-Host 'These show how well each monitor can hide the screen. Every value is put back afterwards.' -ForegroundColor White

    foreach ($r in $ddcMonitors) {
        try {
            $m = $r.Monitor
            $label = "monitor $($r.Number) ($($r.Name))"

            # --- Test 1: dimming ---------------------------------------------------------------------
            if ($r.Brightness.Ok) {
                $origBrightness = $r.Brightness.Current
                $origContrast = if ($r.Contrast.Ok) { $r.Contrast.Current } else { $null }
                Write-Host ''
                Write-Host "Test 1 for ${label}: dimming." -ForegroundColor White
                Write-Host "Brightness goes to 0 while you look at it, then back to $origBrightness. (If anything goes wrong: your brightness was $origBrightness$(if ($origContrast -ne $null) { ", contrast $origContrast" }).)"
                if (Ask-YesNo 'Run it?') {
                    try {
                        $ok = [PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0x10, 0)
                        if (-not $ok) {
                            Add-Line "[$($r.Number)] Dimming: the monitor refused the brightness command." 'Yellow'
                        } else {
                            $a1 = Ask-Choice "Look at $label now. How does it look at brightness 0?" @(
                                'completely dark', 'dim, but I can still read text on it', 'hardly changed')
                            Add-Line "[$($r.Number)] Brightness 0: $a1"
                            if ($origContrast -ne $null) {
                                if ([PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0x12, 0)) {
                                    $a2 = Ask-Choice "And now with contrast 0 too?" @(
                                        'completely dark', 'dim, but I can still read text on it', 'hardly changed')
                                    Add-Line "[$($r.Number)] Brightness 0 + contrast 0: $a2"
                                } else {
                                    Add-Line "[$($r.Number)] Contrast 0: the monitor refused the contrast command." 'Yellow'
                                }
                            }
                        }
                    } finally {
                        if ($origContrast -ne $null) { [void][PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0x12, $origContrast) }
                        $restored = [PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0x10, $origBrightness)
                        $back = [PocketPCCheck.Displays]::GetVcp($m.PhysicalHandle, 0x10)
                        if ($restored -and $back.Ok -and $back.Current -eq $origBrightness) {
                            Write-Host "Restored brightness $origBrightness." -ForegroundColor Green
                        } else {
                            Add-Line "[$($r.Number)] Could not confirm brightness was restored. Set it back to $origBrightness in the monitor menu." 'Yellow'
                        }
                    }
                } else {
                    Add-Line "[$($r.Number)] Dimming test: skipped"
                }
            }

            # --- Test 2: screen off over DDC/CI --------------------------------------------------------
            $hasPower = $r.Codes.ContainsKey(0xD6) -or (-not $r.Caps -and $r.Power.Ok)
            if (-not $hasPower) {
                Add-Line "[$($r.Number)] Screen-off test: not possible (no power control over DDC/CI)."
                continue
            }
            $values = if ($r.Codes.ContainsKey(0xD6)) { @($r.Codes[0xD6]) } else { @() }
            $offValue = 4
            if ($values.Count -gt 0 -and -not ($values -contains 4)) {
                if ($values -contains 5) { $offValue = 5 } elseif ($values -contains 2) { $offValue = 2 } elseif ($values -contains 3) { $offValue = 3 }
            }

            Write-Host ''
            Write-Host "Test 2 for ${label}: screen off over DDC/CI (power mode $(ConvertTo-HexByte $offValue))." -ForegroundColor White
            Write-Host 'Its screen turns off for about 10 seconds. Meanwhile this script moves the mouse, taps Shift'
            Write-Host 'and takes a screenshot, like an automation tool would. Then it turns the screen back on.'
            if ($offValue -eq 5) { Write-Host 'This monitor only lists "power off" (05); it may need its power button to come back.' -ForegroundColor Yellow }
            Write-Host 'If it does not come back by itself, press the monitor''s power button. Nothing is lost.'
            if (-not (Ask-YesNo 'Run it?')) {
                Add-Line "[$($r.Number)] Screen-off test: skipped"
                continue
            }

            $layoutBefore = Get-DesktopLayout
            $shotBefore = [PocketPCCheck.Displays]::Capture($m.Left, $m.Top, $m.Width, $m.Height)
            $offAccepted = $false
            $reportedState = $null
            $layoutDuring = $null
            $shotDuring = $null
            $inputEvents = 0
            $woke = $false
            try {
                Write-Host 'Turning the screen off...' -ForegroundColor White
                $offAccepted = [PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0xD6, [uint32]$offValue)
                Start-Sleep -Seconds 4
                $state = [PocketPCCheck.Displays]::GetVcp($m.PhysicalHandle, 0xD6)
                if ($state.Ok) { $reportedState = ConvertTo-HexByte $state.Current }
                $inputEvents += [PocketPCCheck.Displays]::SimulateInput()
                Start-Sleep -Seconds 3
                $inputEvents += [PocketPCCheck.Displays]::SimulateInput()
                Start-Sleep -Seconds 2
                $layoutDuring = Get-DesktopLayout
                $shotDuring = [PocketPCCheck.Displays]::Capture($m.Left, $m.Top, $m.Width, $m.Height)
            } finally {
                Write-Host 'Turning the screen back on...' -ForegroundColor White
                $woke = [PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0xD6, 1)
                if (-not $woke) {
                    Start-Sleep -Seconds 2
                    $handle = Find-PhysicalHandle $m.InterfaceName
                    if ($handle -ne [IntPtr]::Zero) {
                        $m.PhysicalHandle = $handle
                        $woke = [PocketPCCheck.Displays]::SetVcp($handle, 0xD6, 1)
                    }
                }
                Start-Sleep -Seconds 4
            }
            $layoutAfter = Get-DesktopLayout

            $seen = Ask-Choice "What did $label do?" @(
                'went dark and stayed dark until the script turned it back on',
                'went dark, but lit up again by itself before the end',
                'never went dark',
                'went dark and is STILL dark')
            $cameBack = 'yes'
            if ($seen -like '*STILL dark*') {
                [void][PocketPCCheck.Displays]::SetVcp($m.PhysicalHandle, 0xD6, 1)
                if (-not (Ask-YesNo 'Tried again. Is it back now? (If not, press its power button, then answer)')) { $cameBack = 'no' }
                else { $cameBack = 'after a retry or the power button' }
            }

            Add-Line "[$($r.Number)] Screen off (D6=$(ConvertTo-HexByte $offValue)): command $(if ($offAccepted) { 'accepted' } else { 'REFUSED' }); monitor then reported power mode $(if ($reportedState) { $reportedState } else { '(no answer)' })"
            Add-Line "[$($r.Number)]   You saw: $seen; back on: $cameBack; wake command $(if ($woke) { 'accepted' } else { 'not accepted' })"
            Add-Line "[$($r.Number)]   Simulated input sent: $inputEvents events"
            Add-Line ("[{0}]   Windows kept the monitor while it was off: {1}" -f $r.Number,
                $(if ($layoutDuring -eq $layoutBefore) { 'yes (no windows moved)' } else { 'NO - Windows removed or rearranged displays' }))
            if ($layoutAfter -ne $layoutBefore) { Add-Line "[$($r.Number)]   Display layout after the test differs from before." 'Yellow' }
            Add-Line ("[{0}]   Screenshot before: {1}; while off: {2}" -f $r.Number, (Describe-Capture $shotBefore),
                $(if ($shotDuring) { Describe-Capture $shotDuring } else { 'not taken' }))
        } catch {
            Add-Line "[$($r.Number)] Test stopped: $($_.Exception.Message). Check this monitor's brightness and that it is on." 'Yellow'
        }
    }
} else {
    Add-Section 'Monitor tests'
    Add-Line 'No monitor answered DDC/CI, so there is nothing to test.'
}
[PocketPCCheck.Displays]::Release($monitors)

# ------------------------------------------------------------------------------------------------
Add-Section 'Sound outputs (Windows)'
$sessions = New-Object 'System.Collections.Generic.List[PocketPCCheck.AudioSessionEntry]'
$outputs = @()
Invoke-Safely 'Sound check' {
    $script:outputs = @([PocketPCCheck.Audio]::GetOutputs($sessions))
    if ($script:outputs.Count -eq 0) { Add-Line 'No active sound outputs.' 'Yellow' }
    foreach ($o in $script:outputs) {
        $tags = @()
        if ($o.IsDefault) { $tags += 'DEFAULT' }
        if ($o.IsDefaultCommunications) { $tags += 'default for calls' }
        if ($o.Name -match 'Sonar') { $tags += 'Sonar virtual device' }
        Add-Line ("- {0}: {1}{2}{3}" -f $o.Name, $(if ($o.VolumePercent -ge 0) { "$($o.VolumePercent)%" } else { '?' }),
            $(if ($o.Muted) { ' (muted)' } else { '' }), $(if ($tags.Count) { "  [$($tags -join ', ')]" } else { '' }))
    }
}

Add-Section 'Apps with sound'
Invoke-Safely 'App list' {
    $shown = 0
    foreach ($s in $sessions) {
        $name = if ($s.IsSystemSounds) { 'System sounds' } elseif ($s.ProcessName) { $s.ProcessName } elseif ($s.DisplayName) { $s.DisplayName } else { "process $($s.ProcessId)" }
        Add-Line ("- {0} on '{1}': {2}%{3}{4}" -f $name, $s.EndpointName, $s.VolumePercent,
            $(if ($s.Muted) { ' muted' } else { '' }), $(if ($s.Active) { ' (playing now)' } else { '' }))
        $shown++
    }
    if ($shown -eq 0) { Add-Line 'No apps have sound open right now.' }
}

# ------------------------------------------------------------------------------------------------
function Get-JsonLeaves($node, [string]$path, [string]$namePattern, $found, [int]$limit = 40) {
    if ($null -eq $node -or $found.Count -ge $limit) { return }
    if ($node -is [System.Management.Automation.PSCustomObject]) {
        foreach ($prop in $node.PSObject.Properties) {
            $childPath = if ($path) { "$path.$($prop.Name)" } else { $prop.Name }
            if ($prop.Name -match $namePattern) { $found.Add("$childPath = $($prop.Value)") }
            else { Get-JsonLeaves $prop.Value $childPath $namePattern $found $limit }
        }
    } elseif ($node -is [array]) {
        for ($i = 0; $i -lt $node.Count; $i++) { Get-JsonLeaves $node[$i] "$path[$i]" $namePattern $found $limit }
    }
}

function Limit-Text([string]$text, [int]$max) {
    if (-not $text) { return '' }
    $flat = ($text -replace '\s+', ' ').Trim()
    if ($flat.Length -le $max) { return $flat }
    return $flat.Substring(0, $max) + ' ...'
}

Add-Section 'SteelSeries GG / Sonar'
Invoke-Safely 'Sonar check' {
    $ggExe = Join-Path ${env:ProgramFiles} 'SteelSeries\GG\SteelSeriesGG.exe'
    if (Test-Path $ggExe) {
        Add-Line ("SteelSeries GG installed, version {0}" -f (Get-Item $ggExe).VersionInfo.ProductVersion)
    } else {
        Add-Line 'SteelSeries GG not found in Program Files.'
    }
    $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^SteelSeries' } |
        Select-Object -ExpandProperty ProcessName -Unique)
    Add-Line ("GG processes running: {0}" -f $(if ($running.Count) { $running -join ', ' } else { 'none' }))

    $propsCandidates = @(
        (Join-Path $env:ProgramData 'SteelSeries\SteelSeries Engine 3\coreProps.json'),
        (Join-Path $env:ProgramData 'SteelSeries\GG\coreProps.json'))
    $propsPath = $propsCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $propsPath) { Add-Line 'coreProps.json not found (GG not running or not installed).'; return }
    $props = Get-Content $propsPath -Raw | ConvertFrom-Json
    Add-Line ("GameSense (RGB lighting API): {0}" -f $(if ($props.PSObject.Properties['address'] -and $props.address) { 'available' } else { 'not listed' }))
    if (-not ($props.PSObject.Properties['ggEncryptedAddress'] -and $props.ggEncryptedAddress)) { Add-Line 'GG address not listed in coreProps.json.'; return }

    $sub = [PocketPCCheck.LocalHttp]::Get("https://$($props.ggEncryptedAddress)/subApps", 8000)
    if (-not $sub.Ok) { Add-Line "GG local API: no answer ($($sub.Error))" 'Yellow'; return }
    $subApps = ($sub.Body | ConvertFrom-Json).subApps
    if (-not $subApps.PSObject.Properties['sonar']) { Add-Line 'Sonar is not part of this GG install.'; return }
    $sonar = $subApps.sonar
    Add-Line ("Sonar: enabled {0}, ready {1}, running {2}" -f $sonar.isEnabled, $sonar.isReady, $sonar.isRunning)
    $web = $sonar.metadata.webServerAddress
    if (-not $web) { Add-Line 'Sonar web address not available (Sonar off?).' 'Yellow'; return }
    $web = $web.TrimEnd('/')

    # Read-only calls. Routes come from community reverse-engineering; GG updates can change them.
    $mode = [PocketPCCheck.LocalHttp]::Get("$web/mode/", 8000)
    Add-Line ("Sonar API: {0}; mode: {1}" -f $(if ($mode.Ok) { 'reachable' } else { "no answer ($($mode.Status) $($mode.Error))" }),
        $(if ($mode.Ok) { $mode.Body -replace '[\s"]', '' } else { '?' }))
    if (-not $mode.Ok) { return }
    $modeName = if ($mode.Body -match 'stream') { 'streamer' } else { 'classic' }

    $volumes = [PocketPCCheck.LocalHttp]::Get("$web/volumeSettings/$modeName", 8000)
    if ($volumes.Ok) {
        $found = New-Object System.Collections.Generic.List[string]
        Get-JsonLeaves ($volumes.Body | ConvertFrom-Json) '' '^(volume|muted|isMuted)$' $found
        Add-Line "Channel volumes ($modeName mode):"
        foreach ($f in $found) { Add-Line "    $f" }
    } else {
        Add-Line ("Channel volumes: no answer ({0} {1})" -f $volumes.Status, $volumes.Error) 'Yellow'
    }

    $chatMix = [PocketPCCheck.LocalHttp]::Get("$web/v1/chatMix", 8000)
    if (-not $chatMix.Ok) { $chatMix = [PocketPCCheck.LocalHttp]::Get("$web/chatMix", 8000) }
    Add-Line ("Chat mix: {0}" -f $(if ($chatMix.Ok) { Limit-Text $chatMix.Body 120 } else { "no answer ($($chatMix.Status))" }))

    $redirectRoute = if ($modeName -eq 'streamer') { 'streamRedirections' } else { 'classicRedirections' }
    $redirects = [PocketPCCheck.LocalHttp]::Get("$web/$redirectRoute", 8000)
    Add-Line ("Output routing ({0}): {1}" -f $redirectRoute, $(if ($redirects.Ok) { Limit-Text $redirects.Body 700 } else { "no answer ($($redirects.Status))" }))

    $devices = [PocketPCCheck.LocalHttp]::Get("$web/audioDevices", 8000)
    if ($devices.Ok) {
        $names = New-Object System.Collections.Generic.List[string]
        Get-JsonLeaves ($devices.Body | ConvertFrom-Json) '' '^(friendlyName|name|dataFlow)$' $names 30
        Add-Line ("Sonar device list: {0} entries" -f $names.Count)
        foreach ($n in $names) { Add-Line "    $n" }
    } else {
        Add-Line ("Sonar device list: no answer ({0})" -f $devices.Status)
    }
}

# ------------------------------------------------------------------------------------------------
Add-Section 'Other audio software'
Invoke-Safely 'Voicemeeter check' {
    $processNames = @(Get-Process -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ProcessName -Unique)
    $editions = @{ 'voicemeeter' = 'Voicemeeter'; 'voicemeeterpro' = 'Voicemeeter Banana'; 'voicemeeter8' = 'Voicemeeter Potato'; 'voicemeeter8x64' = 'Voicemeeter Potato' }
    $running = @($processNames | Where-Object { $editions.ContainsKey($_.ToLowerInvariant()) } | ForEach-Object { $editions[$_.ToLowerInvariant()] } | Select-Object -Unique)
    $vmDir = Join-Path ${env:ProgramFiles(x86)} 'VB\Voicemeeter'
    $remoteDll = Test-Path (Join-Path $vmDir 'VoicemeeterRemote64.dll')
    Add-Line ("Voicemeeter: running {0}; installed {1}; remote-control API {2}" -f
        $(if ($running.Count) { $running -join ', ' } else { 'no' }),
        $(if (Test-Path $vmDir) { 'yes' } else { 'no' }),
        $(if ($remoteDll) { 'available' } else { 'not found' }))
    $cable = @($script:outputs | Where-Object { $_.Name -match 'CABLE' })
    Add-Line ("VB-Audio Virtual Cable outputs: {0}" -f $cable.Count)
}

# ------------------------------------------------------------------------------------------------
Add-Section 'Remote access (Tailscale) and network'
Invoke-Safely 'Tailscale check' {
    $ts = @((Join-Path ${env:ProgramFiles} 'Tailscale\tailscale.exe'), (Join-Path ${env:ProgramFiles(x86)} 'Tailscale\tailscale.exe')) |
        Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $ts) { Add-Line 'Tailscale: not installed.'; return }
    $ErrorActionPreference = 'Continue' # Windows PowerShell 5.1 would stop on any stderr output of native programs
    $json = (& $ts status --json 2>$null | Out-String)
    $status = $null
    try { if ($json.Trim().StartsWith('{')) { $status = $json | ConvertFrom-Json } } catch { }
    if (-not $status) { Add-Line 'Tailscale: installed, but not running or not signed in.'; return }
    $peers = @()
    if ($status.PSObject.Properties['Peer'] -and $status.Peer) { $peers = @($status.Peer.PSObject.Properties | ForEach-Object { $_.Value }) }
    $android = @($peers | Where-Object { $_.OS -match 'android' })
    $hasAddress = $status.PSObject.Properties['Self'] -and $status.Self -and $status.Self.TailscaleIPs
    Add-Line ("Tailscale: installed, state {0}, has a 100.x address: {1}, other devices: {2} (Android: {3}, online now: {4})" -f
        $status.BackendState, $(if ($hasAddress) { 'yes' } else { 'no' }), $peers.Count, $android.Count,
        @($android | Where-Object { $_.Online }).Count)
    if ($status.Self -and $status.Self.PSObject.Properties['KeyExpiry'] -and $status.Self.KeyExpiry) {
        Add-Line "Tailscale key expiry for this PC: $($status.Self.KeyExpiry) (you can turn key expiry off for this PC in the Tailscale admin page)"
    } else {
        Add-Line 'Tailscale key expiry for this PC: off or unknown'
    }
}
Invoke-Safely 'Network check' {
    foreach ($netProfile in Get-NetConnectionProfile) {
        Add-Line ("Network on '{0}': {1}" -f $netProfile.InterfaceAlias, $netProfile.NetworkCategory)
    }
    $rules = @(Get-NetFirewallRule -DisplayName 'PocketPC companion' -ErrorAction SilentlyContinue)
    if ($rules.Count -eq 0) { Add-Line 'PocketPC firewall rule: not found (install-pc.ps1 adds it)' }
    foreach ($rule in $rules) { Add-Line ("PocketPC firewall rule: enabled {0}, networks: {1}" -f $rule.Enabled, $rule.Profile) }
    $pocketpc = Get-Process PocketPC -ErrorAction SilentlyContinue
    Add-Line ("PocketPC companion running: {0}" -f $(if ($pocketpc) { 'yes' } else { 'no' }))
}

# ------------------------------------------------------------------------------------------------
Add-Section 'OBS / StreamPilot'
Invoke-Safely 'OBS check' {
    $obs = Get-Process obs64 -ErrorAction SilentlyContinue | Select-Object -First 1
    $obsExe = if ($obs -and $obs.Path) { $obs.Path } else { Join-Path ${env:ProgramFiles} 'obs-studio\bin\64bit\obs64.exe' }
    if (Test-Path $obsExe) {
        Add-Line ("OBS Studio: version {0}, running: {1}" -f (Get-Item $obsExe).VersionInfo.ProductVersion, $(if ($obs) { 'yes' } else { 'no' }))
    } else {
        Add-Line 'OBS Studio: not found.'
    }

    # obs-websocket 5.3+ keeps its settings in OBS's own ini file (user.ini on OBS 31+, global.ini before);
    # older versions used a JSON file. The password itself is never read out.
    $wsInfo = $null
    foreach ($ini in @('user.ini', 'global.ini')) {
        $iniPath = Join-Path $env:APPDATA "obs-studio\$ini"
        if (-not (Test-Path $iniPath)) { continue }
        $inSection = $false
        $values = @{}
        foreach ($line in Get-Content $iniPath) {
            if ($line -match '^\s*\[(.+)\]\s*$') { $inSection = $Matches[1] -eq 'OBSWebSocket'; continue }
            if ($inSection -and $line -match '^\s*(ServerEnabled|ServerPort|AuthRequired)\s*=\s*(.*)$') { $values[$Matches[1]] = $Matches[2].Trim() }
        }
        if ($values.Count -gt 0) {
            $wsInfo = "enabled {0}, port {1}, password required {2} (from {3})" -f $values['ServerEnabled'], $values['ServerPort'], $values['AuthRequired'], $ini
            break
        }
    }
    if (-not $wsInfo) {
        $wsConfig = Join-Path $env:APPDATA 'obs-studio\plugin_config\obs-websocket\config.json'
        if (Test-Path $wsConfig) {
            $ws = Get-Content $wsConfig -Raw | ConvertFrom-Json
            $wsInfo = "enabled {0}, port {1}, password required {2} (from config.json)" -f $ws.server_enabled, $ws.server_port, $ws.auth_required
        }
    }
    Add-Line ("obs-websocket: {0}" -f $(if ($wsInfo) { $wsInfo } else { 'no settings found (OBS > Tools > WebSocket Server Settings)' }))

    $sp = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'StreamPilot' } | Select-Object -First 1
    Add-Line ("StreamPilot: running {0}, settings folder {1}" -f $(if ($sp) { 'yes' } else { 'no' }),
        $(if (Test-Path (Join-Path $env:APPDATA 'StreamPilot')) { 'found' } else { 'not found' }))
}

# ------------------------------------------------------------------------------------------------
Add-Section 'Temperatures and lighting'
Invoke-Safely 'Sensor check' {
    $smi = Get-Command nvidia-smi -ErrorAction SilentlyContinue
    if ($smi) {
        $ErrorActionPreference = 'Continue' # see the Tailscale check
        $line = (& $smi.Source --query-gpu=name,temperature.gpu,utilization.gpu --format=csv,noheader 2>$null | Select-Object -First 1)
        Add-Line "NVIDIA GPU (nvidia-smi): $line"
    } else {
        Add-Line 'nvidia-smi: not found (normal for AMD/Intel GPUs).'
    }
    $processNames = @(Get-Process -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ProcessName -Unique)

    $tools = [ordered]@{
        'LibreHardwareMonitor' = '^LibreHardwareMonitor'; 'HWiNFO' = '^HWiNFO'; 'OpenHardwareMonitor' = '^OpenHardwareMonitor'
    }
    $runningTools = @($tools.Keys | Where-Object { $pattern = $tools[$_]; $processNames | Where-Object { $_ -match $pattern } | Select-Object -First 1 })
    Add-Line ("Sensor tools running: {0}" -f $(if ($runningTools.Count) { $runningTools -join ', ' } else { 'none' }))

    $lighting = [ordered]@{
        'SteelSeries GG' = '^SteelSeriesGG'; 'OpenRGB' = '^OpenRGB'; 'SignalRGB' = '^SignalRgb'; 'Corsair iCUE' = '^iCUE';
        'Razer Synapse' = '^Razer'; 'ASUS Armoury Crate' = '^ArmouryCrate|^LightingService'; 'MSI Center' = '^MSI\.CentralServer|^MSI_Center|^MysticLight';
        'Logitech G HUB' = '^lghub'; 'NZXT CAM' = '^NZXT CAM'; 'Gigabyte RGB Fusion' = '^RGBFusion|^GCC'
    }
    $runningLighting = @($lighting.Keys | Where-Object { $pattern = $lighting[$_]; $processNames | Where-Object { $_ -match $pattern } | Select-Object -First 1 })
    Add-Line ("Lighting apps running: {0}" -f $(if ($runningLighting.Count) { $runningLighting -join ', ' } else { 'none' }))
}

# ------------------------------------------------------------------------------------------------
Add-Section 'Night light / notifications'
Invoke-Safely 'Night light check' {
    $nl = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate'
    Add-Line ("Night light state key: {0}" -f $(if (Test-Path -LiteralPath $nl) { 'present' } else { 'not found (Night light never used, or a different Windows layout)' }))
    $toasts = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\PushNotifications' -ErrorAction SilentlyContinue
    $toastState = if ($toasts -and $toasts.PSObject.Properties['ToastEnabled']) { $toasts.ToastEnabled } else { 'default' }
    Add-Line "Notifications master switch (ToastEnabled): $toastState"
}

# ------------------------------------------------------------------------------------------------
if (-not $OutFile) { $OutFile = Join-Path ([Environment]::GetFolderPath('Desktop')) 'PocketPC-hardware-check.txt' }
$text = $script:Report -join [Environment]::NewLine
[IO.File]::WriteAllText($OutFile, $text, (New-Object System.Text.UTF8Encoding($false)))
$copied = $false
try { Set-Clipboard -Value $text; $copied = $true } catch { }

Write-Host ''
Write-Host "Saved to $OutFile" -ForegroundColor Green
if ($copied) { Write-Host 'Also copied to the clipboard: paste it into the chat with Claude.' -ForegroundColor Green }
if (-not $NoPause) { [void](Read-Host 'Press Enter to close') }
