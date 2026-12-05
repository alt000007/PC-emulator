using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Companion;

/// <summary>
/// Logitech lighting off, through Logitech's LED Illumination SDK, which G HUB (and the older Logitech Gaming Software)
/// installs and registers for games to use.
/// <list type="bullet">
/// <item>Where: the SDK's own wrapper finds G HUB's implementation through the registry
/// (<c>HKLM\SOFTWARE\Classes\CLSID\{a6519e67-…}\ServerBinary</c>); PocketPC does the same, so nothing of Logitech's
/// is shipped with PocketPC. Only the 64-bit machine-wide entry is read (only an administrator can change it).</item>
/// <item>Before sending (<see cref="Check"/>): G HUB's agent must be running and G HUB's "Allow games &amp;
/// applications to control illumination" must be on (read, never written, from G HUB's own settings file).</item>
/// <item>Switching off: <c>LogiLedInit</c>, a short wait (G HUB connects in the background), then all devices black.
/// G HUB shows that while PocketPC holds the SDK.</item>
/// <item>Verify, never assume: the SDK has no way to read the lighting back, so a command G HUB took is reported as
/// "sent, not confirmed", never as "off". After sending, PocketPC asks G HUB (read-only, see
/// <see cref="GHubLighting"/>) which app it gives the lights to: if that's another app (e.g. Opera GX's GX Lights),
/// G HUB ignores PocketPC, and that app is named with how to free the lights. Other things known to get in the way
/// are named with what to do.</item>
/// <item>Handing back: <c>LogiLedShutdown</c>, and G HUB shows your own lighting again (it does the same if PocketPC
/// quits or crashes).</item>
/// </list>
/// The SDK is only loaded when privacy mode switches the lighting off (or for the self-check), never at start-up.
/// </summary>
internal sealed class WindowsLogitechLighting : ILightingApp, IDisposable
{
    private const string ServerKey = @"SOFTWARE\Classes\CLSID\{a6519e67-7632-4375-afdf-caa889744403}\ServerBinary";

    /// <summary>LOGI_DEVICETYPE_ALL: single-colour, RGB and per-key RGB devices.</summary>
    private const int AllDevices = 0x7;

    /// <summary>The G413 TKL SE: G HUB lists it as a device it can't control (its backlight is set on the keyboard).</summary>
    private const ushort G413TklSe = 0xC34A;

    private const string NotConfirmed = "G HUB took the command, but Logitech's SDK can't report what the lights show.";
    private const string RestartFix = "Restart G HUB (PocketPC's self-check can do it), then try again.";

    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(2);

    /// <summary>G HUB connects to its agent in the background after <c>LogiLedInit</c>: commands sent at once are lost.</summary>
    private static readonly TimeSpan AfterInit = TimeSpan.FromMilliseconds(600);

    /// <summary>How long G HUB's agent gets to say which app has the lights.</summary>
    private static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(2);

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private IntPtr _library;
    private Sdk? _sdk;
    private bool _initialized;
    private bool _loadFailed;

    /// <summary>The agent (by start time) that refused <c>LogiLedInit</c>: it needs a restart; null when none did.</summary>
    private DateTime? _refusedBy;

