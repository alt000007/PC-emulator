namespace PocketPC.Core.Remote.Privacy;

/// <summary>A monitor's area on the desktop, in physical pixels (what a cover window must cover).</summary>
public readonly record struct CoverArea(string MonitorId, int Left, int Top, int Width, int Height);

/// <summary>
/// The Windows side of privacy mode that isn't about DDC/CI: software (gamma) dimming, cover windows, the
/// "display required" power request and the exit hotkey. Tests use a fake.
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

    /// <summary>Whether software dimming through the graphics card's gamma ramp can be tried on this PC.</summary>
    bool GammaSupported => false;

    /// <summary>
    /// The display's current gamma ramp (see <see cref="GammaRamp"/>), read back from the driver; null when it can't
    /// be read. <paramref name="gdiDevice"/> is Windows' name for the display, e.g. <c>\\.\DISPLAY1</c>.
    /// </summary>
    ushort[]? ReadGamma(string gdiDevice) => null;

    /// <summary>Sets the display's gamma ramp. False when Windows or the driver refuses it.</summary>
    bool WriteGamma(string gdiDevice, ushort[] ramp) => false;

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
