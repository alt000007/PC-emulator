namespace PocketPC.Core.Remote.Display;

/// <summary>
/// How Windows drives one display's colours right now: plain SDR, HDR ("Use HDR" in Settings → Display), or advanced
/// colour without HDR (automatic colour management / wide colour gamut).
/// </summary>
public sealed record DisplayColorMode
{
    /// <summary>The monitor accepts an HDR signal (Windows offers "Use HDR" for it). True for "HDR Ready" monitors too.</summary>
    public bool HdrSupported { get; init; }

    /// <summary>Windows HDR is on for this display.</summary>
    public bool HdrOn { get; init; }

    /// <summary>Advanced colour is on without HDR (automatic colour management or wide colour gamut).</summary>
    public bool WideColorOn { get; init; }

    /// <summary>
    /// Windows' "SDR content brightness" in nits (how bright the desktop and SDR apps are while HDR is on); null when
    /// unknown. Only matters while <see cref="HdrOn"/>.
    /// </summary>
    public int? SdrWhiteNits { get; init; }

    /// <summary>Bits per colour channel on the cable (8, 10…), when Windows says.</summary>
    public int? BitsPerChannel { get; init; }

    /// <summary>"hdr", "wcg" or "sdr", for the phone and the log.</summary>
    public string Name => HdrOn ? "hdr" : WideColorOn ? "wcg" : "sdr";
}

/// <summary>
/// Reads and changes a display's colour mode (Windows' display configuration API); tests use a fake.
/// <para>
/// Why it matters for brightness: while HDR is on, Windows ignores the colour table (gamma ramp) that Windows dimming
/// uses, yet reading the table back still returns what was written. So the colour mode is checked before any
/// dimming counts as done, and with HDR on, Windows' own "SDR content brightness" is used instead.
/// </para>
/// </summary>
public interface IColorModeControl
{
    /// <summary>The colour mode of the display <paramref name="gdiDevice"/> (e.g. <c>\\.\DISPLAY1</c>); null when it can't be read.</summary>
    DisplayColorMode? Read(string gdiDevice);

    /// <summary>Turns Windows HDR on or off for that display (Windows switches the mode; the screen flickers once). False when refused.</summary>
    bool SetHdr(string gdiDevice, bool on);

    /// <summary>Sets Windows' "SDR content brightness" (only has an effect while HDR is on). False when refused.</summary>
    bool SetSdrWhiteNits(string gdiDevice, int nits);
}

/// <summary>
/// Windows' limit on colour tables (registry value <c>GdiIcmGammaRange</c>): by default Windows refuses tables darker
/// than about half, which caps Windows dimming. Raising it needs administrator rights once and a restart.
/// </summary>
public interface IGammaRangeSetting
{
    /// <summary>The registry value: null or 128 = Windows' default limit, 256 = no limit.</summary>
    int? Current { get; }

    /// <summary>True when it was raised since PocketPC started (Windows uses it after the next restart).</summary>
    bool RestartNeeded { get; }

    /// <summary>Raises the limit (asks for administrator rights on the PC). True when the value is now 256.</summary>
    Task<bool> AllowFullRangeAsync();
}
