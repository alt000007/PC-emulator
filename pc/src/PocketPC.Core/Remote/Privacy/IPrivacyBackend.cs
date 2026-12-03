namespace PocketPC.Core.Remote.Privacy;

/// <summary>A monitor's area on the desktop, in physical pixels (what a cover window must cover).</summary>
public readonly record struct CoverArea(string MonitorId, int Left, int Top, int Width, int Height);

/// <summary>
/// The Windows side of privacy mode that isn't about DDC/CI: cover windows, the "display required" power request
/// and the exit hotkey. Tests use a fake.
/// </summary>
public interface IPrivacyBackend
{
    /// <summary>
    /// True when Windows can hide a window from screen capture (Windows 10 version 2004 and later). Without it the
    /// cover window is never used: a black window that screenshots can see would break automation.
    /// </summary>
    bool CoverSupported { get; }

    /// <summary>The hotkey that ends privacy mode at the PC, e.g. "Ctrl+Alt+Shift+P".</summary>
    string ExitHotkey { get; }

    /// <summary>Raised (on any thread) when the exit hotkey is pressed while privacy mode is on.</summary>
    event EventHandler? ExitHotkeyPressed;

    /// <summary>
    /// Shows one black, click-through, capture-hidden window over each area, replacing any shown before, and keeps
    /// them on top. Returns the monitor ids it couldn't cover.
    /// </summary>
    IReadOnlyList<string> ShowCovers(IReadOnlyList<CoverArea> areas);

    void HideCovers();

    /// <summary>
    /// While active, Windows keeps the video signal on and the PC awake (no screen blanking, screensaver, lock
    /// screen or sleep), and the exit hotkey works.
    /// </summary>
    void SetActive(bool active);
}
