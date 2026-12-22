using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Companion;

/// <summary>
/// The PC's own mouse and keyboard, read through Raw Input while a phone streams. Raw Input is passive: Windows sends
/// PocketPC a copy of the input (<c>RIDEV_INPUTSINK</c>, so no window needs focus) and still delivers every key and
/// movement where it always goes. No hook, no ClipCursor, no BlockInput, nothing captured or delayed.
/// <list type="bullet">
/// <item>Input with a device handle is the person at the PC (mouse, touchpad, keyboard): <see cref="RealInput"/>.</item>
/// <item>Input without one was simulated (Sunshine playing the phone's input, or another program): only its time is
/// noted, to spot simulated buttons left held with nothing sent.</item>
/// <item>Letting go is done with SendInput key-ups and button-ups, only for what reads as held and isn't held by the
/// person's own hands.</item>
/// </list>
/// Registered only while watching; when PocketPC stops, Windows drops the registration with the window.
/// </summary>
internal sealed class WindowsLocalInput : ILocalInput
{
    private const string ClassName = "PocketPC.LocalInput";
    private static readonly long ThrottleTicks = Stopwatch.Frequency / 4; // RealInput at most 4 times a second

    private static readonly (string Name, int Vk, uint Up, uint Data)[] Buttons =
    [
        ("left button", 0x01, MouseEventFLeftUp, 0),
        ("right button", 0x02, MouseEventFRightUp, 0),
        ("middle button", 0x04, MouseEventFMiddleUp, 0),
        ("back button", 0x05, MouseEventFXUp, 1),
        ("forward button", 0x06, MouseEventFXUp, 2),
    ];

    // Modifiers that can be left held. Ctrl/Alt/Shift are let go of by the person's own key press too.
    private static readonly (string Name, int Vk, bool Extended)[] Modifiers =
    [
        ("left Shift", 0xA0, false),
        ("right Shift", 0xA1, false),
        ("left Ctrl", 0xA2, false),
        ("right Ctrl", 0xA3, true),
        ("left Alt", 0xA4, false),
        ("right Alt", 0xA5, true),
        ("left Windows key", 0x5B, true),
        ("right Windows key", 0x5C, true),
    ];

    private readonly ILogger _logger;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly WndProc _wndProc;
    private readonly object _lock = new();

    // Held by the person's own hands, by virtual key (generic left/right codes as in Modifiers and Buttons).
    private readonly HashSet<int> _physical = [];
    private uint _threadId;
    private IntPtr _hwnd;
    private bool _watching;
    private bool _wantWatching;
    private long _lastSimulated;
    private long _lastRaised;
    private int _simulatedSeen;
    private int _realSeen;
    private bool _disposed;

