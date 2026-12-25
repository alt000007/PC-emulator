using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using PocketPC.Core.Remote.Desktop;

namespace PocketPC.Companion;

/// <summary>
/// The desktop commands on Windows: clipboard, open windows (what the taskbar shows), the Start menu's apps, opening
/// pinned things and the pointer's size. Pinned things always open as the normal user, also when PocketPC runs as
/// administrator.
/// </summary>
internal sealed class WindowsDesktopBackend : IDesktopBackend
{
    private const uint SpiSetCursorSize = 0x2029; // not in the SDK headers; what Settings › Mouse pointer uses
    private const uint SpifUpdateIniFile = 0x01;
    private const int GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExAppWindow = 0x00040000;
    private const int DwmwaCloaked = 14;
    private const int SwRestore = 9;
    private const uint GaRootOwner = 3;
    private const byte VkMenu = 0x12;
    private const byte VkUnassigned = 0xE8;
    private const uint KeyUp = 0x0002;

    /// <summary>Formats password managers add so clipboard tools leave their text alone.</summary>
    private static readonly string[] PrivateFormats = ["ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore"];

    private static readonly TimeSpan AppsReuse = TimeSpan.FromMinutes(2);

    private readonly bool _elevated;
    private readonly ILogger _logger;
    private readonly WindowsForegroundAppProbe _programs = new();
    private readonly object _appsLock = new();
    private IReadOnlyList<InstalledApp> _apps = [];
    private DateTime _appsRead = DateTime.MinValue;

    public WindowsDesktopBackend(bool elevated, ILogger logger)
    {
        _elevated = elevated;
        _logger = logger;
    }

