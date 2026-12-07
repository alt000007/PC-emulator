using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using PocketPC.Core.Remote.Power;

namespace PocketPC.Companion;

/// <summary>
/// Windows power and system settings:
/// <list type="bullet">
/// <item>Keep awake: a "system required" power request (shows in <c>powercfg /requests</c> as PocketPC). The screens
/// can still turn off; the PC doesn't sleep.</item>
/// <item>Lock (<c>LockWorkStation</c>), sleep (<c>SetSuspendState</c>), restart and shut down (<c>ExitWindowsEx</c>,
/// graceful: apps can save, only hung ones are closed). Whether the lock really happened comes from the session's own
/// lock flag (<c>WTSQuerySessionInformation</c>).</item>
/// <item>Night light: Windows has no API. Its state is a small binary value in the registry, in the layout the
/// community documented; anything else is reported as unknown rather than written.</item>
/// <item>Do Not Disturb: Windows' notifications master switch (Settings → Notifications), <c>ToastEnabled</c>.</item>
/// </list>
/// </summary>
internal sealed class WindowsPowerBackend : IPowerBackend, IDisposable
{
    private const string NightLightKey =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private const string NotificationsKey = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";

    // Night light blob: "CB" header, the on/off marker at 18 (0x15 on, 0x13 off), and when on two extra bytes 10 00 at 22.
    private const int StateIndex = 18;
    private const byte On = 0x15;
    private const byte Off = 0x13;
    private const int ExtraIndex = 22;

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private IntPtr _request;
    private IntPtr _reason;
    private bool _awake;
    private bool _wanted;
    private string? _problem;

