using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Display;

public enum DisplayResult
{
    Ok,
    UnknownMonitor,

    /// <summary>The monitor doesn't answer DDC/CI (or none of the targeted monitors do).</summary>
    NoDdc,

    /// <summary>The monitor answers DDC/CI but doesn't offer this setting.</summary>
    NotSupported,
}

/// <summary>
/// Screens in the Remote tab: brightness, contrast and on/off for each monitor, through the monitor's own
/// hardware controls (DDC/CI). Publishes the <c>display</c> section and handles the <c>display.*</c> commands.
/// <para>
/// DDC/CI is slow (each write needs ~50 ms of quiet afterwards), so writes are queued per monitor and coalesced:
/// while a slider is being dragged, only the latest value is written next. Values are shown to the phone at once
/// (optimistically); a write the monitor refuses is reported in the section's <c>error</c>.
/// </para>
/// </summary>
public sealed class DisplayController : IDisposable
{
    public const string Section = "display";
    public const string AllMonitors = "all";

    public static readonly TimeSpan DefaultWriteGap = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan RescanDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RescanAfterPowerOn = TimeSpan.FromSeconds(3);

    private readonly IDisplayBackend _backend;
    private readonly RemoteStateHub _state;
    private readonly ILogger _logger;
    private readonly TimeSpan _writeGap;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Dictionary<string, MonitorWriter> _writers = new(StringComparer.Ordinal);
    private readonly Timer _rescanTimer;
    private List<MonitorState> _monitors = [];
    private bool _scanning;
    private bool _disposed;

    public DisplayController(IDisplayBackend backend, RemoteControl remote, ILogger? logger = null, TimeSpan? writeGap = null)
    {
        _backend = backend;
        _state = remote.State;
        _logger = logger ?? NullLogger.Instance;
        _writeGap = writeGap ?? DefaultWriteGap;
        _rescanTimer = new Timer(_ => _ = RescanAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _backend.DisplaysChanged += OnDisplaysChanged;

        remote.Commands.Register("display.setBrightness", call => Task.FromResult(LevelCommand(call, MccsCapabilities.Brightness)));
        remote.Commands.Register("display.setContrast", call => Task.FromResult(LevelCommand(call, MccsCapabilities.Contrast)));
        remote.Commands.Register("display.setPower", call => Task.FromResult(PowerCommand(call)));
        remote.Commands.Register("display.refresh", async _ =>
        {
            await RescanAsync();
            return RemoteReply.Ok();
        });

        Publish();
    }

    /// <summary>What the last scan found (privacy mode uses this to pick each monitor's method).</summary>
    public IReadOnlyList<MonitorScan> Monitors
    {
        get
        {
            lock (_lock)
            {
                return _monitors.Select(m => m.Scan).ToList();
            }
        }
    }

    /// <summary>Current brightness/contrast in percent (null when unknown or unsupported) and on/off.</summary>
    public (int? Brightness, int? Contrast, bool? On) CurrentValues(string monitorId)
    {
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            return m is null ? (null, null, null) : (m.Brightness, m.Contrast, m.On);
        }
    }

    public Task StartAsync() => RescanAsync();