    public int? PointerSize
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors");
                return key?.GetValue("CursorBaseSize") is int size and >= 32 and <= 256 ? size : 32; // no value: never changed
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }
    }

    public ClipboardContent ReadClipboard()
    {
        try
        {
            return OnStaThread(() =>
            {
                if (PrivateFormats.Any(f => IsClipboardFormatAvailable(RegisterClipboardFormat(f))) || ExcludedFromHistory())
                {
                    return new ClipboardContent("private");
                }

                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText(TextDataFormat.UnicodeText);
                    return text.Length > 0 ? new ClipboardContent("text", text) : new ClipboardContent("empty");
                }

                return new ClipboardContent(CountClipboardFormats() == 0 ? "empty" : "other");
            });
        }
        catch (Exception e) when (e is ExternalException or TimeoutException)
        {
            _logger.LogInformation("The clipboard is in use by another program: {Error}", e.Message);
            return new ClipboardContent("busy");
        }
    }

    public bool WriteClipboard(string text)
    {
        try
        {
            return OnStaThread(() =>
            {
                Clipboard.SetDataObject(text, copy: true, retryTimes: 10, retryDelay: 50);
                return true;
            });
        }
        catch (Exception e) when (e is ExternalException or TimeoutException)
        {
            _logger.LogInformation("Couldn't write the clipboard: {Error}", e.Message);
            return false;
        }
    }

    public IReadOnlyList<DesktopWindow> Windows()
    {
        var front = GetForegroundWindow();
        front = front == IntPtr.Zero ? front : GetAncestor(front, GaRootOwner);
        var windows = new List<DesktopWindow>();
        EnumWindows((window, _) =>
        {
            if (OnTaskbar(window) && Title(window) is { Length: > 0 } title && _programs.ProgramOf(window) is { } program)
            {
                windows.Add(new DesktopWindow(window.ToInt64(), title, program.App, program.Name, IsIconic(window), window == front));
            }

            return true;
        }, IntPtr.Zero); // top to bottom: the window used last comes first
        return windows;
    }

    public bool Activate(long id)
    {
        var window = new IntPtr(id);
        if (!IsWindow(window))
        {
            return false;
        }

        if (IsIconic(window))
        {
            ShowWindowAsync(window, SwRestore);
        }

        SetForegroundWindow(window);
        if (InFront(window))
        {
            return true;
        }

        // Windows only lets the program the person last used take the front, unless Alt is down. Pressing a key that does
        // nothing before letting go keeps Alt from opening a menu.
        keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
        try
        {
            SetForegroundWindow(window);
        }
        finally
        {
            keybd_event(VkUnassigned, 0, 0, UIntPtr.Zero);
            keybd_event(VkUnassigned, 0, KeyUp, UIntPtr.Zero);
            keybd_event(VkMenu, 0, KeyUp, UIntPtr.Zero);
        }

        return InFront(window);
    }

    public IReadOnlyList<InstalledApp> Apps()
    {
        lock (_appsLock)
        {
            if (DateTime.UtcNow - _appsRead < AppsReuse)
            {
                return _apps;
            }

            try
            {
                _apps = OnStaThread(ReadApps, TimeSpan.FromSeconds(15));
                _appsRead = DateTime.UtcNow;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Couldn't read the Start menu's apps");
            }

            return _apps;
        }
    }

    public bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    public string? Open(LauncherItem item)
    {
        if (!LauncherTargets.IsAllowed(item.Kind, item.Target))
        {
            return "not allowed";
        }

        if (item.Kind == "file" && !PathExists(item.Target))
        {
            return "the file isn't there any more";
        }

        ProcessStartInfo start;
        if (item.Kind == "app")
        {
            start = Explorer("shell:AppsFolder\\" + item.Target);
        }
        else if (_elevated)
        {
            start = Explorer(item.Target); // Explorer runs as the normal user and opens it as such
        }
        else
        {
            start = new ProcessStartInfo(item.Target) { UseShellExecute = true };
            if (item.Kind == "file" && Path.GetDirectoryName(item.Target) is { Length: > 0 } folder)
            {
                start.WorkingDirectory = folder;
            }
        }

        try
        {
            return OnStaThread(() =>
            {
                using var process = Process.Start(start);
                return (string?)null;
            }, TimeSpan.FromSeconds(20));
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }

    public bool SetPointerSize(int pixels)
    {
        var size = Math.Clamp(pixels, 32, 256);
        if (SystemParametersInfo(SpiSetCursorSize, 0, new IntPtr(size), SpifUpdateIniFile))
        {
            return true;
        }

        _logger.LogInformation("Windows didn't take the pointer size: error {Error}", Marshal.GetLastWin32Error());
        return false;
    }

    private static ProcessStartInfo Explorer(string what)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        start.ArgumentList.Add(what);
        return start;
    }

    /// <summary>The Start menu's "All apps": normal programs and Store apps, by the id Windows opens them with.</summary>
    private static List<InstalledApp> ReadApps()
    {
        var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("no Shell.Application");
        dynamic shell = Activator.CreateInstance(type)!;
        var apps = new List<InstalledApp>();
        try
        {
            foreach (var item in shell.NameSpace("shell:AppsFolder").Items())
            {
                string? name = item.Name;
                string? id = item.Path;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(id))
                {
                    apps.Add(new InstalledApp(id, name));
                }
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }

        return apps;
    }

    /// <summary>"CanIncludeInClipboardHistory" = 0: another way to say "keep this private".</summary>
    private static bool ExcludedFromHistory()
    {
        const string Format = "CanIncludeInClipboardHistory";
        return IsClipboardFormatAvailable(RegisterClipboardFormat(Format))
            && Clipboard.GetDataObject()?.GetData(Format) is MemoryStream { Length: >= 4 } value
            && BitConverter.ToInt32(value.ToArray(), 0) == 0;
    }

    /// <summary>Whether the taskbar would show this window.</summary>
    private static bool OnTaskbar(IntPtr window)
    {
        if (!IsWindowVisible(window))
        {
            return false;
        }

        var style = GetWindowLongPtr(window, GwlExStyle).ToInt64();
        if ((style & WsExAppWindow) == 0 && ((style & WsExToolWindow) != 0 || GetWindow(window, GwOwner) != IntPtr.Zero))
        {
            return false;
        }

        // Store apps leave invisible ("cloaked") windows behind, and windows on another virtual desktop are cloaked too.
        return DwmGetWindowAttribute(window, DwmwaCloaked, out var cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    private static string Title(IntPtr window)
    {
        var text = new StringBuilder(512);
        return GetWindowText(window, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    /// <summary>Whether the window (or its own dialog) is in front within half a second.</summary>
    private static bool InFront(IntPtr window)
    {
        for (var i = 0; i < 10; i++)
        {
            var front = GetForegroundWindow();
            if (front == window || (front != IntPtr.Zero && GetAncestor(front, GaRootOwner) == window))
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    /// <summary>The clipboard and the shell want a single-threaded apartment; commands run on pool threads.</summary>
    private static T OnStaThread<T>(Func<T> work, TimeSpan? timeout = null)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                error = e;
            }
        })
        { IsBackground = true, Name = "PocketPC desktop" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(timeout ?? TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("Windows didn't answer in time");
        }

        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        return result;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern int CountClipboardFormats();

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, IntPtr value, uint flags);
}
