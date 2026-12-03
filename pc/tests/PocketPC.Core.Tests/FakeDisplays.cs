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

    /// <summary>Monitors that don't answer reads (like many monitors in standby).</summary>
    public HashSet<string> Silent { get; } = [];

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

        if (Refuse)
        {
            return false;
        }

        _writes.Enqueue((monitorId, code, value));
        _values[(monitorId, code)] = value;
        return true;
    }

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
internal sealed class FakePrivacyBackend : IPrivacyBackend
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
}