    /// <summary>Finds the monitors again (and re-reads their values). Concurrent calls wait for one another.</summary>
    public async Task RescanAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _scanGate.WaitAsync();
        try
        {
            lock (_lock)
            {
                _scanning = true;
            }

            Publish();
            IReadOnlyList<MonitorScan> scans;
            try
            {
                scans = await Task.Run(_backend.Scan);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Monitor scan failed");
                return;
            }

            lock (_lock)
            {
                _monitors = scans
                    .OrderByDescending(s => s.Primary).ThenBy(s => s.Left).ThenBy(s => s.Top)
                    .Select(s => new MonitorState(s))
                    .ToList();
            }

            _logger.LogInformation("Monitors: {Monitors}", scans.Count == 0
                ? "none found"
                : string.Join("; ", scans.Select(s => $"{s.Name} ({s.Connection ?? "?"}): " + (s.Ddc
                    ? $"DDC/CI, brightness {(s.Brightness is null ? "no" : "yes")}, contrast {(s.Contrast is null ? "no" : "yes")}, off {(s.PowerOffValue is null ? "no" : "yes")}"
                    : "no DDC/CI (" + s.NoDdcReason + ")"))));
        }
        finally
        {
            lock (_lock)
            {
                _scanning = false;
            }

            Publish();
            _scanGate.Release();
        }
    }

    /// <summary>Sets brightness or contrast (0–100 %) on one monitor or <see cref="AllMonitors"/>.</summary>
    public DisplayResult SetLevel(string monitor, byte code, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var writes = new List<(string Id, uint Raw)>();
        DisplayResult result;
        lock (_lock)
        {
            var targets = Targets(monitor);
            if (targets is null)
            {
                return DisplayResult.UnknownMonitor;
            }

            var ddc = targets.Where(m => m.Scan.Ddc).ToList();
            var capable = ddc.Where(m => Reading(m.Scan, code) is { Maximum: > 0 }).ToList();
            result = capable.Count > 0 ? DisplayResult.Ok : ddc.Count == 0 ? DisplayResult.NoDdc : DisplayResult.NotSupported;
            foreach (var m in capable)
            {
                var max = Reading(m.Scan, code)!.Value.Maximum;
                writes.Add((m.Scan.Id, (uint)Math.Round(percent * max / 100.0)));
                if (code == MccsCapabilities.Brightness)
                {
                    m.Brightness = percent;
                }
                else if (code == MccsCapabilities.Contrast)
                {
                    m.Contrast = percent;
                }
            }
        }

        foreach (var (id, raw) in writes)
        {
            Writer(id).Enqueue(code, raw);
        }

        if (writes.Count > 0)
        {
            Publish();
        }

        return result;
    }

    /// <summary>Turns screens on or off over DDC/CI (D6). Windows keeps running and still sees the monitor.</summary>
    public DisplayResult SetPower(string monitor, bool on)
    {
        var writes = new List<(string Id, uint Value)>();
        DisplayResult result;
        lock (_lock)
        {
            var targets = Targets(monitor);
            if (targets is null)
            {
                return DisplayResult.UnknownMonitor;
            }

            var ddc = targets.Where(m => m.Scan.Ddc).ToList();
            var capable = ddc.Where(m => m.Scan.PowerOffValue is not null).ToList();
            result = capable.Count > 0 ? DisplayResult.Ok : ddc.Count == 0 ? DisplayResult.NoDdc : DisplayResult.NotSupported;
            foreach (var m in capable)
            {
                writes.Add((m.Scan.Id, on ? MccsCapabilities.PowerOn : m.Scan.PowerOffValue!.Value));
                m.On = on;
            }
        }

        foreach (var (id, value) in writes)
        {
            Writer(id).Enqueue(MccsCapabilities.PowerMode, value);
        }

        if (writes.Count > 0)
        {
            Publish();
            if (on)
            {
                // A monitor that was off may come back with new handles (and its own idea of brightness).
                _rescanTimer.Change(RescanAfterPowerOn, Timeout.InfiniteTimeSpan);
            }
        }

        return result;
    }

    public void Dispose()
    {
        _disposed = true;
        _backend.DisplaysChanged -= OnDisplaysChanged;
        _rescanTimer.Dispose();
    }

    /// <summary>Waits until every queued write was sent (tests).</summary>
    internal async Task FlushAsync()
    {
        for (var i = 0; i < 500; i++)
        {
            bool busy;
            lock (_lock)
            {
                busy = _writers.Values.Any(w => w.Busy);
            }

            if (!busy)
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("Monitor writes did not finish");
    }

    private static VcpReading? Reading(MonitorScan scan, byte code) =>
        code == MccsCapabilities.Brightness ? scan.Brightness : code == MccsCapabilities.Contrast ? scan.Contrast : null;

    private static RemoteReply Reply(DisplayResult result) => result switch
    {
        DisplayResult.Ok => RemoteReply.Ok(),
        DisplayResult.UnknownMonitor => RemoteReply.Fail("unknown_monitor", 404),
        DisplayResult.NoDdc => RemoteReply.Fail("no_ddc", 409),
        _ => RemoteReply.Fail("not_supported", 409),
    };

    private RemoteReply LevelCommand(RemoteCall call, byte code) =>
        Reply(SetLevel(call.GetString("monitor", 64), code, call.GetInt("value", 0, 100)));

    private RemoteReply PowerCommand(RemoteCall call) =>
        Reply(SetPower(call.GetString("monitor", 64), call.GetBool("on")));

    /// <summary>Null when the id is unknown. Call with the lock held.</summary>
    private List<MonitorState>? Targets(string monitor)
    {
        if (monitor == AllMonitors)
        {
            return _monitors;
        }

        var one = _monitors.FirstOrDefault(m => m.Scan.Id == monitor);
        return one is null ? null : [one];
    }

    private MonitorWriter Writer(string id)
    {
        lock (_lock)
        {
            if (!_writers.TryGetValue(id, out var writer))
            {
                writer = new MonitorWriter(this, id);
                _writers[id] = writer;
            }

            return writer;
        }
    }

    private void OnWritten(string id, byte code, uint value, bool ok)
    {
        bool changed;
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == id);
            if (m is null)
            {
                return;
            }

            var error = ok ? null : "no_reply";
            changed = m.Error != error;
            m.Error = error;
        }

        if (!ok)
        {
            _logger.LogWarning("Monitor {Monitor} did not accept VCP {Code:X2} = {Value}", id, code, value);
        }

        if (changed)
        {
            Publish();
        }
    }

    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            // Windows sends a burst of these while it rearranges; scan once things settle.
            _rescanTimer.Change(RescanDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Publish()
    {
        object section;
        lock (_lock)
        {
            section = new
            {
                scanning = _scanning,
                monitors = _monitors.Select(m => new
                {
                    id = m.Scan.Id,
                    name = m.Scan.Name,
                    primary = m.Scan.Primary,
                    connection = m.Scan.Connection,
                    ddc = m.Scan.Ddc,
                    noDdcReason = m.Scan.NoDdcReason,
                    brightness = m.Brightness,
                    contrast = m.Contrast,
                    canTurnOff = m.Scan.PowerOffValue is not null,
                    on = m.On,
                    error = m.Error,
                }).ToList(),
            };
        }

        _state.Publish(Section, section);
    }

    private sealed class MonitorState(MonitorScan scan)
    {
        public MonitorScan Scan { get; } = scan;

        public int? Brightness { get; set; } = Percent(scan.Brightness);

        public int? Contrast { get; set; } = Percent(scan.Contrast);

        public bool? On { get; set; } = scan.PoweredOn;

        public string? Error { get; set; }

        private static int? Percent(VcpReading? reading) =>
            reading is { Maximum: > 0 } r ? (int)Math.Round(Math.Min(r.Current, r.Maximum) * 100.0 / r.Maximum) : null;
    }

    /// <summary>One queue per monitor: the latest value per setting wins, power changes go first.</summary>
    private sealed class MonitorWriter(DisplayController owner, string monitorId)
    {
        private readonly Dictionary<byte, uint> _pending = [];
        private bool _running;

        public bool Busy
        {
            get
            {
                lock (_pending)
                {
                    return _running;
                }
            }
        }

        public void Enqueue(byte code, uint value)
        {
            lock (_pending)
            {
                _pending[code] = value;
                if (_running)
                {
                    return;
                }

                _running = true;
            }

            _ = Task.Run(RunAsync);
        }

        private async Task RunAsync()
        {
            while (true)
            {
                byte code;
                uint value;
                lock (_pending)
                {
                    if (_pending.Count == 0)
                    {
                        _running = false;
                        return;
                    }

                    code = _pending.ContainsKey(MccsCapabilities.PowerMode) ? MccsCapabilities.PowerMode : _pending.Keys.First();
                    value = _pending[code];
                    _pending.Remove(code);
                }

                bool ok;
                try
                {
                    ok = owner._backend.SetVcp(monitorId, code, value);
                }
                catch (Exception e)
                {
                    owner._logger.LogWarning(e, "Writing to monitor {Monitor} failed", monitorId);
                    ok = false;
                }

                owner.OnWritten(monitorId, code, value, ok);
                await Task.Delay(owner._writeGap);
            }
        }
    }
}
