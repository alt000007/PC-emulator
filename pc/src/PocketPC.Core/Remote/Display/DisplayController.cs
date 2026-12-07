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

    /// <summary>Privacy mode is on; screen settings wait until it's off (so it can restore them exactly).</summary>
    Locked,
}

/// <summary>Raw VCP values of one monitor (the monitor's own scale), as read or last written.</summary>
public readonly record struct MonitorLevels(uint? Brightness, uint? Contrast, bool? On);

/// <summary>
/// Screens in the Remote tab: brightness, contrast and on/off for each monitor, through the monitor's own
/// hardware controls (DDC/CI). Publishes the <c>display</c> section and handles the <c>display.*</c> commands.
/// <para>
/// DDC/CI is slow (each write needs ~50 ms of quiet afterwards), so writes are queued per monitor and coalesced:
/// while a slider is being dragged, only the latest value is written next. Values are shown to the phone at once
/// (optimistically); a write the monitor refuses is reported in the section's <c>error</c>.
/// </para>
/// <para>
/// Values are kept in the monitor's own scale, so privacy mode can put back exactly what was there.
/// While privacy mode holds the <see cref="Lock"/>, phone commands are refused with <c>privacy_on</c>.
/// </para>
/// <para>
/// Verify, never assume: after each burst of writes the monitor is asked for the values again, and the section's
/// <c>verified</c> says whether it confirmed them ("confirmed", or "not_confirmed" with <c>verifyDetail</c>).
/// A monitor that doesn't answer DDC/CI at a scan (it happens now and then, e.g. right after Windows starts) is asked
/// again after 5 s, 15 s, 1 min and 5 min (<c>ddcRetrying</c>), instead of staying "no DDC/CI" until the next display
/// change.
/// </para>
/// </summary>
public sealed class DisplayController : IDisposable
{
    public const string Section = "display";
    public const string AllMonitors = "all";

    public static readonly TimeSpan DefaultWriteGap = TimeSpan.FromMilliseconds(50);
    public static readonly IReadOnlyList<TimeSpan> DefaultDdcRetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    private static readonly TimeSpan RescanDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RescanAfterPowerOn = TimeSpan.FromSeconds(3);

    private readonly IDisplayBackend _backend;
    private readonly RemoteStateHub _state;
    private readonly ILogger _logger;
    private readonly TimeSpan _writeGap;
    private readonly IReadOnlyList<TimeSpan> _ddcRetryDelays;
    private readonly object _lock = new();

    // Builds and publishes in one go, so a section built earlier can never be published after a newer one.
    private readonly object _publishLock = new();
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Dictionary<string, MonitorWriter> _writers = new(StringComparer.Ordinal);
    private readonly Timer _rescanTimer;
    private readonly Timer _ddcRetryTimer;
    private List<MonitorState> _monitors = [];
    private bool _scanning;
    private string? _lockedBy;
    private int _ddcRetries;
    private bool _ddcRetryPending;
    private bool _disposed;

