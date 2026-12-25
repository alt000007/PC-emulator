using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Companion;

/// <summary>
/// The touchpad's mouse and keyboard on Windows: SendInput, as a real mouse and keyboard would. Input sent this way
/// carries no device, so the safety rules never take it for the person at the PC.
/// <para>
/// Windows drops input sent into a window that runs as administrator when PocketPC doesn't (User Interface Privilege
/// Isolation), without an error. <see cref="Probe"/> finds that out beforehand by comparing the window's integrity
/// level with ours, and spots the secure desktop (UAC prompt, lock screen, Ctrl+Alt+Del screen), where no program's
/// input goes. Streaming through Sunshine isn't affected: Sunshine runs as a Windows service.
/// </para>
/// </summary>
internal sealed class WindowsInputInjector : IInputInjector
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseHWheel = 0x1000;
    private const uint MouseAbsolute = 0x8000;
    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;
    private const uint KeyUnicode = 0x0004;
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevelClass = 25;
    private const int ErrorAccessDenied = 5;

    private readonly ILogger _logger;
    private readonly int _ownIntegrity;

    public WindowsInputInjector(ILogger logger)
    {
        _logger = logger;
        _ownIntegrity = IntegrityOf(GetCurrentProcess(), out _) ?? 0x2000;
        Elevated = _ownIntegrity >= 0x3000;
        _logger.LogInformation("Touchpad input: PocketPC runs {Level}", Elevated ? "as administrator" : "as a normal user");
    }

    public bool Elevated { get; }

    public ScreenSize Screen => new(Math.Max(1, GetSystemMetrics(0)), Math.Max(1, GetSystemMetrics(1)));

    /// <summary>Whether the virtual gamepad driver Sunshine needs for the on-screen controller is installed.</summary>
    public static string GamepadDriverState()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ViGEmBus");
            return key is null ? "missing" : "installed";
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return "unknown";
        }
    }

    public InputProbe Probe()
    {
        // UAC prompt, lock screen, Ctrl+Alt+Del screen: a normal program can't even open that desktop.
        var desktop = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desktop == IntPtr.Zero)
        {
            return new InputProbe("secure_desktop", null);
        }

        try
        {
            var name = new StringBuilder(64);
            if (GetUserObjectInformation(desktop, UoiName, name, name.Capacity * 2, out _) && !string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase))
            {
                return new InputProbe("secure_desktop", null);
            }
        }
        finally
        {
            CloseDesktop(desktop);
        }

        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || Elevated)
        {
            return InputProbe.Clear;
        }

        GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId == Environment.ProcessId)
        {
            return InputProbe.Clear;
        }

        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        int? integrity;
        if (process == IntPtr.Zero)
        {
            // Not even allowed to ask: a protected or administrator process.
            integrity = Marshal.GetLastWin32Error() == ErrorAccessDenied ? 0x3000 : null;
        }
        else
        {
            try
            {
                integrity = IntegrityOf(process, out var denied) ?? (denied ? 0x3000 : null);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        return integrity is { } level && level > _ownIntegrity
            ? new InputProbe("admin_window", Title(window))
            : InputProbe.Clear;
    }

    public bool Move(int dx, int dy) => Send(Mouse(MouseMove, dx, dy, 0));

    /// <summary>Exactly this many pixels: a mouse move would go through Windows' mouse speed and acceleration.</summary>
    public bool Nudge(int dx, int dy) => GetCursorPos(out var at) && SetCursorPos(at.X + dx, at.Y + dy);

    public KeyStroke? KeyFor(char character)
    {
        // The layout of the window in front: that's who gets the key.
        var layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        var found = VkKeyScanEx(character, layout);
        if (found == -1)
        {
            return null;
        }

        var modifiers = (found >> 8) & 0xFF;
        return (modifiers & ~0x07) != 0
            ? null
            : new KeyStroke((ushort)(found & 0xFF), (modifiers & 1) != 0, (modifiers & 6) == 6);
    }

    public bool MoveTo(double x, double y) =>
        Send(Mouse(MouseMove | MouseAbsolute, (int)Math.Round(Math.Clamp(x, 0, 1) * 65535), (int)Math.Round(Math.Clamp(y, 0, 1) * 65535), 0));

    public bool Button(PointerButton button, bool down)
    {
        var flags = button switch
        {
            PointerButton.Left => down ? MouseLeftDown : MouseLeftUp,
            PointerButton.Right => down ? MouseRightDown : MouseRightUp,
            _ => down ? MouseMiddleDown : MouseMiddleUp,
        };
        return Send(Mouse(flags, 0, 0, 0));
    }

    public bool Wheel(int vertical, int horizontal)
    {
        var inputs = new List<WindowsEmergencyHotkey.Input>();
        if (vertical != 0)
        {
            inputs.Add(Mouse(MouseWheel, 0, 0, unchecked((uint)vertical)));
        }

        if (horizontal != 0)
        {
            inputs.Add(Mouse(MouseHWheel, 0, 0, unchecked((uint)horizontal)));
        }

        return inputs.Count == 0 || Send([.. inputs]);
    }

    public bool Key(ushort virtualKey, bool down)
    {
        var flags = (down ? 0 : KeyUp) | (KeyCombos.IsExtended(virtualKey) ? KeyExtended : 0);
        return Send(Keyboard(virtualKey, (ushort)MapVirtualKey(virtualKey, 0), flags));
    }

    public bool Text(string text)
    {
        var inputs = new List<WindowsEmergencyHotkey.Input>(text.Length * 2);
        foreach (var unit in text)
        {
            inputs.Add(Keyboard(0, unit, KeyUnicode));
            inputs.Add(Keyboard(0, unit, KeyUnicode | KeyUp));
        }

        return Send([.. inputs]);
    }

    private static WindowsEmergencyHotkey.Input Mouse(uint flags, int dx, int dy, uint data) => new()
    {
        Type = InputMouse,
        Union = new WindowsEmergencyHotkey.InputUnion
        {
            Mouse = new WindowsEmergencyHotkey.MouseInput { Dx = dx, Dy = dy, MouseData = data, Flags = flags },
        },
    };

    private static WindowsEmergencyHotkey.Input Keyboard(ushort vk, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        Union = new WindowsEmergencyHotkey.InputUnion
        {
            Keyboard = new WindowsEmergencyHotkey.KeybdInput { Vk = vk, Scan = scan, Flags = flags },
        },
    };

    private static string? Title(IntPtr window)
    {
        var text = new StringBuilder(120);
        return GetWindowText(window, text, text.Capacity) > 0 ? text.ToString() : null;
    }

    /// <summary>The integrity level RID of a process (0x2000 normal user, 0x3000 administrator, 0x4000 system).</summary>
    private static int? IntegrityOf(IntPtr process, out bool denied)
    {
        denied = false;
        if (!OpenProcessToken(process, TokenQuery, out var token))
        {
            denied = Marshal.GetLastWin32Error() == ErrorAccessDenied;
            return null;
        }

        try
        {
            GetTokenInformation(token, TokenIntegrityLevelClass, IntPtr.Zero, 0, out var size);
            if (size == 0)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, TokenIntegrityLevelClass, buffer, size, out _))
                {
                    return null;
                }

                var sid = Marshal.ReadIntPtr(buffer); // TOKEN_MANDATORY_LABEL.Label.Sid
                var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private bool Send(params WindowsEmergencyHotkey.Input[] inputs)
    {
        var sent = WindowsEmergencyHotkey.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<WindowsEmergencyHotkey.Input>());
        if (sent != inputs.Length)
        {
            _logger.LogDebug("SendInput sent {Sent} of {Count}: {Error}", sent, inputs.Length, new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return false;
        }

        return true;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder info, int length, out int needed);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "VkKeyScanExW")]
    private static extern short VkKeyScanEx(char character, IntPtr layout);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
}
