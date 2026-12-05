using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Companion;

/// <summary>
/// Privacy mode's Windows parts:
/// <list type="bullet">
/// <item><b>Cover windows</b> for monitors without DDC/CI: black, always on top, click-through, never activated,
/// and excluded from screen capture (<c>SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)</c>, Windows 10 2004+), so
/// screenshots, OBS and other capture tools still see the real desktop. If Windows refuses the exclusion, the window
/// is destroyed instead of shown: a cover that screenshots can see would break automation.</item>
/// <item>A <b>power request</b> (display required + system required) so Windows doesn't blank the signal, start the
/// screensaver or lock screen, or sleep. It shows up in <c>powercfg /requests</c> as "PocketPC privacy mode".</item>
/// <item>The <b>exit hotkey</b> (Ctrl+Alt+Shift+P), registered only while privacy mode is on.</item>
/// <item><b>Gamma ramps</b> (software dimming): each monitor's colour lookup table, read and written through GDI
/// (<c>GetDeviceGammaRamp</c>/<c>SetDeviceGammaRamp</c>). The graphics card applies it on the way to the cable, after
/// the desktop is composed, so screen capture (Sunshine, OBS, screenshots) still sees the normal desktop. Windows
/// refuses ramps that stray too far from normal, so how dark it gets depends on the PC; the controller finds out by
/// trying and reading back.</item>
/// </list>
/// The windows live on their own thread with its own message loop, separate from the tray UI.
/// </summary>
internal sealed class WindowsPrivacyBackend : IPrivacyBackend, IDisposable
{
    private const string ClassName = "PocketPC.PrivacyCover";
    private const int HotkeyId = 0x5050;

    // Just under fully opaque: looks black, but Chromium-based apps (Chrome, Edge, Electron) don't count a
    // not-quite-opaque layered window as covering them, so they keep drawing and screenshots of them stay live.
    private const byte CoverAlpha = 254;

    private readonly ILogger _logger;
    private readonly Thread _thread;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly object _activeLock = new();

    // Only touched on the cover thread.
    private readonly Dictionary<string, (IntPtr Hwnd, CoverArea Area)> _covers = new(StringComparer.Ordinal);
    private readonly WndProc _wndProc;
    private readonly WinEventProc _foregroundProc;
    private IntPtr _foregroundHook;
    private bool _classRegistered;

    private uint _threadId;
    private IntPtr _powerRequest;
    private IntPtr _reason;
    private bool _active;
    private bool _disposed;

    public WindowsPrivacyBackend(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        CoverSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
        _wndProc = CoverWndProc;
        _foregroundProc = OnForegroundChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = "PocketPC privacy covers" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
        {
            _logger.LogError("Privacy cover thread didn't start");
        }
    }

    public event EventHandler? ExitHotkeyPressed;

    public bool CoverSupported { get; }

    public string ExitHotkey => "Ctrl+Alt+Shift+P";

    /// <summary>Whether the exit hotkey is registered right now (another program may own the combination).</summary>
    public bool HotkeyRegistered { get; private set; }

    public IReadOnlyList<string> ShowCovers(IReadOnlyList<CoverArea> areas)
    {
        if (!CoverSupported)
        {
            return areas.Select(a => a.MonitorId).ToList();
        }

        try
        {
            return Invoke(() => ShowCoversOnThread(areas));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Couldn't show privacy covers");
            return areas.Select(a => a.MonitorId).ToList();
        }
    }

    public void HideCovers()
    {
        try
        {
            Invoke(() =>
            {
                foreach (var (hwnd, _) in _covers.Values)
                {
                    DestroyWindow(hwnd);
                }

                _covers.Clear();
                Unhook();
                return true;
            });
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Couldn't hide privacy covers");
        }
    }

