using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Companion;

/// <summary>
/// Which program has the window in front on this PC: the foreground window's process name and the program's own
/// description (its file's "File description", like "Roblox"). Store apps run inside ApplicationFrameHost; their own
/// process is found in the frame's child window. Only reads; no window title is read.
/// </summary>
internal sealed class WindowsForegroundAppProbe : IForegroundAppProbe
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>Program file → its description (read once per program).</summary>
    private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public ForegroundApp? Current()
    {
        var window = GetForegroundWindow();
        return window == IntPtr.Zero ? null : ProgramOf(window);
    }

    /// <summary>The program a window belongs to (also for the phone's list of open windows).</summary>
    public ForegroundApp? ProgramOf(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0)
        {
            return null;
        }

        var path = ProcessPath(pid);
        if (path is not null && Path.GetFileNameWithoutExtension(path).Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            var inner = StoreAppProcess(window, pid);
            if (inner != 0)
            {
                pid = inner;
                path = ProcessPath(pid);
            }
        }

        string processName;
        if (path is not null)
        {
            processName = Path.GetFileNameWithoutExtension(path);
        }
        else
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                processName = process.ProcessName;
            }
            catch (ArgumentException)
            {
                return null; // it just closed
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        return ForegroundApp.From(processName, path is null ? null : Description(path));
    }

    private string? Description(string path)
    {
        return _names.GetOrAdd(path, p =>
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(p);
                var name = info.FileDescription;
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = info.ProductName;
                }

                return name?.Trim() ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        });
    }

    private static string? ProcessPath(uint pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>A Store app's own process: the frame window's child that belongs to another process.</summary>
    private static uint StoreAppProcess(IntPtr frame, uint framePid)
    {
        uint found = 0;
        EnumChildWindows(frame, (child, _) =>
        {
            GetWindowThreadProcessId(child, out var childPid);
            if (childPid != 0 && childPid != framePid)
            {
                found = childPid;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
