namespace PocketPC.Core.Remote.Display;

/// <summary>A VCP value as the monitor reports it (raw, not percent).</summary>
public readonly record struct VcpReading(uint Current, uint Maximum);

/// <summary>What a scan found for one monitor.</summary>
public sealed record MonitorScan
{
    /// <summary>Stable across restarts and reconnects (derived from the monitor's device path).</summary>
    public required string Id { get; init; }

    /// <summary>Friendly name, e.g. "MSI MAG 242F".</summary>
    public required string Name { get; init; }

    public bool Primary { get; init; }

    public int Left { get; init; }

    public int Top { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>"HDMI", "DisplayPort", "built-in"… when known.</summary>
    public string? Connection { get; init; }

    /// <summary>Windows' name for the display it shows, e.g. <c>\\.\DISPLAY1</c> (software dimming uses it).</summary>
    public string? GdiDevice { get; init; }

    /// <summary>True when the monitor answered over DDC/CI.</summary>
    public bool Ddc { get; init; }

    /// <summary>Why there's no DDC/CI, for the phone and the log (null when <see cref="Ddc"/>).</summary>
    public string? NoDdcReason { get; init; }

    public VcpReading? Brightness { get; init; }

    public VcpReading? Contrast { get; init; }

    /// <summary>The D6 value that turns this monitor off, or null when it can't be turned off over DDC/CI.</summary>
    public uint? PowerOffValue { get; init; }

    /// <summary>Whether the screen is on (D6 = 01), when the monitor reports it.</summary>
    public bool? PoweredOn { get; init; }
}

/// <summary>
/// Talks to the monitors. The Windows implementation uses the documented DDC/CI API (dxva2);
/// tests use a fake. <see cref="Scan"/> is slow (DDC/CI answers take tens of milliseconds each),
/// so callers run it off the UI thread.
/// </summary>
public interface IDisplayBackend
{
    /// <summary>Raised when monitors are added, removed or rearranged (Windows display-change events).</summary>
    event EventHandler? DisplaysChanged;

    IReadOnlyList<MonitorScan> Scan();

    /// <summary>Writes one VCP value. False when the monitor didn't accept it (gone, asleep, no DDC/CI).</summary>
    bool SetVcp(string monitorId, byte code, uint value);

    /// <summary>Reads one VCP value now (slow; a few retries). Null when the monitor doesn't answer.</summary>
    VcpReading? GetVcp(string monitorId, byte code);

    /// <summary>
    /// Why the last read or write to this monitor failed, as Windows put it (e.g. "Windows error 0xC0262582: the
    /// graphics driver couldn't send it to the monitor"); null when unknown or nothing failed.
    /// </summary>
    string? LastError(string monitorId) => null;
}