    public void SetActive(bool active)
    {
        lock (_activeLock)
        {
            if (active == _active || _disposed)
            {
                return;
            }

            _active = active;
            SetPowerRequest(active);
            try
            {
                // The hotkey belongs to the cover thread (WM_HOTKEY arrives in its message queue).
                if (active)
                {
                    HotkeyRegistered = Invoke(() => RegisterHotKey(IntPtr.Zero, HotkeyId, ModControl | ModAlt | ModShift | ModNoRepeat, 'P'));
                    if (!HotkeyRegistered)
                    {
                        _logger.LogWarning("Privacy mode: {Hotkey} is used by another program; end privacy mode from the phone or the tray", ExitHotkey);
                    }
                }
                else
                {
                    Invoke(() => UnregisterHotKey(IntPtr.Zero, HotkeyId));
                    HotkeyRegistered = false;
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Privacy mode: exit hotkey");
            }
        }
    }

    public bool GammaSupported => true;

    public ushort[]? ReadGamma(string gdiDevice) => WithDisplayDc(gdiDevice, "read", dc =>
    {
        var ramp = new ushort[GammaRamp.Length];
        return GetDeviceGammaRamp(dc, ramp) ? ramp : null;
    });

    public bool WriteGamma(string gdiDevice, ushort[] ramp) =>
        ramp.Length == GammaRamp.Length && WithDisplayDc(gdiDevice, "write", dc => SetDeviceGammaRamp(dc, ramp));

    /// <summary>What Windows says about each cover window (diagnostics and the CI check).</summary>
    public IReadOnlyList<object> DescribeCovers() => Invoke(() => _covers.Select(c =>
    {
        GetWindowRect(c.Value.Hwnd, out var rect);
        GetWindowDisplayAffinity(c.Value.Hwnd, out var affinity);
        GetLayeredWindowAttributes(c.Value.Hwnd, out _, out var alpha, out _);
        var exStyle = (long)GetWindowLongPtr(c.Value.Hwnd, GwlExStyle);
        return (object)new
        {
            monitor = c.Key,
            visible = IsWindowVisible(c.Value.Hwnd),
            rect = new { rect.Left, rect.Top, rect.Right, rect.Bottom },
            excludedFromCapture = affinity == WdaExcludeFromCapture,
            alpha,
            clickThrough = (exStyle & (WsExLayered | WsExTransparent)) == (WsExLayered | WsExTransparent),
            neverActivated = (exStyle & WsExNoActivate) != 0,
            topmost = (exStyle & WsExTopmost) != 0,
        };
    }).ToList());

    public void Dispose()
    {
        lock (_activeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            SetPowerRequest(false);
            if (_powerRequest != IntPtr.Zero)
            {
                CloseHandle(_powerRequest);
                _powerRequest = IntPtr.Zero;
            }

            if (_reason != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_reason);
                _reason = IntPtr.Zero;
            }
        }

        HideCovers();
        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    // ---- Cover thread ----

    private void Run()
    {
        try
        {
            // Monitor rectangles are physical pixels; windows on this thread use them as they are.
            SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, PmNoRemove); // creates the message queue before anyone posts to it
        }
        finally
        {
            _ready.Set();
        }

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.hwnd == IntPtr.Zero && msg.message == WmAppWork)
            {
                while (_work.TryDequeue(out var action))
                {
                    action();
                }

                continue;
            }

            if (msg.hwnd == IntPtr.Zero && msg.message == WmHotkey && (int)msg.wParam == HotkeyId)
            {
                ThreadPool.QueueUserWorkItem(_ => ExitHotkeyPressed?.Invoke(this, EventArgs.Empty));
                continue;
            }

            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        foreach (var (hwnd, _) in _covers.Values)
        {
            DestroyWindow(hwnd);
        }