    public DisplayController(
        IDisplayBackend backend,
        RemoteControl remote,
        ILogger? logger = null,
        TimeSpan? writeGap = null,
        IReadOnlyList<TimeSpan>? ddcRetryDelays = null)
    {
        _backend = backend;
        _state = remote.State;
        _logger = logger ?? NullLogger.Instance;
        _writeGap = writeGap ?? DefaultWriteGap;
        _ddcRetryDelays = ddcRetryDelays ?? DefaultDdcRetryDelays;
        _rescanTimer = new Timer(_ => _ = RescanAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _ddcRetryTimer = new Timer(_ => _ = RescanCoreAsync(retry: true), null, Timeout.Infinite, Timeout.Infinite);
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

    /// <summary>Raised after every completed scan (start, display change, refresh, power on).</summary>
    public event EventHandler? Rescanned;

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

    /// <summary>Who holds the lock (e.g. "privacy"), or null.</summary>
    public string? LockedBy
    {
        get
        {
            lock (_lock)
            {
                return _lockedBy;
            }
        }
    }

    /// <summary>Current brightness/contrast in percent (null when unknown or unsupported) and on/off.</summary>
    public (int? Brightness, int? Contrast, bool? On) CurrentValues(string monitorId)
    {
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            return m is null ? (null, null, null) : (m.BrightnessPercent, m.ContrastPercent, m.On);
        }
    }

    /// <summary>Last known raw values (from the last scan and the writes since), without asking the monitor.</summary>
    public MonitorLevels KnownLevels(string monitorId)
    {
        lock (_lock)
        {
            return _monitors.FirstOrDefault(x => x.Scan.Id == monitorId)?.Levels ?? default;
        }
    }

    public Task StartAsync() => RescanAsync();

    /// <summary>Finds the monitors again (and re-reads their values). Concurrent calls wait for one another.</summary>
    public Task RescanAsync() => RescanCoreAsync(retry: false);

    /// <summary>
    /// A scan. <paramref name="retry"/>: one of the automatic retries for monitors that didn't answer DDC/CI (the retry
    /// count goes on); otherwise a fresh start (start-up, display change, refresh), which starts the retries over.
    /// </summary>
    private async Task RescanCoreAsync(bool retry)
    {
        if (_disposed)
        {
            return;
        }

        var scanned = false;
        await _scanGate.WaitAsync();
        try
        {
            lock (_lock)
            {
                _scanning = true;
                _ddcRetryPending = false;
                if (!retry)
                {
                    _ddcRetries = 0;
                }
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

            scanned = true;
            _logger.LogInformation("Monitors{Retry}: {Monitors}", retry ? " (DDC/CI retry)" : "", scans.Count == 0
                ? "none found"
                : string.Join("; ", scans.Select(s => $"{s.Name} ({s.Connection ?? "?"}): " + (s.Ddc
                    ? $"DDC/CI, brightness {(s.Brightness is null ? "no" : "yes")}, contrast {(s.Contrast is null ? "no" : "yes")}, off {(s.PowerOffValue is null ? "no" : "yes")}"
                    : "no DDC/CI (" + s.NoDdcReason + ")"))));
            ScheduleDdcRetry(scans);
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

        if (scanned)
        {
            Rescanned?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether a monitor without DDC/CI may just not have answered this time (worth asking again).</summary>
    public static bool MayAnswerLater(MonitorScan scan) =>
        !scan.Ddc && scan.NoDdcReason is { } reason && (reason.StartsWith("no_handle", StringComparison.Ordinal) || reason == "no_reply");

    /// <summary>
    /// Asks again later when a monitor didn't answer DDC/CI. Not while privacy mode holds the lock: a monitor in
    /// standby doesn't answer, and that's expected. Call with the scan gate held.
    /// </summary>
    private void ScheduleDdcRetry(IReadOnlyList<MonitorScan> scans)
    {
        TimeSpan? delay = null;
        lock (_lock)
        {
            if (_lockedBy is null && scans.Any(MayAnswerLater) && _ddcRetries < _ddcRetryDelays.Count)
            {
                delay = _ddcRetryDelays[_ddcRetries];
                _ddcRetries++;
                _ddcRetryPending = true;
            }
        }

        if (delay is { } d && !_disposed)
        {
            _logger.LogInformation("A monitor didn't answer DDC/CI; asking again in {Seconds} s", (int)d.TotalSeconds);
            _ddcRetryTimer.Change(d, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Sets brightness or contrast (0–100 %) on one monitor or <see cref="AllMonitors"/> (phone sliders).</summary>
    public DisplayResult SetLevel(string monitor, byte code, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var writes = new List<(string Id, uint Raw)>();
        DisplayResult result;
        lock (_lock)
        {
            if (_lockedBy is not null)
            {
                return DisplayResult.Locked;
            }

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
                var raw = (uint)Math.Round(percent * Reading(m.Scan, code)!.Value.Maximum / 100.0);
                m.Queued(code, raw);
                writes.Add((m.Scan.Id, raw));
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

    /// <summary>Turns screens on or off over DDC/CI (D6) (phone switch). Windows keeps running and still sees the monitor.</summary>
    public DisplayResult SetPower(string monitor, bool on)
    {
        var writes = new List<(string Id, uint Value)>();
        DisplayResult result;
        lock (_lock)
        {
            if (_lockedBy is not null)
            {
                return DisplayResult.Locked;
            }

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
                var value = on ? MccsCapabilities.PowerOn : m.Scan.PowerOffValue!.Value;
                m.Queued(MccsCapabilities.PowerMode, value);
                writes.Add((m.Scan.Id, value));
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
                ScheduleRescanAfterPowerOn();
            }
        }

        return result;
    }

    /// <summary>
    /// Writes a raw VCP value to one monitor, even while locked and even if the last scan got no DDC/CI answer
    /// (a monitor in standby often doesn't answer, but still accepts "turn on"). For privacy mode and presets.
    /// </summary>
    public bool Apply(string monitorId, byte code, uint raw)
    {
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            if (m is null)
            {
                return false;
            }

            m.Queued(code, raw);
        }

        Writer(monitorId).Enqueue(code, raw);
        Publish();
        if (code == MccsCapabilities.PowerMode && raw == MccsCapabilities.PowerOn)
        {
            ScheduleRescanAfterPowerOn();
        }

        return true;
    }

    /// <summary>
    /// The monitor's values right now, in its own scale: read from the monitor once pending writes are done,
    /// falling back to the last known value for anything it doesn't answer. Slow (DDC/CI); call off the UI thread.
    /// </summary>
    public async Task<MonitorLevels> ReadLevelsAsync(string monitorId)
    {
        MonitorLevels known;
        bool ddc;
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            if (m is null)
            {
                return default;
            }

            known = m.Levels;
            ddc = m.Scan.Ddc;
        }

        if (!ddc)
        {
            return known;
        }

        await FlushAsync();
        return await Task.Run(() =>
        {
            var brightness = known.Brightness is null ? null : _backend.GetVcp(monitorId, MccsCapabilities.Brightness)?.Current;
            var contrast = known.Contrast is null ? null : _backend.GetVcp(monitorId, MccsCapabilities.Contrast)?.Current;
            var power = _backend.GetVcp(monitorId, MccsCapabilities.PowerMode)?.Current;
            return new MonitorLevels(
                brightness ?? known.Brightness,
                contrast ?? known.Contrast,
                power is { } p ? p == MccsCapabilities.PowerOn : known.On);
        });
    }

    /// <summary>Reads one value straight from the monitor (privacy mode's watchdog). Null when it doesn't answer.</summary>
    public Task<uint?> ReadAsync(string monitorId, byte code) =>
        Task.Run(() => _backend.GetVcp(monitorId, code)?.Current);

    /// <summary>Refuses phone changes (<c>privacy_on</c>) until <see cref="Unlock"/>. Shown to the phone as <c>locked</c>.</summary>
    public void Lock(string owner)
    {
        lock (_lock)
        {
            _lockedBy = owner;
        }

        Publish();
    }

    public void Unlock()
    {
        lock (_lock)
        {
            _lockedBy = null;
        }

        Publish();
    }

    /// <summary>Waits until every queued write was sent.</summary>
    public async Task FlushAsync()
    {
        for (var i = 0; i < 1000; i++)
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

    public void Dispose()
    {
        _disposed = true;
        _backend.DisplaysChanged -= OnDisplaysChanged;
        _rescanTimer.Dispose();
        _ddcRetryTimer.Dispose();
    }

    private static VcpReading? Reading(MonitorScan scan, byte code) =>
        code == MccsCapabilities.Brightness ? scan.Brightness : code == MccsCapabilities.Contrast ? scan.Contrast : null;

    private static RemoteReply Reply(DisplayResult result) => result switch
    {
        DisplayResult.Ok => RemoteReply.Ok(),
        DisplayResult.UnknownMonitor => RemoteReply.Fail("unknown_monitor", 404),
        DisplayResult.NoDdc => RemoteReply.Fail("no_ddc", 409),
        DisplayResult.Locked => RemoteReply.Fail("privacy_on", 409),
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

    private void ScheduleRescanAfterPowerOn()
    {
        // A monitor that was off may come back with new handles (and its own idea of brightness).
        if (!_disposed)
        {
            _rescanTimer.Change(RescanAfterPowerOn, Timeout.InfiniteTimeSpan);
        }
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

    /// <summary>
    /// Reads back what a burst of writes set (called by the monitor's writer once its queue is empty) and records
    /// whether the monitor confirmed it. The values shown become what the monitor reports.
    /// </summary>
    private void Verify(string id, Dictionary<byte, uint> written)
    {
        var wrong = new List<string>();
        var silent = new List<string>();
        var actual = new Dictionary<byte, uint>();
        foreach (var (code, expected) in written)
        {
            VcpReading? reading;
            try
            {
                reading = _backend.GetVcp(id, code);
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Reading back VCP {Code:X2} from {Monitor} failed", code, id);
                reading = null;
            }

            if (reading is not { } r)
            {
                silent.Add(CodeName(code));
                continue;
            }

            if (code != MccsCapabilities.PowerMode)
            {
                actual[code] = r.Current; // power isn't taken over: a monitor that was just told "on" needs a few seconds
            }

            var matches = code == MccsCapabilities.PowerMode
                ? (expected == MccsCapabilities.PowerOn) == (r.Current == MccsCapabilities.PowerOn)
                : r.Current == expected;
            if (!matches)
            {
                wrong.Add($"{CodeName(code)} reads {r.Current}, not {expected}");
            }
        }

        string state;
        string detail;
        if (wrong.Count == 0 && silent.Count == 0)
        {
            state = "confirmed";
            detail = "The monitor reported the new values back.";
        }
        else
        {
            state = "not_confirmed";
            detail = string.Join("; ", wrong.Concat(silent.Count == 0 ? [] : ["no answer when asked for " + string.Join(", ", silent)]))
                + (silent.Contains("power") ? " (many monitors don't answer while in standby)." : ".");
            _logger.LogInformation("Monitor {Monitor} didn't confirm the change: {Detail}", id, detail);
        }

        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == id);
            if (m is null)
            {
                return;
            }

            foreach (var (code, value) in actual)
            {
                m.Track(code, value); // show what the monitor says, not what was asked
            }

            m.Verified = state;
            m.VerifyDetail = detail;
        }

        Publish();
    }

    private static string CodeName(byte code) => code switch
    {
        MccsCapabilities.Brightness => "brightness",
        MccsCapabilities.Contrast => "contrast",
        MccsCapabilities.PowerMode => "power",
        _ => $"VCP {code:X2}",
    };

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
        lock (_publishLock)
        {
            object section;
            lock (_lock)
            {
                section = new
                {
                    scanning = _scanning,
                    locked = _lockedBy,
                    monitors = _monitors.Select(m => new
                    {
                        id = m.Scan.Id,
                        name = m.Scan.Name,
                        primary = m.Scan.Primary,
                        connection = m.Scan.Connection,
                        ddc = m.Scan.Ddc,
                        noDdcReason = m.Scan.NoDdcReason,
                        ddcRetrying = _ddcRetryPending && MayAnswerLater(m.Scan),
                        brightness = m.BrightnessPercent,
                        contrast = m.ContrastPercent,
                        canTurnOff = m.Scan.PowerOffValue is not null,
                        on = m.On,
                        error = m.Error,
                        verified = m.Verified,
                        verifyDetail = m.VerifyDetail,
                    }).ToList(),
                };
            }

            _state.Publish(Section, section);
        }
    }

    private sealed class MonitorState(MonitorScan scan)
    {
        public MonitorScan Scan { get; } = scan;

        public uint? Brightness { get; private set; } = scan.Brightness?.Current;

        public uint? Contrast { get; private set; } = scan.Contrast?.Current;

        public bool? On { get; private set; } = scan.PoweredOn;

        public string? Error { get; set; }

        /// <summary>
        /// "confirmed" / "not_confirmed" after the last writes were read back; null before any write and while new writes
        /// wait to be read back (an earlier "confirmed" says nothing about a new value).
        /// </summary>
        public string? Verified { get; set; }

        public string? VerifyDetail { get; set; }

        public int? BrightnessPercent => Percent(Brightness, Scan.Brightness);

        public int? ContrastPercent => Percent(Contrast, Scan.Contrast);

        public MonitorLevels Levels => new(Brightness, Contrast, On);

        /// <summary>A value about to be written: shown at once, and not verified until it's read back.</summary>
        public void Queued(byte code, uint raw)
        {
            Track(code, raw);
            Verified = null;
            VerifyDetail = null;
        }

        public void Track(byte code, uint raw)
        {
            if (code == MccsCapabilities.Brightness && Scan.Brightness is not null)
            {
                Brightness = raw;
            }
            else if (code == MccsCapabilities.Contrast && Scan.Contrast is not null)
            {
                Contrast = raw;
            }
            else if (code == MccsCapabilities.PowerMode)
            {
                On = raw == MccsCapabilities.PowerOn;
            }
        }

        private static int? Percent(uint? raw, VcpReading? reading) =>
            raw is { } r && reading is { Maximum: > 0 } scale ? (int)Math.Round(Math.Min(r, scale.Maximum) * 100.0 / scale.Maximum) : null;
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
            // What this burst wrote successfully: read back once the queue is empty (still "busy" meanwhile, so
            // FlushAsync waits for the check too).
            var written = new Dictionary<byte, uint>();
            while (true)
            {
                byte code;
                uint value;
                var verify = false;
                lock (_pending)
                {
                    if (_pending.Count == 0)
                    {
                        if (written.Count == 0)
                        {
                            _running = false;
                            return;
                        }

                        verify = true;
                        code = 0;
                        value = 0;
                    }
                    else
                    {
                        code = _pending.ContainsKey(MccsCapabilities.PowerMode) ? MccsCapabilities.PowerMode : _pending.Keys.First();
                        value = _pending[code];
                        _pending.Remove(code);
                    }
                }

                if (verify)
                {
                    try
                    {
                        owner.Verify(monitorId, new Dictionary<byte, uint>(written));
                    }
                    catch (Exception e)
                    {
                        owner._logger.LogDebug(e, "Checking monitor {Monitor} failed", monitorId);
                    }

                    written.Clear();
                    continue; // new values may have arrived meanwhile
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

                if (ok)
                {
                    written[code] = value;
                }

                owner.OnWritten(monitorId, code, value, ok);
                await Task.Delay(owner._writeGap);
            }
        }
    }
}
