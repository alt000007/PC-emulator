using System.Collections.Concurrent;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Core.Tests;

/// <summary>
/// Simulated monitors. They remember every value written to them, answer reads with it, and report it in the
/// next scan, like real monitors do.
/// </summary>
internal sealed class FakeDisplays : IDisplayBackend
{
    private readonly ConcurrentQueue<(string Id, byte Code, uint Value)> _writes = new();
    private readonly ConcurrentDictionary<(string Id, byte Code), uint> _values = new();

    public event EventHandler? DisplaysChanged;

    public List<MonitorScan> Monitors { get; } = [];

    public List<(string Id, byte Code, uint Value)> Writes => [.. _writes];

    public TimeSpan WriteDelay { get; set; }

    public bool Refuse { get; set; }

    /// <summary>What Windows says when a write is refused (<see cref="LastError"/>).</summary>
    public string? RefuseError { get; set; }

    /// <summary>Refuses this many writes, then takes them again (a flaky cable or graphics driver).</summary>
    public int FailNextWrites { get; set; }

    /// <summary>Acknowledges this many writes without changing (a monitor that drops one now and then).</summary>
    public int IgnoreNextWrites { get; set; }

    /// <summary>Every write tried, taken or not.</summary>
    public int Attempts => _attempts;

    private int _attempts;
    private string? _lastError;

    /// <summary>Monitors that don't answer reads (like many monitors in standby).</summary>
    public HashSet<string> Silent { get; } = [];

    /// <summary>Monitors that acknowledge writes but don't change (DDC/CI switched off in their menu, some HDMI ports).</summary>
    public HashSet<string> IgnoreWrites { get; } = [];

    public int Scans { get; private set; }

    /// <summary>The value the monitor holds now (what it was scanned with, or the last write).</summary>
    public uint? Value(string id, byte code)
    {
        if (_values.TryGetValue((id, code), out var value))
        {
            return value;
        }

        var m = Monitors.FirstOrDefault(x => x.Id == id);
        return code switch
        {
            MccsCapabilities.Brightness => m?.Brightness?.Current,
            MccsCapabilities.Contrast => m?.Contrast?.Current,
            MccsCapabilities.PowerMode => m?.PoweredOn is { } on ? (on ? MccsCapabilities.PowerOn : MccsCapabilities.PowerStandby) : null,
            _ => null,
        };
    }

    /// <summary>Something other than PocketPC changed the monitor (its own buttons, waking up by itself).</summary>
    public void Change(string id, byte code, uint value) => _values[(id, code)] = value;

    public void ClearWrites() => _writes.Clear();

    public IReadOnlyList<MonitorScan> Scan()
    {
        Scans++;
        return Monitors.Select(m => m with
        {
            Brightness = m.Brightness is { } b ? b with { Current = Value(m.Id, MccsCapabilities.Brightness) ?? b.Current } : null,
            Contrast = m.Contrast is { } c ? c with { Current = Value(m.Id, MccsCapabilities.Contrast) ?? c.Current } : null,
            PoweredOn = Value(m.Id, MccsCapabilities.PowerMode) is { } p ? p == MccsCapabilities.PowerOn : m.PoweredOn,
        }).ToList();
    }

    public bool SetVcp(string monitorId, byte code, uint value)
    {
        if (WriteDelay > TimeSpan.Zero)
        {
            Thread.Sleep(WriteDelay);
        }

        Interlocked.Increment(ref _attempts);
        if (Refuse)
        {
            _lastError = RefuseError;
            return false;
        }

        if (FailNextWrites > 0)
        {
            FailNextWrites--;
            return false;
        }

        _writes.Enqueue((monitorId, code, value));
        if (IgnoreNextWrites > 0)
        {
            IgnoreNextWrites--;
        }
        else if (!IgnoreWrites.Contains(monitorId))
        {
            _values[(monitorId, code)] = value;
        }

        return true;
    }

    public string? LastError(string monitorId) => _lastError;