    public WindowsLogitechLighting(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool NoArguments();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool InitWithName([MarshalAs(UnmanagedType.LPStr)] string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool OneInt(int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ThreeInts(int red, int green, int blue);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Shutdown();

    public string Name => "Logitech G HUB";

    public bool Installed => FindServer() is not null;

    /// <summary>G HUB's SDK implementation (a DLL path), or null when it isn't installed.</summary>
    public static string? FindServer()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(ServerKey);
        var path = (key?.GetValue(null) as string)?.Trim().Trim('"');
        return path is { Length: > 0 } && Path.IsPathFullyQualified(path) && File.Exists(path) ? path : null;
    }

    public LightingResult? Check()
    {
        var agent = GHub.AgentStarted();
        if (agent is null)
        {
            return LightingResult.NeedsSetup("Logitech G HUB isn't running.", "Start Logitech G HUB, then try again.");
        }

        if (GHub.AllowLedSdk() == false)
        {
            return LightingResult.NeedsSetup(
                "G HUB doesn't let apps control lighting.",
                "In G HUB open Settings and turn on \"Allow games & applications to control illumination\", then restart G HUB.");
        }

        if (_refusedBy is { } refused && refused == agent)
        {
            return LightingResult.NeedsSetup("G HUB refused PocketPC's lighting connection; it needs a restart.", RestartFix);
        }

        return null;
    }

    public Task<LightingResult> TurnOffAsync(CancellationToken cancellation) => Task.Run(() =>
    {
        // If G HUB ever hangs a call, later rounds give up instead of queuing up behind it.
        if (!Monitor.TryEnter(_lock, LockWait))
        {
            return LightingResult.Failed("G HUB didn't answer.", RestartFix);
        }

        try
        {
            if (!Load())
            {
                return LightingResult.Failed("PocketPC couldn't load G HUB's lighting SDK.", "Update or reinstall Logitech G HUB.");
            }

            if (!_initialized)
            {
                _initialized = _sdk!.InitWithName is { } named ? named("PocketPC") : _sdk.Init();
                if (!_initialized)
                {
                    _refusedBy = GHub.AgentStarted();
                    _logger.LogInformation("Logitech G HUB refused lighting control");
                    return LightingResult.NeedsSetup(
                        "G HUB refused PocketPC's lighting connection.",
                        "Check that \"Allow games & applications to control illumination\" is on in G HUB's settings, then restart G HUB.");
                }

                _refusedBy = null;
                cancellation.WaitHandle.WaitOne(AfterInit);
            }

            _sdk!.SetTargetDevice(AllDevices);
            if (!_sdk.SetLighting(0, 0, 0))
            {
                return LightingResult.Failed("G HUB rejected the lighting command.", RestartFix);
            }

            // G HUB says OK even when another app has the lights and it ignores us: ask it who has them.
            var top = GHubLighting.AskTopAsync(GHubLighting.AgentAddress, AskTimeout, cancellation).GetAwaiter().GetResult();
            if (top.Integration is { } id && GHub.Integration(id) is { } holder)
            {
                return GHubLighting.IsProgram(holder, Environment.ProcessPath)
                    ? Explain(inCharge: true, problem: null)
                    : GHubLighting.HeldBy(holder);
            }

            return Explain(inCharge: false, problem: top.Problem ?? (top.Integration is null ? "G HUB named no app" : "G HUB named an app it has no record of"));
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }, cancellation);

    /// <summary>
    /// Read-only, nothing is sent to the lights: the app G HUB gives the Logitech lights to right now when that's
    /// another app (which would keep them while PocketPC sends "off"), as privacy mode would report it; null when none,
    /// when it's PocketPC, or when G HUB can't be asked.
    /// </summary>
    public static LightingResult? HeldByAnotherApp()
    {
        if (GHub.AgentStarted() is null)
        {
            return null;
        }

        var top = Task.Run(() => GHubLighting.AskTopAsync(GHubLighting.AgentAddress, AskTimeout)).GetAwaiter().GetResult();
        return top.Integration is { } id && GHub.Integration(id) is { } holder && !GHubLighting.IsProgram(holder, Environment.ProcessPath)
            ? GHubLighting.HeldBy(holder)
            : null;
    }

    public Task ReleaseAsync(CancellationToken cancellation) => Task.Run(() =>
    {
        if (!Monitor.TryEnter(_lock, LockWait))
        {
            return;
        }

        try
        {
            if (_initialized)
            {
                _sdk!.Shutdown();
                _initialized = false;
            }
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }, cancellation);

    /// <summary>
    /// Restarts G HUB the way it starts at sign-in: closes its tray app, agent and window, then runs its own start-up
    /// entry again. Only on your request (self-check or phone). Returns what happened, for the screen.
    /// </summary>
    public async Task<(bool Ok, string Message)> RestartGHubAsync(CancellationToken cancellation = default)
    {
        var start = GHub.StartCommand();
        if (start is null)
        {
            return (false, "Couldn't find how G HUB starts (its tray app is missing). Start G HUB yourself.");
        }

        // Let go of the SDK first so G HUB isn't restarted under a live connection.
        await ReleaseAsync(cancellation).ConfigureAwait(false);

        var failed = new List<string>();
        foreach (var name in new[] { "lghub_system_tray", "lghub_agent", "lghub_gl", "lghub" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (name == "lghub" && process.MainWindowHandle != IntPtr.Zero && process.CloseMainWindow()
                            && process.WaitForExit(3000))
                        {
                            continue;
                        }

                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        if (!process.HasExitedSafe())
                        {
                            failed.Add(name);
                            _logger.LogWarning(e, "Couldn't close {Process}", name);
                        }
                    }
                }
            }
        }

        if (failed.Count > 0)
        {
            return (false, $"Windows didn't let PocketPC close {string.Join(", ", failed.Distinct())}. Quit G HUB from its tray icon and start it again.");
        }

        try
        {
            using var started = Process.Start(new ProcessStartInfo(start.Value.File, start.Value.Arguments) { UseShellExecute = false });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return (false, "G HUB was closed but didn't start again: " + e.Message + ". Start G HUB yourself.");
        }

        // The agent takes a few seconds to come up.
        for (var i = 0; i < 30 && GHub.AgentStarted() is null; i++)
        {
            await Task.Delay(500, cancellation).ConfigureAwait(false);
        }

        if (GHub.AgentStarted() is null)
        {
            return (false, "G HUB was restarted, but its agent hasn't started yet. Wait a little and check its tray icon.");
        }

        _refusedBy = null;
        await Task.Delay(TimeSpan.FromSeconds(3), cancellation).ConfigureAwait(false); // let it find the devices
        return (true, "G HUB restarted.");
    }

    public void Dispose()
    {
        if (!Monitor.TryEnter(_lock, LockWait))
        {
            return; // a G HUB call hangs: leave it; G HUB takes the lighting back when PocketPC exits
        }

        try
        {
            if (_initialized)
            {
                _sdk!.Shutdown();
                _initialized = false;
            }

            _sdk = null;
            if (_library != IntPtr.Zero)
            {
                NativeLibrary.Free(_library);
                _library = IntPtr.Zero;
            }
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }

    /// <summary>
    /// "Sent, not confirmed", with whatever on this PC is known to keep lights on despite the command.
    /// <paramref name="inCharge"/>: G HUB said PocketPC has the lights; else <paramref name="problem"/> says why
    /// that couldn't be checked.
    /// </summary>
    private static LightingResult Explain(bool inCharge, string? problem)
    {
        var reason = new StringBuilder(inCharge
            ? "G HUB gave PocketPC the Logitech lights (checked with G HUB), but Logitech's SDK can't report what they show."
            : NotConfirmed);
        if (!inCharge && problem is not null)
        {
            reason.Append(" PocketPC couldn't check which app G HUB gives the lights to (").Append(problem).Append(").");
        }

        string? fix = null;
        if (GHub.DynamicLightingInCharge())
        {
            reason.Append(" Windows Dynamic Lighting is on and drives your Logitech device (it's listed as a Dynamic Lighting device), so Windows may be in charge of its lights instead of G HUB.");
            fix = "If the lights stayed on: Windows Settings > Personalization > Dynamic Lighting, turn off \"Use Dynamic Lighting on my devices\" (or switch it off for the Logitech device), then restart G HUB.";
        }

        if (UsbDevices.IsPresent(UsbDevices.Logitech, G413TklSe))
        {
            reason.Append(" Your G413 TKL SE can't be controlled by G HUB, so its backlight stays on.");
            fix ??= "Turn the G413 TKL SE's backlight down with the keyboard's own brightness key.";
        }

        fix ??= "If the lights stayed on: " + RestartFix;
        return LightingResult.SentUnconfirmed(reason.ToString(), fix);
    }

    /// <summary>Loads G HUB's SDK once. Call with the lock held.</summary>
    private bool Load()
    {
        if (_sdk is not null)
        {
            return true;
        }

        if (_loadFailed)
        {
            return false;
        }

        var path = FindServer();
        if (path is null)
        {
            return false;
        }

        try
        {
            _library = NativeLibrary.Load(path);
            _sdk = new Sdk(
                Export<NoArguments>("LogiLedInit"),
                NativeLibrary.TryGetExport(_library, "LogiLedInitWithName", out var named)
                    ? Marshal.GetDelegateForFunctionPointer<InitWithName>(named)
                    : null,
                Export<OneInt>("LogiLedSetTargetDevice"),
                Export<ThreeInts>("LogiLedSetLighting"),
                Export<Shutdown>("LogiLedShutdown"));
            _logger.LogInformation("Logitech LED SDK loaded from {Path}", path);
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            _loadFailed = true; // don't retry every few seconds
            _logger.LogWarning(e, "Couldn't load Logitech's LED SDK from {Path}", path);
            if (_library != IntPtr.Zero)
            {
                NativeLibrary.Free(_library);
                _library = IntPtr.Zero;
            }

            return false;
        }
    }

    private T Export<T>(string name)
        where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    private sealed record Sdk(NoArguments Init, InitWithName? InitWithName, OneInt SetTargetDevice, ThreeInts SetLighting, Shutdown Shutdown);

    /// <summary>What PocketPC can see of G HUB without touching it: read-only.</summary>
    internal static class GHub
    {
        private static readonly object CacheLock = new();
        private static (long Length, DateTime WalTime, DateTime DbTime, bool? Value) _allowCache;

        /// <summary>When G HUB's agent (which serves the lighting SDK) started; null when it isn't running.</summary>
        public static DateTime? AgentStarted()
        {
            var processes = Process.GetProcessesByName("lghub_agent");
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        return process.StartTime;
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException)
                    {
                        return DateTime.MinValue; // running, start time hidden
                    }
                }

                return null;
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        /// <summary>
        /// G HUB's "Allow games &amp; applications to control illumination" (<c>allowLedSdk</c>) as last saved, or null
        /// when it can't be read. G HUB keeps its settings in an SQLite database in write-ahead mode, so the newest
        /// committed value is in <c>settings.db-wal</c> when that has one, else in <c>settings.db</c>.
        /// </summary>
        public static bool? AllowLedSdk(string? folder = null)
        {
            folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LGHUB");
            var db = Path.Combine(folder, "settings.db");
            var wal = db + "-wal";
            try
            {
                var walInfo = new FileInfo(wal);
                var dbInfo = new FileInfo(db);
                if (!dbInfo.Exists)
                {
                    return null;
                }

                var key = (walInfo.Exists ? walInfo.Length : -1, walInfo.Exists ? walInfo.LastWriteTimeUtc : DateTime.MinValue, dbInfo.LastWriteTimeUtc);
                lock (CacheLock)
                {
                    if (_allowCache.Length == key.Item1 && _allowCache.WalTime == key.Item2 && _allowCache.DbTime == key.Item3)
                    {
                        return _allowCache.Value;
                    }
                }

                var value = (walInfo.Exists ? LastInWal(ReadShared(wal)) : null) ?? LastIn(ReadShared(db));
                lock (CacheLock)
                {
                    _allowCache = (key.Item1, key.Item2, key.Item3, value);
                }

                return value;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>The newest committed <c>allowLedSdk</c> in an SQLite WAL file (only frames of the current WAL generation count).</summary>
        internal static bool? LastInWal(byte[] wal)
        {
            if (wal.Length < 32)
            {
                return null;
            }

            var magic = ReadBigEndian(wal, 0);
            if (magic is not (0x377F0682 or 0x377F0683))
            {
                return null;
            }

            var pageSize = (int)ReadBigEndian(wal, 8);
            if (pageSize is < 512 or > 65536)
            {
                return null;
            }

            uint salt1 = ReadBigEndian(wal, 16), salt2 = ReadBigEndian(wal, 20);
            bool? committed = null, pending = null;
            for (var frame = 32; frame + 24 + pageSize <= wal.Length; frame += 24 + pageSize)
            {
                if (ReadBigEndian(wal, frame + 8) != salt1 || ReadBigEndian(wal, frame + 12) != salt2)
                {
                    break; // left over from an older generation: everything after is stale
                }

                if (LastIn(wal.AsSpan(frame + 24, pageSize)) is { } value)
                {
                    pending = value;
                }

                if (ReadBigEndian(wal, frame + 4) != 0)
                {
                    committed = pending ?? committed; // a commit frame: everything up to here is saved
                }
            }

            return committed;
        }

        /// <summary>The last <c>"allowLedSdk": true|false</c> in a block of bytes, or null.</summary>
        internal static bool? LastIn(ReadOnlySpan<byte> data)
        {
            ReadOnlySpan<byte> name = "\"allowLedSdk\""u8;
            bool? last = null;
            var offset = 0;
            while (offset < data.Length)
            {
                var at = data[offset..].IndexOf(name);
                if (at < 0)
                {
                    break;
                }

                var i = offset + at + name.Length;
                while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)':')
                {
                    i++;
                }

                if (data[i..].StartsWith("true"u8))
                {
                    last = true;
                }
                else if (data[i..].StartsWith("false"u8))
                {
                    last = false;
                }

                offset = i;
            }

            return last;
        }

        /// <summary>
        /// Windows Dynamic Lighting is on and a Logitech device is exposed to it (a LampArray, through Logitech's
        /// Dynamic Lighting service): Windows may then drive that device's lights instead of G HUB. Not when Dynamic
        /// Lighting is switched off for every device it knows (each device's own <c>AmbientLightingEnabled</c> = 0
        /// under <c>Lighting\Devices</c>), as on the test PC, where G HUB showed another app had the lights instead.
        /// </summary>
        public static bool DynamicLightingInCharge()
        {
            using var lighting = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting");
            if (lighting?.GetValue("AmbientLightingEnabled") is not int enabled || enabled == 0)
            {
                return false;
            }

            using (var devices = lighting.OpenSubKey("Devices"))
            {
                var names = devices?.GetSubKeyNames() ?? [];
                if (names.Length > 0 && names.All(name =>
                {
                    using var device = devices!.OpenSubKey(name);
                    return device?.GetValue("AmbientLightingEnabled") is 0;
                }))
                {
                    return false;
                }
            }

            return UsbDevices.HasLampArray(UsbDevices.Logitech);
        }

        /// <summary>G HUB's record of an integration (an app using its SDKs), or null when there's none or it can't be read.</summary>
        public static GHubLighting.IntegrationInfo? Integration(string id, string? folder = null)
        {
            if (id.Length is 0 or > 64 || !id.All(char.IsAsciiLetterOrDigit))
            {
                return null; // an id is hex; anything else isn't used as a folder name
            }

            folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LGHUB");
            try
            {
                var file = Path.Combine(folder, "integrations_config", id, "config.json");
                return File.Exists(file) ? GHubLighting.ReadIntegration(Encoding.UTF8.GetString(ReadShared(file))) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>G HUB's own start-up entry (its tray app, which starts the agent), or null when not found.</summary>
        public static (string File, string Arguments)? StartCommand()
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var run = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (run?.GetValue("LGHUB") is string command && Split(command) is { } parsed && File.Exists(parsed.File))
                {
                    return parsed;
                }
            }

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var tray = Path.Combine(programFiles, "LGHUB", "system_tray", "lghub_system_tray.exe");
            if (File.Exists(tray))
            {
                return (tray, "--minimized");
            }

            var hub = Path.Combine(programFiles, "LGHUB", "lghub.exe");
            return File.Exists(hub) ? (hub, "--background") : null;
        }

        private static (string File, string Arguments)? Split(string command)
        {
            command = command.Trim();
            if (command.StartsWith('"'))
            {
                var end = command.IndexOf('"', 1);
                return end < 0 ? null : (command[1..end], command[(end + 1)..].Trim());
            }

            var space = command.IndexOf(' ', StringComparison.Ordinal);
            return space < 0 ? (command, string.Empty) : (command[..space], command[(space + 1)..].Trim());
        }

        private static byte[] ReadShared(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            return buffer;
        }

        private static uint ReadBigEndian(byte[] data, int offset) =>
            (uint)(data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3]);
    }
}

internal static class ProcessExtensions
{
    /// <summary><see cref="Process.HasExited"/> without throwing for processes PocketPC may not inspect.</summary>
    public static bool HasExitedSafe(this Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
