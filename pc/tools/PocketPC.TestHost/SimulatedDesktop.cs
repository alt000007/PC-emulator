using PocketPC.Core.Remote.Desktop;

namespace PocketPC.TestHost;

/// <summary>A desktop in memory: a clipboard, three windows, a few installed apps and a pointer (tests and the test host).</summary>
public sealed class SimulatedDesktop : IDesktopBackend
{
    private readonly List<DesktopWindow> _windows =
    [
        new(101, "Inbox - Example Mail", "chrome", "Google Chrome", false, true),
        new(102, "Untitled - Notepad", "notepad", "Notepad", false, false),
        new(103, "OBS 32.0", "obs64", "OBS Studio", true, false),
    ];

    public ClipboardContent Clipboard { get; set; } = new("empty");

    public int? PointerSize { get; private set; } = 32;

    public List<string> Opened { get; } = [];

    /// <summary>Windows refuses to bring windows to the front (another program holds the foreground).</summary>
    public bool RefuseActivate { get; set; }

    public ClipboardContent ReadClipboard() => Clipboard;

    public bool WriteClipboard(string text)
    {
        Clipboard = new ClipboardContent("text", text);
        return true;
    }

    public IReadOnlyList<DesktopWindow> Windows() => _windows.ToList();

    public bool Activate(long id)
    {
        if (RefuseActivate || _windows.All(w => w.Id != id))
        {
            return false;
        }

        for (var i = 0; i < _windows.Count; i++)
        {
            _windows[i] = _windows[i] with { InFront = _windows[i].Id == id, Minimized = _windows[i].Id != id && _windows[i].Minimized };
        }

        return true;
    }

    public IReadOnlyList<InstalledApp> Apps() =>
        [new("Example.Notepad!App", "Notepad"), new("Example.Calculator!App", "Calculator"), new("C:\\Program Files\\obs-studio\\obs64.exe", "OBS Studio")];

    public bool PathExists(string path) => path.StartsWith(@"C:\Users\Public\", StringComparison.OrdinalIgnoreCase);

    public string? Open(LauncherItem item)
    {
        Opened.Add(item.Kind + ":" + item.Target);
        return null;
    }

    public bool SetPointerSize(int pixels)
    {
        PointerSize = pixels;
        return true;
    }
}