    public VcpReading? GetVcp(string monitorId, byte code)
    {
        if (Silent.Contains(monitorId) || Value(monitorId, code) is not { } value)
        {
            return null;
        }

        var m = Monitors.FirstOrDefault(x => x.Id == monitorId);
        var max = code switch
        {
            MccsCapabilities.Brightness => m?.Brightness?.Maximum ?? 100,
            MccsCapabilities.Contrast => m?.Contrast?.Maximum ?? 100,
            _ => 5u,
        };
        return new VcpReading(value, max);
    }

    public void RaiseChanged() => DisplaysChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Simulated cover windows, power request and exit hotkey.</summary>
internal sealed class FakePrivacyBackend : IPrivacyBackend, IGammaControl
{
    public event EventHandler? ExitHotkeyPressed;

    public bool CoverSupported { get; set; } = true;

    public string ExitHotkey => "Ctrl+Alt+Shift+P";

    public IReadOnlyList<CoverArea> Covers { get; private set; } = [];

    public HashSet<string> FailCovers { get; } = [];

    public bool Active { get; private set; }

    public IReadOnlyList<string> ShowCovers(IReadOnlyList<CoverArea> areas)
    {
        Covers = areas.Where(a => !FailCovers.Contains(a.MonitorId)).ToList();
        return areas.Where(a => FailCovers.Contains(a.MonitorId)).Select(a => a.MonitorId).ToList();
    }

    public void HideCovers() => Covers = [];

    public void SetActive(bool active) => Active = active;

    public void PressExitHotkey() => ExitHotkeyPressed?.Invoke(this, EventArgs.Empty);

    // ---- Gamma (colour tables), like Windows: refuses tables darker than MinLevel, reads back what it holds. ----

    private readonly object _gammaLock = new();
    private readonly Dictionary<string, ushort[]> _ramps = new(StringComparer.Ordinal);

    public bool GammaSupported { get; set; }

    /// <summary>The darkest level this "Windows" accepts (it refuses anything further from normal).</summary>
    public double MinLevel { get; set; } = 0.25;

    /// <summary>Every write that was accepted, per display device.</summary>
    public List<(string Device, ushort[] Ramp)> GammaWrites { get; } = [];

    /// <summary>Displays whose colour table can't be read at all.</summary>
    public HashSet<string> Unreadable { get; } = [];

    /// <summary>The colour table a display has right now (a calibrated, non-identity one by default).</summary>
    public ushort[] Ramp(string device)
    {
        lock (_gammaLock)
        {
            if (!_ramps.TryGetValue(device, out var ramp))
            {
                ramp = GammaRamp.Identity();
                for (var i = 0; i < ramp.Length; i++)
                {
                    ramp[i] = (ushort)Math.Max(0, ramp[i] - 300); // a colour profile: not the identity table
                }

                _ramps[device] = ramp;
            }

            return (ushort[])ramp.Clone();
        }
    }

    /// <summary>Something else (Night light, a game, a colour tool) sets the table.</summary>
    public void SetRampFromOutside(string device, ushort[] ramp)
    {
        lock (_gammaLock)
        {
            _ramps[device] = (ushort[])ramp.Clone();
        }
    }

    public ushort[]? ReadGamma(string gdiDevice) => GammaSupported && !Unreadable.Contains(gdiDevice) ? Ramp(gdiDevice) : null;

    public bool WriteGamma(string gdiDevice, ushort[] ramp)
    {
        if (!GammaSupported || ramp.Length != GammaRamp.Length)
        {
            return false;
        }

        lock (_gammaLock)
        {
            // Like Windows: refuse tables far below normal (judged on the top of the green curve).
            var level = ramp[(GammaRamp.Length / 3 * 2) - 1] / 65535.0;
            if (level < MinLevel - 0.01)
            {
                return false;
            }

            _ramps[gdiDevice] = (ushort[])ramp.Clone();
            GammaWrites.Add((gdiDevice, (ushort[])ramp.Clone()));
            return true;
        }
    }
}
