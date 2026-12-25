namespace PocketPC.Core.Remote.Desktop;

/// <summary>What was on the clipboard: <c>text</c>, <c>empty</c>, <c>other</c> (a picture, files), <c>busy</c> (another program has it open) or <c>private</c> (a password manager's).</summary>
public sealed record ClipboardContent(string Kind, string? Text = null);

/// <summary>An open window, as the taskbar would show it.</summary>
/// <param name="Id">The window's handle; only good until the window closes.</param>
/// <param name="App">Process name, lower case ("chrome").</param>
/// <param name="AppName">The program's own name ("Google Chrome").</param>
public sealed record DesktopWindow(long Id, string Title, string App, string AppName, bool Minimized, bool InFront);

/// <summary>An installed app from the Start menu.</summary>
/// <param name="Id">Windows' own id for it (AppUserModelID), which also opens it.</param>
public sealed record InstalledApp(string Id, string Name);

/// <summary>The PC's desktop as the phone uses it: clipboard, windows, opening things, the pointer's size. Tests use a fake.</summary>
public interface IDesktopBackend
{
    ClipboardContent ReadClipboard();

    /// <summary>Whether Windows took the text.</summary>
    bool WriteClipboard(string text);

    IReadOnlyList<DesktopWindow> Windows();

    /// <summary>Brings a window to the front (restoring it if minimized). True only when it really is in front afterwards.</summary>
    bool Activate(long id);

    IReadOnlyList<InstalledApp> Apps();

    /// <summary>Whether this file or folder exists on the PC.</summary>
    bool PathExists(string path);

    /// <summary>Opens a pinned item as the signed-in person would. Null when it opened, else why not.</summary>
    string? Open(LauncherItem item);

    /// <summary>The mouse pointer's size in pixels (Windows' default is 32), or null when it can't be read.</summary>
    int? PointerSize { get; }

    bool SetPointerSize(int pixels);
}