    public WindowsPowerBackend(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;

    /// <summary>
    /// PocketPC's own keep-awake request as Windows took it: active only when Windows accepted the request
    /// (<c>PowerSetRequest</c> succeeded on PocketPC's handle). Needs no administrator, unlike <c>powercfg /requests</c>.
    /// </summary>
    public KeepAwakeStatus KeepAwake
    {
        get
        {
            lock (_lock)
            {
                return new KeepAwakeStatus(_wanted, _awake, _problem);
            }
        }
    }

    public void SetKeepAwake(bool on)
    {
        lock (_lock)
        {
            _wanted = on;
            if (on == _awake && _problem is null)
            {
                return;
            }

            if (on && _request == IntPtr.Zero)
            {
                _reason = Marshal.StringToHGlobalUni("PocketPC keep awake: switched on from the phone");
                var context = new REASON_CONTEXT { Version = 0, Flags = 1, SimpleReasonString = _reason };
                _request = PowerCreateRequest(ref context);
                if (_request == new IntPtr(-1) || _request == IntPtr.Zero)
                {
                    var error = Marshal.GetLastWin32Error();
                    _logger.LogError("Keep awake: PowerCreateRequest failed ({Error})", error);
                    _request = IntPtr.Zero;
                    Marshal.FreeHGlobal(_reason);
                    _reason = IntPtr.Zero;
                    _awake = false;
                    _problem = $"Windows didn't create PocketPC's power request (error {error}).";
                    return;
                }
            }

            if (_request == IntPtr.Zero)
            {
                _awake = false;
                _problem = null;
                return;
            }

            var ok = on ? PowerSetRequest(_request, PowerRequestSystemRequired) : PowerClearRequest(_request, PowerRequestSystemRequired);
            if (!ok)
            {
                var error = Marshal.GetLastWin32Error();
                _logger.LogError("Keep awake: changing the power request failed ({Error})", error);
                _problem = on ? $"Windows refused PocketPC's keep-awake request (error {error})." : $"Windows didn't clear PocketPC's keep-awake request (error {error}).";
                _awake = !on; // clearing failed: still held
                return;
            }

            _problem = null;
            _awake = on;
        }
    }

    public bool Execute(PowerAction action)
    {
        _logger.LogInformation("Power action: {Action}", action);
        switch (action)
        {
            case PowerAction.Lock:
                return LockWorkStation();
            case PowerAction.Sleep:
                return SetSuspendState(hibernate: false, force: false, wakeupEventsDisabled: false);
            case PowerAction.Restart:
                return EnableShutdownPrivilege() && ExitWindowsEx(EwxReboot | EwxForceIfHung, ReasonPlanned);
            case PowerAction.Shutdown:
                return EnableShutdownPrivilege() && ExitWindowsEx(EwxPowerOff | EwxForceIfHung, ReasonPlanned);
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether this session is locked, from Windows' own session flags (<c>WTSSessionInfoEx</c>: 0 locked, 1 unlocked,
    /// anything else unknown). Needs no administrator. Null when Windows doesn't say.
    /// </summary>
    public bool? IsLocked()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, WtsCurrentSession, WtsSessionInfoEx, out var buffer, out var bytes))
        {
            _logger.LogDebug("Reading the session's lock state failed ({Error})", Marshal.GetLastWin32Error());
            return null;
        }

        try
        {
            // WTSINFOEXW: Level (4 bytes), then WTSINFOEX_LEVEL1_W at 8 (8-aligned): SessionId, SessionState, SessionFlags.
            if (bytes < 20 || Marshal.ReadInt32(buffer, 0) != 1)
            {
                return null;
            }

            return Marshal.ReadInt32(buffer, 16) switch
            {
                WtsSessionStateLock => true,
                WtsSessionStateUnlock => false,
                _ => null,
            };
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    public bool? NightLight()
    {
        var data = ReadNightLight();
        return data is null ? null : data[StateIndex] == On;
    }

    public bool SetNightLight(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightKey, writable: true);
            if (key?.GetValue("Data") is not byte[] data || !IsKnownLayout(data))
            {
                return false;
            }

            if ((data[StateIndex] == On) == on)
            {
                return true;
            }

            byte[] next;
            if (on)
            {
                next = new byte[data.Length + 2];
                Array.Copy(data, 0, next, 0, ExtraIndex);
                next[ExtraIndex] = 0x10;
                next[ExtraIndex + 1] = 0x00;
                Array.Copy(data, ExtraIndex, next, ExtraIndex + 2, data.Length - ExtraIndex);
                next[StateIndex] = On;
            }
            else
            {
                next = new byte[data.Length - 2];
                Array.Copy(data, 0, next, 0, ExtraIndex);
                Array.Copy(data, ExtraIndex + 2, next, ExtraIndex, data.Length - ExtraIndex - 2);
                next[StateIndex] = Off;
            }

            // Bump the change timestamp so Windows notices the new state.
            for (var i = 10; i < 15; i++)
            {
                if (next[i] != 0xFF)
                {
                    next[i]++;
                    break;
                }
            }

            key.SetValue("Data", next, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _logger.LogWarning(e, "Changing night light failed");
            return false;
        }
    }

    public bool? NotificationsOff()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NotificationsKey);
            return key?.GetValue("ToastEnabled") is int enabled ? enabled == 0 : false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _logger.LogDebug(e, "Reading the notifications switch failed");
            return null;
        }
    }

    public bool SetNotificationsOff(bool off)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(NotificationsKey, writable: true);
            key.SetValue("ToastEnabled", off ? 0 : 1, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _logger.LogWarning(e, "Changing the notifications switch failed");
            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_request != IntPtr.Zero)
            {
                PowerClearRequest(_request, PowerRequestSystemRequired);
                CloseHandle(_request);
                _request = IntPtr.Zero;
            }

            if (_reason != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_reason);
                _reason = IntPtr.Zero;
            }
        }
    }

    /// <summary>Raw night light value, for diagnostics.</summary>
    public string? NightLightBytes() => ReadNightLight() is { } data ? Convert.ToHexString(data) : null;

    private byte[]? ReadNightLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightKey);
            return key?.GetValue("Data") is byte[] data && IsKnownLayout(data) ? data : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _logger.LogDebug(e, "Reading night light failed");
            return null;
        }
    }

    /// <summary>The layout PocketPC knows how to change; anything else is left alone.</summary>
    internal static bool IsKnownLayout(byte[] data) =>
        data.Length > ExtraIndex + 2
        && data[0] == 0x43 && data[1] == 0x42 && data[2] == 0x01 && data[3] == 0x00
        && (data[StateIndex] == Off || (data[StateIndex] == On && data[ExtraIndex] == 0x10 && data[ExtraIndex + 1] == 0x00));

    private static bool EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid))
            {
                return false;
            }

            var privileges = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
            return AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    // ---- Win32 ----

    private const int PowerRequestSystemRequired = 1;
    private const uint EwxReboot = 0x02;
    private const uint EwxPowerOff = 0x08;
    private const uint EwxForceIfHung = 0x10;
    private const uint ReasonPlanned = 0x80000000; // SHTDN_REASON_FLAG_PLANNED | MAJOR_OTHER | MINOR_OTHER
    private const uint TokenAdjustPrivileges = 0x20;
    private const uint TokenQuery = 0x08;
    private const uint SePrivilegeEnabled = 0x02;
    private const int WtsCurrentSession = -1;
    private const int WtsSessionInfoEx = 25;
    private const int WtsSessionStateLock = 0;
    private const int WtsSessionStateUnlock = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct REASON_CONTEXT
    {
        public uint Version;
        public uint Flags;
        public IntPtr SimpleReasonString;
        public IntPtr Unused1;
        public IntPtr Unused2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventsDisabled);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState, uint length, IntPtr previous, IntPtr returnLength);
}
