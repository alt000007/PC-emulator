using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Companion;

/// <summary>
/// Ctrl+Alt+Shift+P, registered for as long as PocketPC runs, on its own thread with its own message loop. A hung or
/// crashed tray window can't stop it, and it needs no window of PocketPC's to be focused. Pressing it raises
/// <see cref="Pressed"/> on a thread-pool thread (the companion runs the emergency stop). If another program owns the
/// combination, registering is tried again every 30 seconds.
/// <para>RegisterHotKey is not a keyboard hook: Windows only tells PocketPC about this one combination and every other
/// key goes where it always goes.</para>
/// </summary>
internal sealed class WindowsEmergencyHotkey : IDisposable
{
    public const string Text = "Ctrl+Alt+Shift+P";

    private const int HotkeyId = 0x5051;
    private const uint RetryMilliseconds = 30_000;

    private readonly ILogger _logger;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private volatile bool _registered;
    private bool _disposed;

    public WindowsEmergencyHotkey(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _thread = new Thread(Run) { IsBackground = true, Name = "PocketPC emergency hotkey" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
        {
            _logger.LogError("Emergency hotkey thread didn't start");
        }
    }

    /// <summary>Raised on a thread-pool thread each time the hotkey is pressed.</summary>
    public event EventHandler? Pressed;

    /// <summary>Raised when the registration changes (another program let go of the combination, or took it).</summary>
    public event EventHandler<bool>? RegisteredChanged;

    public bool Registered => _registered;

    /// <summary>
    /// Presses Ctrl+Alt+Shift+P through SendInput (the self-check and <c>--test-safety</c>: proves Windows delivers the
    /// hotkey). False when Windows refused the input (a locked or secure desktop).
    /// </summary>
    public static bool SimulatePress()
    {
        ushort[] keys = [VkControl, VkMenu, VkShift, (ushort)'P'];
        var inputs = new List<Input>();
        foreach (var key in keys)
        {
            inputs.Add(Key(key, up: false));
        }

        foreach (var key in keys.Reverse())
        {
            inputs.Add(Key(key, up: true));
        }

        var array = inputs.ToArray();
        return SendInput((uint)array.Length, array, Marshal.SizeOf<Input>()) == array.Length;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private void Run()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, PmNoRemove); // the message queue exists before anyone posts to it
            TryRegister();
            SetTimer(IntPtr.Zero, IntPtr.Zero, RetryMilliseconds, IntPtr.Zero);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Emergency hotkey: setting up failed");
        }
        finally
        {
            _ready.Set();
        }

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WmHotkey && (int)msg.wParam == HotkeyId)
            {
                _logger.LogWarning("{Hotkey} pressed: emergency stop", Text);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        Pressed?.Invoke(this, EventArgs.Empty);
                    }
                    catch (Exception e)
                    {
                        _logger.LogError(e, "Emergency stop failed");
                    }
                });
                continue;
            }

            if (msg.message == WmTimer && !_registered)
            {
                TryRegister();
                continue;
            }

            DispatchMessage(ref msg);
        }

        if (_registered)
        {
            UnregisterHotKey(IntPtr.Zero, HotkeyId);
            _registered = false;
        }
    }

    private void TryRegister()
    {
        var ok = RegisterHotKey(IntPtr.Zero, HotkeyId, ModControl | ModAlt | ModShift | ModNoRepeat, 'P');
        if (ok == _registered)
        {
            return;
        }

        _registered = ok;
        if (ok)
        {
            _logger.LogInformation("Emergency hotkey {Hotkey} registered", Text);
        }
        else
        {
            _logger.LogWarning("Emergency hotkey {Hotkey} is used by another program ({Error}); trying again every 30 s. " +
                "The tray menu's Emergency stop does the same.", Text, Marshal.GetLastWin32Error());
        }

        try
        {
            RegisteredChanged?.Invoke(this, ok);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "RegisteredChanged handler failed");
        }
    }

    private static Input Key(ushort vk, bool up) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion { Keyboard = new KeybdInput { Vk = vk, Flags = up ? KeyEventFKeyUp : 0 } },
    };

    // ---- Win32 ----

    private const uint WmQuit = 0x0012;
    private const uint WmTimer = 0x0113;
    private const uint WmHotkey = 0x0312;
    private const uint PmNoRemove = 0;
    private const uint ModAlt = 0x1;
    private const uint ModControl = 0x2;
    private const uint ModShift = 0x4;
    private const uint ModNoRepeat = 0x4000;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x2;
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeybdInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeybdInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg msg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint elapse, IntPtr timerProc);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint SendInput(uint count, Input[] inputs, int size);
}