        _covers.Clear();
        Unhook();
    }

    /// <summary>Runs on the cover thread and waits for the result.</summary>
    private T Invoke<T>(Func<T> action)
    {
        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
        {
            return action();
        }

        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            try
            {
                done.SetResult(action());
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });

        if (_threadId == 0 || !PostThreadMessage(_threadId, WmAppWork, IntPtr.Zero, IntPtr.Zero))
        {
            throw new InvalidOperationException("The privacy cover thread isn't running");
        }

        if (!done.Task.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("The privacy cover thread didn't answer");
        }

        return done.Task.GetAwaiter().GetResult();
    }

    private List<string> ShowCoversOnThread(IReadOnlyList<CoverArea> areas)
    {
        EnsureClass();
        var wanted = areas.ToDictionary(a => a.MonitorId, StringComparer.Ordinal);
        foreach (var id in _covers.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
        {
            DestroyWindow(_covers[id].Hwnd);
            _covers.Remove(id);
        }

        var failed = new List<string>();
        foreach (var area in areas)
        {
            if (_covers.TryGetValue(area.MonitorId, out var existing))
            {
                _covers[area.MonitorId] = (existing.Hwnd, area); // moved or resized: placed again below
                continue;
            }

            var hwnd = CreateWindowEx(
                WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopmost,
                ClassName,
                "PocketPC privacy mode",
                WsPopup,
                area.Left,
                area.Top,
                area.Width,
                area.Height,
                IntPtr.Zero,
                IntPtr.Zero,
                GetModuleHandle(null),
                IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                _logger.LogError("Privacy cover: CreateWindowEx failed (error {Error})", Marshal.GetLastWin32Error());
                failed.Add(area.MonitorId);
                continue;
            }

            SetLayeredWindowAttributes(hwnd, 0, CoverAlpha, LwaAlpha);
            if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
            {
                // Never show a cover that screen capture would see.
                _logger.LogError("Privacy cover: Windows refused to hide it from capture (error {Error})", Marshal.GetLastWin32Error());
                DestroyWindow(hwnd);
                failed.Add(area.MonitorId);
                continue;
            }

            ShowWindow(hwnd, SwShowNoActivate);
            _covers[area.MonitorId] = (hwnd, area);
        }

        RaiseAll();
        if (_covers.Count > 0 && _foregroundHook == IntPtr.Zero)
        {
            // Event-driven, no polling: whenever another window comes to the front, put the covers back on top.
            _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _foregroundProc, 0, 0, WinEventOutOfContext);
        }
        else if (_covers.Count == 0)
        {
            Unhook();
        }

        return failed;
    }

    private void RaiseAll()
    {
        foreach (var (hwnd, area) in _covers.Values)
        {
            SetWindowPos(hwnd, HwndTopmost, area.Left, area.Top, area.Width, area.Height, SwpNoActivate | SwpShowWindow | SwpNoOwnerZOrder);
        }
    }

    private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time) => RaiseAll();

    private void Unhook()
    {
        if (_foregroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
    }

    private void EnsureClass()
    {
        if (_classRegistered)
        {
            return;
        }

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            hbrBackground = GetStockObject(BlackBrush),
            lpszClassName = ClassName,
        };
        if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
        {
            throw new InvalidOperationException($"RegisterClassEx failed ({Marshal.GetLastWin32Error()})");
        }

        _classRegistered = true;
    }

    private IntPtr CoverWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) => msg switch
    {
        WmNcHitTest => HtTransparent,     // clicks go to the windows underneath
        WmMouseActivate => MaNoActivate,  // never takes focus
        WmDpiChanged => IntPtr.Zero,      // keep the exact pixel area (RaiseAll places it)
        WmClose => IntPtr.Zero,           // only PocketPC closes it
        _ => DefWindowProc(hwnd, msg, wParam, lParam),
    };

    // ---- Gamma ----

    /// <summary>Runs <paramref name="use"/> with a device context for one display (e.g. <c>\\.\DISPLAY1</c>, from <see cref="PocketPC.Core.Remote.Display.MonitorScan.GdiDevice"/>).</summary>
    private T? WithDisplayDc<T>(string gdiDevice, string what, Func<IntPtr, T> use)
    {
        if (string.IsNullOrEmpty(gdiDevice))
        {
            return default;
        }

        var dc = CreateDC(gdiDevice, null, null, IntPtr.Zero);
        if (dc == IntPtr.Zero)
        {
            _logger.LogDebug("Gamma {What}: no device context for {Device} (error {Error})", what, gdiDevice, Marshal.GetLastWin32Error());
            return default;
        }

        try
        {
            return use(dc);
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    // ---- Power request ----

    private void SetPowerRequest(bool on)
    {
        if (on && _powerRequest == IntPtr.Zero)
        {
            _reason = Marshal.StringToHGlobalUni("PocketPC privacy mode: keeps the screens' signal on while they are hidden");
            var context = new REASON_CONTEXT { Version = PowerRequestContextVersion, Flags = PowerRequestContextSimpleString, SimpleReasonString = _reason };
            _powerRequest = PowerCreateRequest(ref context);
            if (_powerRequest == InvalidHandle || _powerRequest == IntPtr.Zero)
            {
                _logger.LogError("Privacy mode: PowerCreateRequest failed ({Error})", Marshal.GetLastWin32Error());
                _powerRequest = IntPtr.Zero;
                return;
            }
        }

        if (_powerRequest == IntPtr.Zero)
        {
            return;
        }

        foreach (var type in new[] { PowerRequestDisplayRequired, PowerRequestSystemRequired })
        {
            var ok = on ? PowerSetRequest(_powerRequest, type) : PowerClearRequest(_powerRequest, type);
            if (!ok && on)
            {
                _logger.LogError("Privacy mode: PowerSetRequest({Type}) failed ({Error})", type, Marshal.GetLastWin32Error());
            }
        }
    }

    // ---- Win32 ----

    private const uint WmQuit = 0x0012;
    private const uint WmClose = 0x0010;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmMouseActivate = 0x0021;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmHotkey = 0x0312;
    private const uint WmAppWork = 0x8000 + 17;
    private const uint PmNoRemove = 0;
    private static readonly IntPtr HtTransparent = -1;
    private static readonly IntPtr MaNoActivate = 3;
    private static readonly IntPtr HwndTopmost = -1;
    private static readonly IntPtr InvalidHandle = -1;
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = -4;

    private const uint WsPopup = 0x80000000;
    private const uint WsExTopmost = 0x00000008;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;
    private const uint LwaAlpha = 0x2;
    private const uint WdaExcludeFromCapture = 0x11;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const int BlackBrush = 4;
    private const int ErrorClassAlreadyExists = 1410;
    private const uint EventSystemForeground = 0x0003;
    private const uint WinEventOutOfContext = 0;

    private const uint ModAlt = 0x1;
    private const uint ModControl = 0x2;
    private const uint ModShift = 0x4;
    private const uint ModNoRepeat = 0x4000;

    private const uint PowerRequestContextVersion = 0;
    private const uint PowerRequestContextSimpleString = 0x1;
    private const int PowerRequestDisplayRequired = 0;
    private const int PowerRequestSystemRequired = 1;

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary>REASON_CONTEXT with the "simple string" member; padded to the full union size (32 bytes on x64).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct REASON_CONTEXT
    {
        public uint Version;
        public uint Flags;
        public IntPtr SimpleReasonString;
        public IntPtr Unused1;
        public IntPtr Unused2;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint colorKey, out byte alpha, out uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int obj);

    [DllImport("gdi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateDCW")]
    private static extern IntPtr CreateDC(string driver, string? device, string? output, IntPtr initData);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);

    [DllImport("gdi32.dll")]
    private static extern bool SetDeviceGammaRamp(IntPtr dc, [In] ushort[] ramp);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr request, int type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
