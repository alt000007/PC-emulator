using System.Runtime.InteropServices;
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
/// <item>Switching off: <c>LogiLedInit</c>, then all devices black. G HUB shows that while PocketPC holds the SDK.</item>
/// <item>Handing back: <c>LogiLedShutdown</c>, and G HUB shows your own lighting again (it does the same if PocketPC
/// quits or crashes). G HUB's "Allow games &amp; applications to control illumination" must be on.</item>
/// </list>
/// The SDK is only loaded when privacy mode switches the lighting off (or for <c>--test-lights</c>), never at start-up.
/// </summary>
internal sealed class WindowsLogitechLighting : ILightingApp, IDisposable
{
    private const string ServerKey = @"SOFTWARE\Classes\CLSID\{a6519e67-7632-4375-afdf-caa889744403}\ServerBinary";

    /// <summary>LOGI_DEVICETYPE_ALL: single-colour, RGB and per-key RGB devices.</summary>
    private const int AllDevices = 0x7;

    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(2);

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private IntPtr _library;
    private Sdk? _sdk;
    private bool _initialized;
    private bool _loadFailed;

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

    public Task<bool> TurnOffAsync(CancellationToken cancellation) => Task.Run(() =>
    {
        // If G HUB ever hangs a call, later rounds give up instead of queuing up behind it.
        if (!Monitor.TryEnter(_lock, LockWait))
        {
            return false;
        }

        try
        {
            if (!Load())
            {
                return false;
            }

            if (!_initialized)
            {
                _initialized = _sdk!.InitWithName is { } named ? named("PocketPC") : _sdk.Init();
                if (!_initialized)
                {
                    _logger.LogInformation("Logitech G HUB refused lighting control (is \"Allow games & applications to control illumination\" on?)");
                    return false;
                }
            }

            _sdk!.SetTargetDevice(AllDevices);
            return _sdk.SetLighting(0, 0, 0);
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }, cancellation);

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
}