    public WindowsLocalInput(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _wndProc = WindowProc;
        _thread = new Thread(Run) { IsBackground = true, Name = "PocketPC local input" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
        {
            _logger.LogError("Local input thread didn't start");
        }
    }

    public event EventHandler? RealInput;

    public bool Watching
    {
        get
        {
            lock (_lock)
            {
                return _watching;
            }
        }
    }

    public TimeSpan? SimulatedHeldQuietFor
    {
        get
        {
            if (Held(includeModifiers: true, simulatedOnly: true).Count == 0)
            {
                return null;
            }

            long last;
            lock (_lock)
            {
                last = _lastSimulated;
            }

            return last == 0 ? TimeSpan.MaxValue : Stopwatch.GetElapsedTime(last);
        }
    }

    public void SetWatching(bool on)
    {
        lock (_lock)
        {
            if (_wantWatching == on || _disposed)
            {
                return;
            }

            _wantWatching = on;
        }

        PostThreadMessage(_threadId, WmAppWatch, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Raw Input events without a device behind them seen so far (<c>--test-safety</c>).</summary>
    internal int SimulatedSeen => Volatile.Read(ref _simulatedSeen);

    /// <summary>Raw Input events from a real mouse or keyboard seen so far (<c>--test-safety</c>).</summary>
    internal int RealSeen => Volatile.Read(ref _realSeen);

    /// <summary>Whether Windows reads this virtual key or mouse button as held right now.</summary>
    internal static bool IsHeld(int vk) => IsDown(vk);

    public IReadOnlyList<string> ReleaseSimulated() => Release(Held(includeModifiers: true, simulatedOnly: true));

    public IReadOnlyList<string> ReleaseForEmergency()
    {
        // Every mouse button that reads as held, and the Windows keys; Ctrl, Alt and Shift belong to the person
        // pressing the hotkey right now, and letting go of them clears them.
        var held = Held(includeModifiers: false, simulatedOnly: false);
        held.AddRange(Modifiers.Where(m => m.Vk is 0x5B or 0x5C && IsDown(m.Vk)).Select(m => (m.Name, m.Vk, Mouse: false)));
        return Release(held);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private List<(string Name, int Vk, bool Mouse)> Held(bool includeModifiers, bool simulatedOnly)
    {
        HashSet<int> physical;
        lock (_lock)
        {
            physical = [.. _physical];
        }

        var held = Buttons.Where(b => IsDown(b.Vk) && !(simulatedOnly && physical.Contains(b.Vk))).Select(b => (b.Name, b.Vk, Mouse: true)).ToList();
        if (includeModifiers)
        {
            held.AddRange(Modifiers.Where(m => IsDown(m.Vk) && !(simulatedOnly && physical.Contains(m.Vk))).Select(m => (m.Name, m.Vk, Mouse: false)));
        }

        return held;
    }

    private List<string> Release(List<(string Name, int Vk, bool Mouse)> held)
    {
        if (held.Count == 0)
        {
            return [];
        }

        var inputs = new List<WindowsEmergencyHotkey.Input>();
        foreach (var (_, vk, mouse) in held)
        {
            if (mouse)
            {
                var button = Buttons.First(b => b.Vk == vk);
                inputs.Add(new WindowsEmergencyHotkey.Input
                {
                    Type = InputMouse,
                    Union = new WindowsEmergencyHotkey.InputUnion { Mouse = new WindowsEmergencyHotkey.MouseInput { Flags = button.Up, MouseData = button.Data } },
                });
            }
            else
            {
                var modifier = Modifiers.First(m => m.Vk == vk);
                inputs.Add(new WindowsEmergencyHotkey.Input
                {
                    Type = InputKeyboard,
                    Union = new WindowsEmergencyHotkey.InputUnion
                    {
                        Keyboard = new WindowsEmergencyHotkey.KeybdInput
                        {
                            Vk = (ushort)vk,
                            Flags = KeyEventFKeyUp | (modifier.Extended ? KeyEventFExtendedKey : 0),
                        },
                    },
                });
            }
        }

        var array = inputs.ToArray();
        var sent = WindowsEmergencyHotkey.SendInput((uint)array.Length, array, Marshal.SizeOf<WindowsEmergencyHotkey.Input>());
        if (sent != array.Length)
        {
            _logger.LogWarning("Letting go of held input: Windows took {Sent} of {Count} ({Error})", sent, array.Length, Marshal.GetLastWin32Error());
        }

        return held.Select(h => h.Name).ToList();
    }

    private void Run()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, PmNoRemove);
            var wc = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                Instance = GetModuleHandle(null),
                ClassName = ClassName,
            };
            RegisterClassEx(ref wc);
            _hwnd = CreateWindowEx(0, ClassName, "", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, wc.Instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                _logger.LogError("Local input: no window ({Error})", Marshal.GetLastWin32Error());
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Local input: setting up failed");
        }
        finally
        {
            _ready.Set();
        }

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.Hwnd == IntPtr.Zero && msg.Message == WmAppWatch)
            {
                ApplyWatching();
                continue;
            }

            DispatchMessage(ref msg);
        }

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd); // also ends the Raw Input registration
        }
    }

    private void ApplyWatching()
    {
        bool want;
        lock (_lock)
        {
            want = _wantWatching && !_disposed;
            if (want == _watching)
            {
                return;
            }
        }

        var devices = new RawInputDevice[]
        {
            new() { UsagePage = 1, Usage = 2, Flags = want ? RidevInputSink : RidevRemove, Target = want ? _hwnd : IntPtr.Zero }, // mouse
            new() { UsagePage = 1, Usage = 6, Flags = want ? RidevInputSink : RidevRemove, Target = want ? _hwnd : IntPtr.Zero }, // keyboard
        };
        if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>()))
        {
            _logger.LogWarning("Local input: Raw Input {What} failed ({Error})", want ? "registration" : "removal", Marshal.GetLastWin32Error());
            if (want)
            {
                return;
            }
        }

        lock (_lock)
        {
            _watching = want;
            if (!want)
            {
                _physical.Clear();
            }
        }

        _logger.LogInformation("Local input: {State}", want ? "watching the real mouse and keyboard (a phone streams)" : "stopped watching");
    }

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WmInput)
        {
            try
            {
                OnRawInput(lParam);
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Local input: reading Raw Input failed");
            }
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void OnRawInput(IntPtr handle)
    {
        var headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        uint size = 0;
        GetRawInputData(handle, RidInput, IntPtr.Zero, ref size, headerSize);
        if (size == 0 || size > 1024)
        {
            return;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(handle, RidInput, buffer, ref size, headerSize) != size)
            {
                return;
            }

            var header = Marshal.PtrToStructure<RawInputHeader>(buffer);
            var data = buffer + (int)headerSize;
            if (header.Device == IntPtr.Zero)
            {
                // No device behind it: simulated input.
                Interlocked.Increment(ref _simulatedSeen);
                lock (_lock)
                {
                    _lastSimulated = Stopwatch.GetTimestamp();
                }

                return;
            }

            Interlocked.Increment(ref _realSeen);

            if (header.Type == RimTypeMouse)
            {
                var flags = (ushort)Marshal.ReadInt16(data, 4); // RAWMOUSE.usButtonFlags
                lock (_lock)
                {
                    Track(flags, 0x0001, 0x0002, 0x01);
                    Track(flags, 0x0004, 0x0008, 0x02);
                    Track(flags, 0x0010, 0x0020, 0x04);
                    Track(flags, 0x0040, 0x0080, 0x05);
                    Track(flags, 0x0100, 0x0200, 0x06);
                }
            }
            else if (header.Type == RimTypeKeyboard)
            {
                var makeCode = (ushort)Marshal.ReadInt16(data, 0);
                var keyFlags = (ushort)Marshal.ReadInt16(data, 2);
                var vk = (ushort)Marshal.ReadInt16(data, 6);
                var e0 = (keyFlags & RiKeyE0) != 0;
                var specific = vk switch
                {
                    0x10 => makeCode == 0x36 ? 0xA1 : 0xA0,
                    0x11 => e0 ? 0xA3 : 0xA2,
                    0x12 => e0 ? 0xA5 : 0xA4,
                    _ => vk,
                };
                lock (_lock)
                {
                    if ((keyFlags & RiKeyBreak) != 0)
                    {
                        _physical.Remove(specific);
                    }
                    else
                    {
                        _physical.Add(specific);
                    }
                }
            }

            var now = Stopwatch.GetTimestamp();
            lock (_lock)
            {
                if (now - _lastRaised < ThrottleTicks)
                {
                    return;
                }

                _lastRaised = now;
            }

            ThreadPool.QueueUserWorkItem(_ => RealInput?.Invoke(this, EventArgs.Empty));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void Track(ushort flags, ushort down, ushort up, int vk)
    {
        if ((flags & down) != 0)
        {
            _physical.Add(vk);
        }

        if ((flags & up) != 0)
        {
            _physical.Remove(vk);
        }
    }

    // ---- Win32 ----

    private const uint WmQuit = 0x0012;
    private const uint WmInput = 0x00FF;
    private const uint WmAppWatch = 0x8000 + 23;
    private const uint PmNoRemove = 0;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;
    private const ushort RiKeyBreak = 0x1;
    private const ushort RiKeyE0 = 0x2;
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFExtendedKey = 0x1;
    private const uint KeyEventFKeyUp = 0x2;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFMiddleUp = 0x0040;
    private const uint MouseEventFXUp = 0x0100;
    private static readonly IntPtr HwndMessage = -3;

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClsExtra;
        public int WndExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr IconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WndClassEx wc);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
