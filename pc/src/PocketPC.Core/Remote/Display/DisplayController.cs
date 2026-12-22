using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Privacy;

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
/// hardware controls (DDC/CI), and brightness through Windows dimming (the colour table) where the monitor's own
/// brightness can't be used. Publishes the <c>display</c> section and handles the <c>display.*</c> commands.
/// <para>
/// DDC/CI is slow (each write needs ~50 ms of quiet afterwards), so writes are queued per monitor and coalesced:
/// while a slider is being dragged, only the latest value is written next. Values are shown to the phone at once
/// (optimistically); a write the monitor refuses is tried twice more, then reported in the section's <c>error</c>
/// with Windows' reason in <c>errorDetail</c>.
/// </para>
/// <para>
/// Values are kept in the monitor's own scale, so privacy mode can put back exactly what was there.
/// While privacy mode holds the <see cref="Lock"/>, phone commands are refused with <c>privacy_on</c>.
/// </para>
/// <para>
/// Verify, never assume: after each burst of writes the monitor is given a moment, then asked for the values again;
/// a value it doesn't report is written once more and asked again. The section's <c>verified</c> says whether it
/// confirmed them ("confirmed", or "not_confirmed" with <c>verifyDetail</c>).
/// A monitor that doesn't answer DDC/CI at a scan (it happens now and then, e.g. right after Windows starts) is asked
/// again after 5 s, 15 s, 1 min and 5 min (<c>ddcRetrying</c>), instead of staying "no DDC/CI" until the next display
/// change.
/// </para>
/// <para>
/// Brightness method per monitor (<see cref="BrightnessMethod"/>): "auto" uses the monitor's own brightness, unless
/// it refused or ignored brightness twice in a row (then Windows dimming, and the phone says why), or has no DDC/CI
/// brightness at all. Windows dimming scales the display's colour table, as far down as Windows accepts (never below
/// <see cref="LowestWindowsDimming"/>), reads it back, and remembers the table at 100 % in display.json so it can be
/// put back exactly: when the slider returns to 100 %, the method changes, no phone has been connected for a minute,
/// PocketPC quits (it's applied again at the next start), or safe mode / a crash restart / the emergency stop asks for
/// the screens back.
/// </para>
/// <para>
/// Windows HDR: with HDR on, Windows ignores the colour table (writing it "works" and reads back, but the screen doesn't
/// change). So the colour mode of each screen is read (<see cref="IColorModeControl"/>) at each scan, before each
/// dimming and every few seconds: with HDR off the colour table is used (it only counts when it reads back and HDR is
/// still off); with HDR on, Windows' own "SDR content brightness" is lowered instead, read back, and put back exactly
/// the same ways. The PC can't see its own screen, so the phone asks once per screen and way whether the screen really
/// got darker (<c>display.confirmDimming</c>).
/// </para>
/// <para>
/// Windows HDR can also be switched off for a while and back on (<see cref="HoldHdrOffAsync"/>): while a phone streams
/// in SDR and asked for it (so the stream isn't washed out), and while privacy mode hides a screen through its colour
/// table. Each switch is remembered in display.json first, so HDR comes back on when the last owner lets go, at the
/// next start after a crash, and with the emergency stop. Only screens that had HDR on are touched.
/// </para>
/// </summary>
public sealed class DisplayController : IDisposable
{
    public const string Section = "display";
    public const string AllMonitors = "all";

    /// <summary>Tries per DDC/CI write before it counts as refused.</summary>
    public const int WriteAttempts = 3;

    /// <summary>Refused or ignored brightness bursts in a row before "auto" switches a monitor to Windows dimming.</summary>
    public const int FailuresBeforeSwitch = 2;

    /// <summary>Windows dimming never goes darker than this (privacy mode is the way to hide a screen).</summary>
    public const double LowestWindowsDimming = 0.2;

    /// <summary>Windows' lowest SDR content brightness, in nits (its slider at 0).</summary>
    public const int LowestSdrWhite = 80;

    /// <summary>Who switched Windows HDR off: a phone streaming in SDR.</summary>
    public const string StreamOwner = "stream";

    /// <summary>Who switched Windows HDR off: privacy mode (its colour tables do nothing while HDR is on).</summary>
    public const string PrivacyOwner = "privacy";

    /// <summary>No phone connected for this long: Windows dimming is put back (a short network drop doesn't flash the screen).</summary>
    public static readonly TimeSpan DefaultRestoreAfterDisconnect = TimeSpan.FromSeconds(60);

    /// <summary>How often each screen's colour mode (HDR on/off, SDR content brightness) is read.</summary>
    public static readonly TimeSpan DefaultColorCheckInterval = TimeSpan.FromSeconds(3);

    /// <summary>After an SDR stream ends, HDR is switched back on this much later (a reconnect doesn't flicker twice).</summary>
    public static readonly TimeSpan DefaultStreamHdrReleaseDelay = TimeSpan.FromSeconds(10);

    /// <summary>How long Windows gets to report an HDR switch (the screen goes black for a moment).</summary>
    public static readonly TimeSpan DefaultHdrSwitchWait = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan DefaultWriteGap = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a monitor gets after a burst of writes before it's asked for the values again.</summary>
    public static readonly TimeSpan DefaultSettleDelay = TimeSpan.FromMilliseconds(250);

    public static readonly IReadOnlyList<TimeSpan> DefaultDdcRetryDelays =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    private const double DimmingStep = 0.05;
    private static readonly TimeSpan RescanDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RescanAfterPowerOn = TimeSpan.FromSeconds(3);

    private readonly IDisplayBackend _backend;
    private readonly IGammaControl? _gamma;
    private readonly IColorModeControl? _colorMode;
    private readonly IGammaRangeSetting? _gammaRange;
    private readonly DisplayStore _store;
    private readonly RemoteStateHub _state;
    private readonly RemoteCommandRouter _commands;
    private readonly ILogger _logger;
    private readonly TimeSpan _writeGap;
    private readonly TimeSpan _settle;
    private readonly IReadOnlyList<TimeSpan> _ddcRetryDelays;
    private readonly object _lock = new();

    // One colour-table change at a time (slider, reconcile, quitting): each reads the table, then writes it.
    private readonly object _gammaLock = new();

    // One HDR switch at a time (holds and releases): each reads the colour mode, switches, then waits for Windows.
    private readonly object _hdrLock = new();

    // Builds and publishes in one go, so a section built earlier can never be published after a newer one.
    private readonly object _publishLock = new();
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Dictionary<string, MonitorWriter> _writers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _brightnessFailures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _lastBrightness = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _dimmingRequested = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _dimmingErrors = new(StringComparer.Ordinal);

    // Each screen's colour mode as last read (null: couldn't be read, or no colour mode control).
    private readonly Dictionary<string, DisplayColorMode?> _colorModes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _hdrErrors = new(StringComparer.Ordinal);
    private readonly Timer _rescanTimer;
    private readonly Timer _ddcRetryTimer;
    private readonly Timer _disconnectTimer;
    private readonly Timer _colorTimer;
    private readonly Timer _streamHdrTimer;
    private readonly TimeSpan _restoreAfterDisconnect;
    private readonly TimeSpan _streamHdrReleaseDelay;
    private readonly TimeSpan _hdrSwitchWait;
    private List<MonitorState> _monitors = [];
    private bool _scanning;
    private string? _lockedBy;
    private int _ddcRetries;
    private bool _ddcRetryPending;
    private bool _resetDimming;
    private bool _streamHold;
    private bool _scannedOnce;
    private int _checkingColor;
    private bool _disposed;

    /// <param name="writeGap">Quiet time after each DDC/CI write (and the base of the retry waits).</param>
    /// <param name="settleDelay">
    /// How long a monitor gets before it's asked for what was just written. Defaults to
    /// <see cref="DefaultSettleDelay"/>, or to <paramref name="writeGap"/> when that is given (tests run fast).
    /// </param>
    /// <param name="gamma">The colour tables, for Windows dimming; null: only the monitor's own brightness.</param>
    /// <param name="settingsPath">display.json; null keeps the brightness methods in memory only.</param>
    /// <param name="resetDimmingOnStart">Safe mode or a crash: put back any Windows dimming instead of applying it again.</param>
    /// <param name="colorMode">Windows HDR and SDR content brightness per screen; null: every screen counts as SDR.</param>
    /// <param name="gammaRange">Windows' limit on colour-table dimming (GdiIcmGammaRange), to allow darker dimming.</param>
    /// <param name="restoreAfterDisconnect">No phone connected for this long puts Windows dimming back.</param>
    /// <param name="colorCheckInterval">How often colour modes are read; <see cref="Timeout.InfiniteTimeSpan"/>: only at scans and changes.</param>
    /// <param name="streamHdrReleaseDelay">HDR comes back on this long after the last SDR stream ended.</param>
    /// <param name="hdrSwitchWait">How long Windows gets to report an HDR switch.</param>
    public DisplayController(
        IDisplayBackend backend,
        RemoteControl remote,
        ILogger? logger = null,
        TimeSpan? writeGap = null,
        IReadOnlyList<TimeSpan>? ddcRetryDelays = null,
        TimeSpan? settleDelay = null,
        IGammaControl? gamma = null,
        string? settingsPath = null,
        bool resetDimmingOnStart = false,
        IColorModeControl? colorMode = null,
        IGammaRangeSetting? gammaRange = null,
        TimeSpan? restoreAfterDisconnect = null,
        TimeSpan? colorCheckInterval = null,
        TimeSpan? streamHdrReleaseDelay = null,
        TimeSpan? hdrSwitchWait = null)
    {
        _backend = backend;
        _gamma = gamma;
        _colorMode = colorMode;
        _gammaRange = gammaRange;
        _restoreAfterDisconnect = restoreAfterDisconnect ?? DefaultRestoreAfterDisconnect;
        _streamHdrReleaseDelay = streamHdrReleaseDelay ?? DefaultStreamHdrReleaseDelay;
        _hdrSwitchWait = hdrSwitchWait ?? DefaultHdrSwitchWait;
        _state = remote.State;
        _commands = remote.Commands;
        _logger = logger ?? NullLogger.Instance;
        _writeGap = writeGap ?? DefaultWriteGap;
        _settle = settleDelay ?? writeGap ?? DefaultSettleDelay;
        _ddcRetryDelays = ddcRetryDelays ?? DefaultDdcRetryDelays;
        _resetDimming = resetDimmingOnStart;
        _store = new DisplayStore(settingsPath);
        if (_store.LoadError is not null)
        {
            _logger.LogWarning("display.json couldn't be read ({Error}); starting with defaults (copy kept as display.json.bad)", _store.LoadError);
        }

        _rescanTimer = new Timer(_ => _ = RescanAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _ddcRetryTimer = new Timer(_ => _ = RescanCoreAsync(retry: true), null, Timeout.Infinite, Timeout.Infinite);
        _disconnectTimer = new Timer(_ => OnNoPhoneForAWhile(), null, Timeout.Infinite, Timeout.Infinite);
        _colorTimer = new Timer(_ => CheckColorModes(), null, Timeout.Infinite, Timeout.Infinite);
        _streamHdrTimer = new Timer(_ => _ = ReleaseHdrAsync(StreamOwner), null, Timeout.Infinite, Timeout.Infinite);
        _backend.DisplaysChanged += OnDisplaysChanged;
        _state.ListenersChanged += OnListenersChanged;

        remote.Commands.Register("display.setBrightness", call => Task.FromResult(LevelCommand(call, MccsCapabilities.Brightness)));
        remote.Commands.Register("display.setContrast", call => Task.FromResult(LevelCommand(call, MccsCapabilities.Contrast)));
        remote.Commands.Register("display.setPower", call => Task.FromResult(PowerCommand(call)));
        remote.Commands.Register("display.setBrightnessMethod", call => Task.FromResult(BrightnessMethodCommand(call)));
        remote.Commands.Register("display.refresh", async _ =>
        {
            ForgetIgnoredBrightness();
            await RescanAsync();
            return RemoteReply.Ok();
        });
        remote.Commands.Register("display.confirmDimming", call => Task.FromResult(
            Reply(ConfirmDimming(call.GetString("monitor", 64), call.GetBool("worked")))));
        remote.Commands.Register("display.allowDarkerDimming", _ => AllowDarkerDimmingAsync());

        var every = colorCheckInterval ?? DefaultColorCheckInterval;
        if (_colorMode is not null && every > TimeSpan.Zero && every != Timeout.InfiniteTimeSpan)
        {
            _colorTimer.Change(every, every);
        }

        Publish();
        OnListenersChanged(this, EventArgs.Empty); // no phone yet: the countdown to put dimming back starts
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

    /// <summary>Current brightness/contrast in percent (null when unknown or unsupported) and on/off, over DDC/CI.</summary>
    public (int? Brightness, int? Contrast, bool? On) CurrentValues(string monitorId)
    {
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            return m is null ? (null, null, null) : (m.BrightnessPercent, m.ContrastPercent, m.On);
        }
    }

    /// <summary>How the brightness slider changes this monitor now; null when it can't (no DDC/CI and no Windows dimming).</summary>
    public BrightnessMethod? BrightnessVia(string monitorId)
    {
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            return m is null ? null : Via(m.Scan);
        }
    }

    /// <summary>The Windows dimming level in use on a monitor (1 = none).</summary>
    public double WindowsDimming(string monitorId)
    {
        lock (_lock)
        {
            return _store.Dimming.TryGetValue(monitorId, out var saved) ? saved.Level : 1;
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

    /// <summary>
    /// Switches Windows HDR back on where an earlier run switched it off for a stream (it ended with that run) or for
    /// an owner this version doesn't know, then finds the monitors. Privacy mode's own switch is left to privacy mode.
    /// </summary>
    public async Task StartAsync()
    {
        await Task.Run(() => ReleaseHdr(owner: null, keep: PrivacyOwner));
        await RescanAsync();
    }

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

            // HDR on or off decides how Windows dimming works: read before anything is decided from this scan.
            var modes = scans.Select(s => (s.Id, Mode: s.GdiDevice is { Length: > 0 } gdi ? ReadColorMode(gdi) : null)).ToList();
            lock (_lock)
            {
                _monitors = scans
                    .OrderByDescending(s => s.Primary).ThenBy(s => s.Left).ThenBy(s => s.Top)
                    .Select(s => new MonitorState(s))
                    .ToList();
                _scannedOnce = true;
                _colorModes.Clear();
                if (_colorMode is not null)
                {
                    foreach (var (id, mode) in modes)
                    {
                        _colorModes[id] = mode;
                    }
                }
            }

            scanned = true;
            _logger.LogInformation("Monitors{Retry}: {Monitors}", retry ? " (DDC/CI retry)" : "", scans.Count == 0
                ? "none found"
                : string.Join("; ", scans.Select(s => $"{s.Name} ({s.Connection ?? "?"}): " + (s.Ddc
                    ? $"DDC/CI, brightness {(s.Brightness is null ? "no" : "yes")}, contrast {(s.Contrast is null ? "no" : "yes")}, off {(s.PowerOffValue is null ? "no" : "yes")}"
                    : "no DDC/CI (" + s.NoDdcReason + ")")
                    + ", " + ColorModeText(modes.FirstOrDefault(m => m.Id == s.Id).Mode)
                    + ", brightness slider: " + (BrightnessVia(s.Id) is { } via ? MethodName(via) + DimmingWayText(s.Id, via) : "none"))));
            ScheduleDdcRetry(scans);
            ReconcileDimming();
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

    /// <summary>
    /// Sets brightness or contrast (0–100 %) on one monitor or <see cref="AllMonitors"/> (phone sliders). Brightness
    /// goes through each monitor's own method (its DDC/CI brightness, or Windows dimming).
    /// </summary>
    public DisplayResult SetLevel(string monitor, byte code, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var writes = new List<(string Id, uint Raw)>();
        var dims = new List<(string Id, double Level)>();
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
            if (code == MccsCapabilities.Brightness)
            {
                foreach (var m in targets)
                {
                    switch (Via(m.Scan))
                    {
                        case BrightnessMethod.Monitor:
                            var raw = (uint)Math.Round(percent * m.Scan.Brightness!.Value.Maximum / 100.0);
                            m.Queued(code, raw);
                            writes.Add((m.Scan.Id, raw));
                            _lastBrightness[m.Scan.Id] = percent;
                            break;
                        case BrightnessMethod.Windows:
                            var level = Math.Max(percent / 100.0, LowestWindowsDimming);
                            _dimmingRequested[m.Scan.Id] = Math.Max(level, KnownFloor(m.Scan.Id));
                            dims.Add((m.Scan.Id, level));
                            m.Verified = null; // a DDC/CI read-back says nothing about the dimming
                            m.VerifyDetail = null;
                            _lastBrightness[m.Scan.Id] = percent;
                            break;
                    }
                }

                result = writes.Count + dims.Count > 0 ? DisplayResult.Ok : ddc.Count == 0 ? DisplayResult.NoDdc : DisplayResult.NotSupported;
            }
            else
            {
                var capable = ddc.Where(m => Reading(m.Scan, code) is { Maximum: > 0 }).ToList();
                result = capable.Count > 0 ? DisplayResult.Ok : ddc.Count == 0 ? DisplayResult.NoDdc : DisplayResult.NotSupported;
                foreach (var m in capable)
                {
                    var raw = (uint)Math.Round(percent * Reading(m.Scan, code)!.Value.Maximum / 100.0);
                    m.Queued(code, raw);
                    writes.Add((m.Scan.Id, raw));
                }
            }
        }

        foreach (var (id, raw) in writes)
        {
            Writer(id).Enqueue(code, raw);
        }

        foreach (var (id, level) in dims)
        {
            Writer(id).EnqueueDimming(level);
        }

        if (writes.Count + dims.Count > 0)
        {
            Publish();
        }

        return result;
    }

    /// <summary>
    /// Picks how one monitor's brightness slider works. Leaving Windows dimming puts the colour table back to 100 %.
    /// "auto" (and "monitor") also forget that the monitor ignored brightness before, so it's tried again.
    /// </summary>
    public DisplayResult SetBrightnessMethod(string monitorId, BrightnessMethod method)
    {
        BrightnessMethod? before;
        BrightnessMethod? after;
        lock (_lock)
        {
            if (_lockedBy is not null)
            {
                return DisplayResult.Locked;
            }

            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            if (m is null)
            {
                return DisplayResult.UnknownMonitor;
            }

            if ((method == BrightnessMethod.Monitor && !CanMonitor(m.Scan)) || (method == BrightnessMethod.Windows && !CanWindows(m.Scan)))
            {
                return m.Scan.Ddc || method == BrightnessMethod.Windows ? DisplayResult.NotSupported : DisplayResult.NoDdc;
            }

            before = Via(m.Scan);
            if (method == BrightnessMethod.Windows)
            {
                _store.Methods[monitorId] = method;
            }
            else
            {
                if (method == BrightnessMethod.Auto)
                {
                    _store.Methods.Remove(monitorId);
                }
                else
                {
                    _store.Methods[monitorId] = method;
                }

                _store.IgnoresBrightness.Remove(monitorId);
            }

            _brightnessFailures.Remove(monitorId);
            m.ClearNotes();
            after = Via(m.Scan);
            SaveStore();
        }

        if (before == BrightnessMethod.Windows && after != BrightnessMethod.Windows)
        {
            Writer(monitorId).EnqueueDimming(1);
        }

        Publish();
        return DisplayResult.Ok;
    }

    /// <summary>Puts back every Windows dimming (the ways back after a lockout). Returns how many screens it undid.</summary>
    public int ClearWindowsDimming()
    {
        List<string> ids;
        lock (_lock)
        {
            if (_lockedBy is not null)
            {
                return 0;
            }

            var present = _monitors.Select(m => m.Scan.Id).ToHashSet(StringComparer.Ordinal);
            ids = _store.Dimming.Keys.Where(present.Contains).ToList();
            foreach (var id in ids)
            {
                _dimmingRequested[id] = 1;
            }
        }

        foreach (var id in ids)
        {
            Writer(id).EnqueueDimming(1);
        }

        if (ids.Count > 0)
        {
            Publish();
        }

        return ids.Count;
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

        // Privacy mode has put its colour tables back: check Windows dimming is as it should be.
        _ = Task.Run(ReconcileDimming);

        // Turned off from the PC with no phone connected: the dimming that's back goes again after the usual wait.
        if (!_disposed && _state.ListenerCount == 0)
        {
            _disconnectTimer.Change(_restoreAfterDisconnect, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Waits until every queued write (and its check) was done.</summary>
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

    /// <summary>
    /// Stops; Windows dimming is put back to 100 % (it's PocketPC's doing, and it's applied again at the next start),
    /// unless privacy mode holds the screens.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _backend.DisplaysChanged -= OnDisplaysChanged;
        _state.ListenersChanged -= OnListenersChanged;
        _rescanTimer.Dispose();
        _ddcRetryTimer.Dispose();
        _disconnectTimer.Dispose();
        _colorTimer.Dispose();
        _streamHdrTimer.Dispose();
        try
        {
            // A stream's HDR switch ends with PocketPC (privacy mode's stays while privacy mode does). First, so the
            // SDR content brightness below is put back with HDR on, where Windows keeps it.
            ReleaseHdr(StreamOwner);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Switching Windows HDR back on at exit failed");
        }

        try
        {
            PutBackDimmingForExit();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Putting back Windows dimming on exit failed");
        }
    }

    // ---- Brightness methods ----

    public static string MethodName(BrightnessMethod method) => method switch
    {
        BrightnessMethod.Monitor => "monitor",
        BrightnessMethod.Windows => "windows",
        _ => "auto",
    };

    private static bool CanMonitor(MonitorScan scan) => scan.Ddc && scan.Brightness is { Maximum: > 0 };

    /// <summary>
    /// Whether Windows dimming can change this screen: with HDR on through the SDR content brightness, otherwise through
    /// the colour table. Call with the lock held.
    /// </summary>
    private bool CanWindows(MonitorScan scan) =>
        !string.IsNullOrEmpty(scan.GdiDevice)
        && scan.NoDdcReason?.StartsWith("virtual", StringComparison.Ordinal) != true
        && (Way(scan.Id) == DimmingWay.SdrWhite || _gamma is { GammaSupported: true });

    /// <summary>How Windows dimming changes this screen now. Call with the lock held.</summary>
    private DimmingWay Way(string id) =>
        _colorModes.GetValueOrDefault(id) is { HdrOn: true } ? DimmingWay.SdrWhite : DimmingWay.ColorTable;

    /// <summary>How the brightness slider changes this monitor. Call with the lock held.</summary>
    private BrightnessMethod? Via(MonitorScan scan)
    {
        var canMonitor = CanMonitor(scan);
        var canWindows = CanWindows(scan);
        var choice = _store.ChoiceFor(scan.Id);
        if (choice == BrightnessMethod.Monitor && canMonitor)
        {
            return BrightnessMethod.Monitor;
        }

        if (choice == BrightnessMethod.Windows && canWindows)
        {
            return BrightnessMethod.Windows;
        }

        if (canMonitor && !(choice == BrightnessMethod.Auto && canWindows && _store.IgnoresBrightness.Contains(scan.Id)))
        {
            return BrightnessMethod.Monitor;
        }

        return canWindows ? BrightnessMethod.Windows : canMonitor ? BrightnessMethod.Monitor : null;
    }

    /// <summary>The lowest Windows dimming known to work on a monitor. Call with the lock held.</summary>
    private double KnownFloor(string id) =>
        Math.Max(LowestWindowsDimming, (Way(id) == DimmingWay.SdrWhite ? SdrWhiteFloor(id) : _store.WindowsFloor.TryGetValue(id, out var floor) ? floor : null) ?? 0);

    /// <summary>
    /// With HDR on: the lowest level the SDR content brightness allows (80 nits of what it is at 100 %), or null when
    /// unknown. Call with the lock held.
    /// </summary>
    private double? SdrWhiteFloor(string id)
    {
        var full = _store.Dimming.TryGetValue(id, out var saved) && saved.SdrWhiteBase is > 0
            ? saved.SdrWhiteBase
            : _colorModes.GetValueOrDefault(id)?.SdrWhiteNits;
        return full is > 0 and var nits ? Math.Min(1, (double)LowestSdrWhite / nits) : null;
    }

    private static string ColorModeText(DisplayColorMode? mode) => mode switch
    {
        null => "colour mode unknown",
        { HdrOn: true } => "HDR on" + (mode.SdrWhiteNits is { } nits ? $" (SDR content brightness {nits} nits)" : ""),
        { WideColorOn: true } => "wide colour",
        { HdrSupported: true } => "SDR (HDR available)",
        _ => "SDR",
    };

    private string DimmingWayText(string id, BrightnessMethod via)
    {
        if (via != BrightnessMethod.Windows)
        {
            return "";
        }

        lock (_lock)
        {
            return Way(id) == DimmingWay.SdrWhite ? " (SDR content brightness)" : " (colour table)";
        }
    }

    private void ForgetIgnoredBrightness()
    {
        lock (_lock)
        {
            var notSeen = _store.DimmingSeen.Where(s => !s.Value).Select(s => s.Key).ToList();
            if (_store.IgnoresBrightness.Count == 0 && _brightnessFailures.Count == 0 && notSeen.Count == 0)
            {
                return;
            }

            // "Find screens again" after changing the monitor's menu (or a setting): try its own brightness again,
            // and ask again whether Windows dimming shows.
            _store.IgnoresBrightness.Clear();
            _brightnessFailures.Clear();
            foreach (var key in notSeen)
            {
                _store.DimmingSeen.Remove(key);
            }

            SaveStore();
        }
    }

    /// <summary>
    /// A brightness write the monitor refused, or one it didn't report back. Twice in a row on "auto": Windows
    /// dimming from now on, at the brightness last asked for. Called from the monitor's writer.
    /// </summary>
    private void NoteBrightnessFailure(string id)
    {
        string name;
        int percent;
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == id);
            if (m is null)
            {
                return;
            }

            var count = _brightnessFailures[id] = _brightnessFailures.GetValueOrDefault(id) + 1;
            if (count < FailuresBeforeSwitch || _lockedBy is not null || _store.ChoiceFor(id) != BrightnessMethod.Auto
                || !CanWindows(m.Scan) || !_store.IgnoresBrightness.Add(id))
            {
                return;
            }

            _brightnessFailures.Remove(id);
            m.ClearNotes();
            name = m.Scan.Name;
            percent = _lastBrightness.GetValueOrDefault(id, 100);
            _dimmingRequested[id] = Math.Max(Math.Max(percent / 100.0, LowestWindowsDimming), KnownFloor(id));
            SaveStore();
        }

        _logger.LogWarning("{Monitor} refused or ignored brightness over DDC/CI twice; its slider uses Windows dimming now", name);
        _commands.LogLocal("automatic", "display.brightnessMethod", $"{name} ignored brightness over DDC/CI; using Windows dimming");
        Writer(id).EnqueueDimming(Math.Max(percent / 100.0, LowestWindowsDimming));
        Publish();
    }

    private void NoteBrightnessConfirmed(string id)
    {
        lock (_lock)
        {
            _brightnessFailures.Remove(id);
        }
    }

    // ---- Windows dimming (colour tables, or the SDR content brightness with HDR on) ----

    /// <summary>
    /// Dims one monitor to <paramref name="requested"/> (0 … 1): with HDR off through its colour table, with HDR on
    /// through Windows' SDR content brightness (HDR on or off is read now, not taken from the last scan). The requested
    /// level if Windows takes it, else the nearest brighter one it takes, read back each time. 1 puts back what was
    /// there at 100 %. Called from the monitor's writer.
    /// </summary>
    private void ApplyDimming(string id, double requested)
    {
        MonitorScan? scan;
        lock (_lock)
        {
            scan = _monitors.FirstOrDefault(x => x.Scan.Id == id)?.Scan;
        }

        if ((_gamma is null && _colorMode is null) || scan?.GdiDevice is not { Length: > 0 } gdi)
        {
            lock (_lock)
            {
                _dimmingRequested.Remove(id);
            }

            Publish();
            return;
        }

        var mode = ReadColorMode(gdi);
        if (_colorMode is not null)
        {
            lock (_lock)
            {
                _colorModes[id] = mode;
            }
        }

        string? error;
        var level = Math.Clamp(requested, LowestWindowsDimming, 1);
        lock (_gammaLock)
        {
            error = mode is { HdrOn: true } ? DimWithSdrWhite(id, gdi, level, mode) : DimWithColorTable(id, gdi, level);
        }

        lock (_lock)
        {
            _dimmingRequested.Remove(id);
            if (error is null)
            {
                _dimmingErrors.Remove(id);
            }
            else
            {
                _dimmingErrors[id] = error;
            }
        }

        if (error is not null)
        {
            _logger.LogInformation("Windows dimming on {Monitor}: {Error}", scan.Name, error);
        }

        Publish();
    }

    /// <summary>
    /// HDR off: scales the colour table. It only counts when the display reads it back. An SDR content brightness PocketPC
    /// lowered while HDR was on is put back (now, or once HDR is on again). Returns the error, or null. Call with the
    /// colour-table lock held.
    /// </summary>
    private string? DimWithColorTable(string id, string gdi, double level)
    {
        SavedDimming? saved;
        lock (_lock)
        {
            _store.Dimming.TryGetValue(id, out saved);
        }

        if (saved is { SdrWhiteSet: { } set, SdrWhiteBase: { } sdrBase })
        {
            PutBackSdrWhite(id, gdi, sdrBase, set);
            lock (_lock)
            {
                saved.SdrWhiteSet = null;
                saved.SdrWhiteBase = null;
                if (!saved.HasBase)
                {
                    _store.Dimming.Remove(id);
                }

                SaveStore();
            }
        }

        if (_gamma is null)
        {
            return level >= 0.995 ? null : "gamma_unavailable";
        }

        var current = ReadRamp(gdi);
        if (current is null)
        {
            return "gamma_unreadable";
        }

        // Still our dimming: scale the same table. Otherwise (first time, HDR was on, or something else set the table
        // since, e.g. Night light or a colour tool): dim from what's there now.
        var savedBase = GammaRamp.FromBase64(saved?.Base);
        var ours = savedBase is not null && saved!.TableLevel is { } tableLevel && GammaRamp.Matches(current, GammaRamp.Scale(savedBase, tableLevel));
        var baseRamp = ours ? savedBase! : current;
        string? error = null;
        double? applied = null;
        if (level >= 0.995)
        {
            applied = WriteRamp(gdi, baseRamp) ? 1 : null;
            error = applied is null ? "gamma_refused" : null;
        }
        else
        {
            for (var candidate = level; candidate < 0.995; candidate = Math.Round(candidate + DimmingStep, 3))
            {
                if (WriteRamp(gdi, GammaRamp.Scale(baseRamp, candidate)))
                {
                    applied = candidate;
                    break;
                }
            }

            if (applied is null)
            {
                // Windows refused every darker table: leave the screen as it was at 100 %.
                WriteRamp(gdi, baseRamp);
                applied = 1;
                error = "gamma_refused";
            }
        }

        lock (_lock)
        {
            if (applied is { } done)
            {
                if (done < 0.995)
                {
                    _store.Dimming[id] = new SavedDimming { Level = done, Base = GammaRamp.ToBase64(baseRamp), TableLevel = done };
                }
                else
                {
                    _store.Dimming.Remove(id);
                }

                if (error == "gamma_refused" && level < 0.995)
                {
                    _store.WindowsFloor[id] = 1;
                }
                else if (done > level + 0.001)
                {
                    _store.WindowsFloor[id] = done; // the darkest Windows took
                }
                else if (_store.WindowsFloor.TryGetValue(id, out var floor) && done < floor - 0.001)
                {
                    _store.WindowsFloor.Remove(id); // the limit was lifted
                }

                SaveStore();
            }
        }

        return error;
    }

    /// <summary>
    /// HDR on: lowers Windows' SDR content brightness (the colour table does nothing while HDR is on). It only counts
    /// when Windows reads the new value back. A colour table PocketPC dimmed while HDR was off is put back, so it doesn't
    /// add up once HDR is off again. Returns the error, or null. Call with the colour-table lock held.
    /// </summary>
    private string? DimWithSdrWhite(string id, string gdi, double level, DisplayColorMode mode)
    {
        SavedDimming? saved;
        PendingSdrWhite? pending;
        lock (_lock)
        {
            _store.Dimming.TryGetValue(id, out saved);
            _store.SdrWhiteRestore.TryGetValue(id, out pending);
        }

        if (_gamma is not null && saved?.TableLevel is not null && PutBackColorTable(gdi, saved))
        {
            lock (_lock)
            {
                saved.TableLevel = null;
                saved.Base = null;
                if (!saved.HasBase)
                {
                    _store.Dimming.Remove(id);
                }

                SaveStore();
            }
        }

        if (mode.SdrWhiteNits is not { } current)
        {
            return "sdr_white_unreadable";
        }

        // Still our dimming: scale the same brightness. Otherwise (first time, or it was changed in Windows Settings
        // since): scale what's set now.
        var full = saved is { SdrWhiteSet: { } set, SdrWhiteBase: { } savedFull } && NearNits(current, set) ? savedFull
            : pending is not null && NearNits(current, pending.Set) ? pending.Nits
            : current;
        var target = level >= 0.995 ? full : Math.Max(LowestSdrWhite, (int)Math.Round(full * level));
        var ok = NearNits(current, target) || SetSdrWhite(gdi, target);
        double? applied = ok ? (level >= 0.995 || target >= full ? 1 : (double)target / full) : null;
        string? error = !ok ? "sdr_white_refused" : level < 0.995 && applied >= 0.995 ? "sdr_white_lowest" : null;
        lock (_lock)
        {
            if (pending is not null)
            {
                _store.SdrWhiteRestore.Remove(id); // taken over (or changed in Settings since)
            }

            if (applied is { } done)
            {
                if (done < 0.995)
                {
                    _store.Dimming[id] = new SavedDimming { Level = done, SdrWhiteBase = full, SdrWhiteSet = target };
                }
                else
                {
                    _store.Dimming.Remove(id);
                }
            }

            SaveStore();
        }

        return error;
    }

    /// <summary>
    /// Puts back a colour table PocketPC dimmed, if the display still holds it (something else's table is left alone).
    /// True when nothing of PocketPC's is left in the table. Call with the colour-table lock held.
    /// </summary>
    private bool PutBackColorTable(string gdi, SavedDimming saved)
    {
        if (GammaRamp.FromBase64(saved.Base) is not { } baseRamp || saved.TableLevel is not { } tableLevel)
        {
            return true;
        }

        var current = ReadRamp(gdi);
        if (current is null)
        {
            return false;
        }

        return !GammaRamp.Matches(current, GammaRamp.Scale(baseRamp, tableLevel)) || WriteRamp(gdi, baseRamp);
    }

    /// <summary>
    /// Puts back an SDR content brightness PocketPC lowered. Windows keeps it only while HDR is on, so with HDR off it's
    /// remembered and put back once HDR is on again. A value changed in Windows Settings since is left alone.
    /// </summary>
    private void PutBackSdrWhite(string id, string gdi, int full, int set)
    {
        var mode = ReadColorMode(gdi);
        if (mode is { HdrOn: true, SdrWhiteNits: { } now } && (!NearNits(now, set) || SetSdrWhite(gdi, full)))
        {
            lock (_lock)
            {
                if (_store.SdrWhiteRestore.Remove(id))
                {
                    SaveStore();
                }
            }

            return;
        }

        lock (_lock)
        {
            _store.SdrWhiteRestore[id] = new PendingSdrWhite { Gdi = gdi, Nits = full, Set = set };
            SaveStore();
        }
    }

    /// <summary>SDR content brightness values PocketPC still has to put back, where HDR is on again now.</summary>
    private void PutBackPendingSdrWhite()
    {
        List<(string Id, PendingSdrWhite Pending)> pending;
        lock (_lock)
        {
            pending = _store.SdrWhiteRestore.Where(p => !_store.Dimming.ContainsKey(p.Key)).Select(p => (p.Key, p.Value)).ToList();
        }

        foreach (var (id, item) in pending)
        {
            if (ReadColorMode(item.Gdi) is { HdrOn: true })
            {
                PutBackSdrWhite(id, item.Gdi, item.Nits, item.Set);
                _logger.LogInformation("SDR content brightness of {Display} put back to {Nits} nits", item.Gdi, item.Nits);
            }
        }
    }

    /// <summary>
    /// After a scan, privacy mode, or an HDR switch: each Windows dimming is checked against what the display really has.
    /// HDR was switched on or off since: dimmed again the other way (the old way is put back). Windows put the table or
    /// SDR content brightness back (display change, sleep, restart): dimmed again. Something else changed it: left
    /// alone (the next slider move dims from it). No longer wanted (method changed, safe mode, a crash): put back.
    /// </summary>
    private void ReconcileDimming()
    {
        if (_gamma is null && _colorMode is null)
        {
            return;
        }

        var items = new List<(string Id, string Name, string Gdi, SavedDimming Saved, bool Keep, DimmingWay Way)>();
        lock (_lock)
        {
            // Not before the first scan: safe mode / a crash restart's "put it back" is meant for the screens it finds.
            if (_lockedBy is not null || _disposed || !_scannedOnce || (_store.Dimming.Count == 0 && _store.SdrWhiteRestore.Count == 0))
            {
                return;
            }

            var reset = _resetDimming;
            _resetDimming = false;
            foreach (var m in _monitors)
            {
                if (_store.Dimming.TryGetValue(m.Scan.Id, out var saved) && m.Scan.GdiDevice is { Length: > 0 } gdi && !_dimmingRequested.ContainsKey(m.Scan.Id))
                {
                    items.Add((m.Scan.Id, m.Scan.Name, gdi, saved, !reset && Via(m.Scan) == BrightnessMethod.Windows, Way(m.Scan.Id)));
                }
            }
        }

        PutBackPendingSdrWhite();
        var changed = false;
        var again = new List<(string Id, double Level)>();
        lock (_gammaLock)
        {
            foreach (var (id, name, gdi, saved, keep, way) in items)
            {
                if (!keep)
                {
                    if (_gamma is not null)
                    {
                        PutBackColorTable(gdi, saved);
                    }

                    if (saved is { SdrWhiteSet: { } set, SdrWhiteBase: { } full })
                    {
                        PutBackSdrWhite(id, gdi, full, set);
                    }

                    lock (_lock)
                    {
                        _store.Dimming.Remove(id);
                        SaveStore();
                    }

                    changed = true;
                    _logger.LogInformation("Windows dimming on {Monitor} put back to 100 %", name);
                }
                else if (way == DimmingWay.ColorTable && (saved.TableLevel is null || saved.SdrWhiteSet is not null))
                {
                    again.Add((id, saved.Level)); // HDR was switched off: dim through the colour table now
                    _logger.LogInformation("{Monitor} is in SDR now; Windows dimming goes through the colour table", name);
                }
                else if (way == DimmingWay.SdrWhite && (saved.SdrWhiteSet is null || saved.TableLevel is not null))
                {
                    again.Add((id, saved.Level)); // HDR was switched on: dim through the SDR content brightness now
                    _logger.LogInformation("{Monitor} is in HDR now; Windows dimming goes through the SDR content brightness", name);
                }
                else if (way == DimmingWay.ColorTable && GammaRamp.FromBase64(saved.Base) is { } baseRamp && saved.TableLevel is { } tableLevel)
                {
                    var expected = GammaRamp.Scale(baseRamp, tableLevel);
                    var current = ReadRamp(gdi);
                    if (!GammaRamp.Matches(current, expected) && GammaRamp.Matches(current, baseRamp))
                    {
                        var dimmed = WriteRamp(gdi, expected);
                        _logger.LogInformation("Windows dimming on {Monitor} was reset by Windows; {Result}", name, dimmed ? "dimmed again" : "Windows refused it now");
                        changed = true;
                    }
                }
                else if (way == DimmingWay.SdrWhite && saved is { SdrWhiteSet: { } set, SdrWhiteBase: { } full }
                    && ReadColorMode(gdi)?.SdrWhiteNits is { } now && NearNits(now, full) && !NearNits(now, set))
                {
                    var dimmed = SetSdrWhite(gdi, set);
                    _logger.LogInformation("SDR content brightness on {Monitor} was reset; {Result}", name, dimmed ? "dimmed again" : "Windows refused it now");
                    changed = true;
                }
            }
        }

        foreach (var (id, level) in again)
        {
            lock (_lock)
            {
                _dimmingRequested[id] = level;
            }

            Writer(id).EnqueueDimming(level);
        }

        if (changed || again.Count > 0)
        {
            Publish();
        }
    }

    /// <summary>
    /// Quitting: the colour tables and SDR content brightness PocketPC dimmed go back to 100 % (the levels stay saved for
    /// the next start).
    /// </summary>
    private void PutBackDimmingForExit()
    {
        if (_gamma is null && _colorMode is null)
        {
            return;
        }

        var items = new List<(string Gdi, SavedDimming Saved)>();
        lock (_lock)
        {
            if (_lockedBy is not null)
            {
                return; // privacy mode holds the screens; it puts back its own table (ours) when it's turned off
            }

            foreach (var m in _monitors)
            {
                if (_store.Dimming.TryGetValue(m.Scan.Id, out var saved) && m.Scan.GdiDevice is { Length: > 0 } gdi)
                {
                    items.Add((gdi, saved));
                }
            }
        }

        lock (_gammaLock)
        {
            foreach (var (gdi, saved) in items)
            {
                if (_gamma is not null)
                {
                    PutBackColorTable(gdi, saved);
                }

                if (saved is { SdrWhiteSet: { } set, SdrWhiteBase: { } full }
                    && ReadColorMode(gdi) is { HdrOn: true, SdrWhiteNits: { } now } && NearNits(now, set))
                {
                    SetSdrWhite(gdi, full);
                }
            }
        }
    }

    private static bool NearNits(int a, int b) => Math.Abs(a - b) <= 2;

    private DisplayColorMode? ReadColorMode(string gdi)
    {
        if (_colorMode is null)
        {
            return null;
        }

        try
        {
            return _colorMode.Read(gdi);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Reading the colour mode of {Display} failed", gdi);
            return null;
        }
    }

    /// <summary>Sets the SDR content brightness and reads it back: true only when Windows reports the new value.</summary>
    private bool SetSdrWhite(string gdi, int nits)
    {
        try
        {
            return _colorMode!.SetSdrWhiteNits(gdi, nits) && ReadColorMode(gdi)?.SdrWhiteNits is { } now && NearNits(now, nits);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Setting the SDR content brightness of {Display} failed", gdi);
            return false;
        }
    }

    // ---- Colour modes and Windows HDR ----

    /// <summary>
    /// Reads every screen's colour mode again (every few seconds, and after HDR switches). HDR switched on or off
    /// (by you, a game, or PocketPC): Windows dimming moves to the way that works now. Also retries switching HDR back on
    /// where that didn't work before.
    /// </summary>
    public void CheckColorModes()
    {
        if (_colorMode is null || _disposed || Interlocked.Exchange(ref _checkingColor, 1) == 1)
        {
            return;
        }

        try
        {
            List<(string Id, string Name, string Gdi)> targets;
            lock (_lock)
            {
                targets = _monitors.Where(m => m.Scan.GdiDevice is { Length: > 0 }).Select(m => (m.Scan.Id, m.Scan.Name, m.Scan.GdiDevice!)).ToList();
            }

            var reads = targets.Select(t => (t.Id, t.Name, Mode: ReadColorMode(t.Gdi))).ToList();
            var changed = false;
            var hdrSwitched = new List<string>();
            lock (_lock)
            {
                foreach (var (id, name, mode) in reads)
                {
                    var before = _colorModes.GetValueOrDefault(id);
                    if (before == mode)
                    {
                        continue;
                    }

                    changed = true;
                    if (before?.HdrOn != mode?.HdrOn && before is not null && mode is not null)
                    {
                        hdrSwitched.Add($"{name}: HDR {(mode.HdrOn ? "on" : "off")}");
                    }

                    _colorModes[id] = mode;
                }
            }

            if (hdrSwitched.Count > 0)
            {
                _logger.LogInformation("Colour mode changed ({Changes})", string.Join("; ", hdrSwitched));
            }

            RetryHdrReleases();
            ReconcileDimming(); // also puts back SDR content brightness waiting for HDR
            if (changed)
            {
                Publish();
            }
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Checking colour modes failed");
        }
        finally
        {
            Volatile.Write(ref _checkingColor, 0);
        }
    }

    /// <summary>Whether <paramref name="owner"/> has Windows HDR switched off on any screen.</summary>
    public bool HoldsHdrOff(string owner)
    {
        lock (_lock)
        {
            return _store.HdrOff.Values.Any(h => h.Owners.Contains(owner, StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Switches Windows HDR off for <paramref name="owner"/> (<see cref="StreamOwner"/>, <see cref="PrivacyOwner"/>) on
    /// the given screens (all by default) that have it on, remembering it in display.json first, so it comes back on
    /// with <see cref="ReleaseHdrAsync"/>, at the next start after a crash, and with the emergency stop. Screens already
    /// switched off for someone else get this owner too. Verified: it only counts once Windows reports HDR off.
    /// Returns how many screens have HDR off for the owner now.
    /// </summary>
    public Task<int> HoldHdrOffAsync(string owner, IReadOnlyCollection<string>? monitorIds = null) =>
        Task.Run(() => HoldHdrOff(owner, monitorIds));

    /// <summary>
    /// <paramref name="owner"/> no longer needs HDR off: switched back on where nobody else does (and it's still off).
    /// Returns how many screens it switched back on.
    /// </summary>
    public Task<int> ReleaseHdrAsync(string owner) => Task.Run(() => ReleaseHdr(owner));

    /// <summary>The emergency stop: HDR back on wherever PocketPC switched it off, for anyone.</summary>
    public Task<int> ReleaseAllHdrAsync() => Task.Run(() => ReleaseHdr(owner: null));

    private int HoldHdrOff(string owner, IReadOnlyCollection<string>? monitorIds)
    {
        if (_colorMode is null || _disposed)
        {
            return 0;
        }

        var held = 0;
        var switched = false;
        lock (_hdrLock)
        {
            List<(string Id, string Name, string Gdi)> targets;
            lock (_lock)
            {
                targets = _monitors
                    .Where(m => m.Scan.GdiDevice is { Length: > 0 } && (monitorIds is null || monitorIds.Contains(m.Scan.Id)))
                    .Select(m => (m.Scan.Id, m.Scan.Name, m.Scan.GdiDevice!))
                    .ToList();
            }

            foreach (var (id, name, gdi) in targets)
            {
                bool existed;
                lock (_lock)
                {
                    existed = _store.HdrOff.TryGetValue(id, out var existing);
                    if (existing is not null && !existing.Owners.Contains(owner, StringComparer.Ordinal))
                    {
                        existing.Owners.Add(owner);
                        SaveStore();
                    }
                }

                var now = ReadColorMode(gdi);
                if (existed)
                {
                    // Already off for someone: switched off again if it was switched back on meanwhile (by hand, a game).
                    if (now is { HdrOn: true } && SwitchHdr(gdi, on: false))
                    {
                        _logger.LogInformation("Windows HDR was on again on {Monitor}; switched off again for {Owner}", name, owner);
                        switched = true;
                    }

                    held++;
                    continue;
                }

                if (now is not { HdrOn: true })
                {
                    continue; // never switched: PocketPC doesn't switch HDR on where it wasn't on before
                }

                // Remembered first: if PocketPC stops in between, HDR is still switched back on at the next start.
                lock (_lock)
                {
                    _store.HdrOff[id] = new HdrHold { Gdi = gdi, Owners = [owner] };
                    SaveStore();
                }

                var off = SwitchHdr(gdi, on: false);
                var mode = ReadColorMode(gdi);
                lock (_lock)
                {
                    _colorModes[id] = mode;
                    if (off)
                    {
                        _hdrErrors.Remove(id);
                        held++;
                        switched = true;
                    }
                    else
                    {
                        _store.HdrOff.Remove(id);
                        _hdrErrors[id] = "hdr_off_refused";
                    }

                    SaveStore();
                }

                if (off)
                {
                    _logger.LogInformation("Windows HDR switched off on {Monitor} for {Owner}", name, owner);
                    _commands.LogLocal("automatic", "display.hdr", $"HDR off on {name} ({OwnerText(owner)})");
                }
                else
                {
                    _logger.LogWarning("Windows didn't switch HDR off on {Monitor} (for {Owner})", name, owner);
                }
            }
        }

        if (switched)
        {
            ReconcileDimming();
        }

        Publish();
        return held;
    }

    /// <param name="owner">The owner letting go; null: every owner (except <paramref name="keep"/>).</param>
    private int ReleaseHdr(string? owner, string? keep = null)
    {
        if (_colorMode is null)
        {
            return 0;
        }

        var restored = 0;
        lock (_hdrLock)
        {
            List<(string Id, HdrHold Hold)> holds;
            lock (_lock)
            {
                holds = _store.HdrOff.Select(h => (h.Key, h.Value)).ToList();
            }

            foreach (var (id, hold) in holds)
            {
                lock (_lock)
                {
                    var before = hold.Owners.Count;
                    hold.Owners.RemoveAll(o => owner is null ? o != keep : o == owner);
                    if (hold.Owners.Count == before && before > 0)
                    {
                        continue; // not this owner's
                    }

                    SaveStore();
                    if (hold.Owners.Count > 0)
                    {
                        continue; // someone else still needs HDR off
                    }
                }

                if (SwitchBackOn(id, hold))
                {
                    restored++;
                }
            }
        }

        if (restored > 0)
        {
            ReconcileDimming();
        }

        Publish();
        return restored;
    }

    /// <summary>Switches HDR back on for a hold nobody needs any more; true when it switched. Call with the HDR lock held.</summary>
    private bool SwitchBackOn(string id, HdrHold hold)
    {
        string? errorBefore;
        lock (_lock)
        {
            errorBefore = _hdrErrors.GetValueOrDefault(id);
        }

        var mode = ReadColorMode(hold.Gdi);
        if (mode is null)
        {
            // The screen isn't there (unplugged, asleep): kept, and tried again when it's back.
            lock (_lock)
            {
                _hdrErrors[id] = "hdr_on_waiting";
            }

            return false;
        }

        var on = mode.HdrOn || (mode.HdrSupported && errorBefore != "hdr_on_refused" && SwitchHdr(hold.Gdi, on: true));
        if (!on && mode.HdrSupported && errorBefore == "hdr_on_refused")
        {
            on = SwitchHdr(hold.Gdi, on: true); // tried again, quietly
            if (!on)
            {
                return false;
            }
        }

        var after = ReadColorMode(hold.Gdi);
        lock (_lock)
        {
            if (_monitors.Any(m => m.Scan.Id == id))
            {
                _colorModes[id] = after;
            }

            if (on || !mode.HdrSupported)
            {
                _store.HdrOff.Remove(id);
                _hdrErrors.Remove(id);
            }
            else
            {
                _hdrErrors[id] = "hdr_on_refused";
            }

            SaveStore();
        }

        if (on && !mode.HdrOn)
        {
            _logger.LogInformation("Windows HDR switched back on ({Display})", hold.Gdi);
            _commands.LogLocal("automatic", "display.hdr", $"HDR back on ({hold.Gdi})");
            return true;
        }

        if (!on && mode.HdrSupported)
        {
            _logger.LogWarning("Windows didn't switch HDR back on ({Display}); trying again later", hold.Gdi);
        }

        return false;
    }

    /// <summary>Holds nobody needs any more but that couldn't be switched back yet (screen away, Windows refused).</summary>
    private void RetryHdrReleases()
    {
        List<(string Id, HdrHold Hold)> waiting;
        lock (_lock)
        {
            waiting = _store.HdrOff.Where(h => h.Value.Owners.Count == 0).Select(h => (h.Key, h.Value)).ToList();
        }

        if (waiting.Count == 0)
        {
            return;
        }

        var restored = false;
        lock (_hdrLock)
        {
            foreach (var (id, hold) in waiting)
            {
                restored |= SwitchBackOn(id, hold);
            }
        }

        if (restored)
        {
            Publish();
        }
    }

    /// <summary>Asks Windows to switch HDR, then waits until it reports the new state: true only then.</summary>
    private bool SwitchHdr(string gdi, bool on)
    {
        bool accepted;
        try
        {
            accepted = _colorMode!.SetHdr(gdi, on);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Switching HDR on {Display} failed", gdi);
            accepted = false;
        }

        var deadline = DateTime.UtcNow + _hdrSwitchWait;
        while (true)
        {
            if (ReadColorMode(gdi) is { } mode && mode.HdrOn == on)
            {
                return true;
            }

            if (!accepted || DateTime.UtcNow >= deadline)
            {
                return false;
            }

            Thread.Sleep(100);
        }
    }

    private static string OwnerText(string owner) => owner switch
    {
        StreamOwner => "a phone streams in SDR",
        PrivacyOwner => "privacy mode",
        _ => owner,
    };

    /// <summary>
    /// Phones connecting and leaving: HDR off while one streams in SDR and asked for it (back on a little after the last
    /// one ends), and no phone for a while puts Windows dimming back.
    /// </summary>
    private void OnListenersChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _disconnectTimer.Change(_state.ListenerCount == 0 ? _restoreAfterDisconnect : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            var want = _colorMode is not null && _state.CleanSdrCount > 0;
            bool hold;
            bool release;
            lock (_lock)
            {
                hold = want && !_streamHold;
                release = !want && _streamHold;
                _streamHold = want;
            }

            if (want)
            {
                _streamHdrTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }

            if (hold)
            {
                _ = HoldHdrOffAsync(StreamOwner);
            }
            else if (release)
            {
                _streamHdrTimer.Change(_streamHdrReleaseDelay, Timeout.InfiniteTimeSpan);
            }
        }
        catch (ObjectDisposedException)
        {
            // stopping
        }
    }

    private void OnNoPhoneForAWhile()
    {
        if (_disposed || _state.ListenerCount > 0)
        {
            return;
        }

        var undone = ClearWindowsDimming();
        if (undone > 0)
        {
            _logger.LogInformation("No phone connected for {Seconds} s: Windows dimming put back on {Count} screen(s)", (int)_restoreAfterDisconnect.TotalSeconds, undone);
            _commands.LogLocal("automatic", "display.dimming", $"No phone connected: Windows dimming put back on {undone} screen(s)");
        }
    }

    // ---- "Did it get darker?" and darker dimming ----

    /// <summary>
    /// Your answer to "did the screen get darker?" for a monitor's Windows dimming, the way it works now (colour table
    /// or SDR content brightness). The PC can't see its own screen; this is the only proof it shows.
    /// </summary>
    public DisplayResult ConfirmDimming(string monitorId, bool worked)
    {
        string name;
        DimmingWay way;
        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == monitorId);
            if (m is null)
            {
                return DisplayResult.UnknownMonitor;
            }

            if (Via(m.Scan) != BrightnessMethod.Windows)
            {
                return DisplayResult.NotSupported;
            }

            way = Way(monitorId);
            _store.DimmingSeen[DisplayStore.SeenKey(monitorId, way)] = worked;
            SaveStore();
            name = m.Scan.Name;
        }

        if (worked)
        {
            _logger.LogInformation("Windows dimming ({Way}) on {Monitor}: you saw it get darker", WayName(way), name);
        }
        else
        {
            _logger.LogWarning("Windows dimming ({Way}) on {Monitor}: you said the screen didn't change", WayName(way), name);
        }

        Publish();
        return DisplayResult.Ok;
    }

    /// <summary>
    /// Lifts Windows' limit on colour-table dimming (GdiIcmGammaRange = 256), which needs administrator rights (Windows
    /// asks on the PC) and a restart before it counts.
    /// </summary>
    public async Task<RemoteReply> AllowDarkerDimmingAsync()
    {
        if (_gammaRange is null)
        {
            return RemoteReply.Fail("not_supported", 409);
        }

        bool ok;
        try
        {
            ok = _gammaRange.Current >= 256 || await _gammaRange.AllowFullRangeAsync();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Allowing darker Windows dimming failed");
            ok = false;
        }

        if (!ok)
        {
            return RemoteReply.Fail("not_allowed", 409, "Windows asked for permission on the PC and it wasn't given.");
        }

        lock (_lock)
        {
            // Ask again after the restart whether the colour table shows.
            foreach (var key in _store.DimmingSeen.Where(s => !s.Value && s.Key.EndsWith("|colorTable", StringComparison.Ordinal)).Select(s => s.Key).ToList())
            {
                _store.DimmingSeen.Remove(key);
            }

            SaveStore();
        }

        _logger.LogInformation("Windows' limit on colour-table dimming lifted (GdiIcmGammaRange = 256); counts after a restart");
        Publish();
        return RemoteReply.Ok(new { restartNeeded = _gammaRange.RestartNeeded });
    }

    private static string WayName(DimmingWay way) => way == DimmingWay.SdrWhite ? "sdrWhite" : "colorTable";

    private ushort[]? ReadRamp(string gdi)
    {
        try
        {
            return _gamma!.ReadGamma(gdi);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Reading the colour table of {Display} failed", gdi);
            return null;
        }
    }

    /// <summary>Writes a colour table and reads it back: true only when the display holds it.</summary>
    private bool WriteRamp(string gdi, ushort[] ramp)
    {
        try
        {
            return _gamma!.WriteGamma(gdi, ramp) && GammaRamp.Matches(_gamma.ReadGamma(gdi), ramp);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Writing the colour table of {Display} failed", gdi);
            return false;
        }
    }

    /// <summary>Call with the lock held.</summary>
    private void SaveStore()
    {
        try
        {
            _store.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "Couldn't save display.json");
        }
    }

    // ---- Commands ----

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

    private RemoteReply BrightnessMethodCommand(RemoteCall call)
    {
        var monitorId = call.GetString("monitor", 64);
        var method = call.GetString("method", 20) switch
        {
            "auto" => BrightnessMethod.Auto,
            "monitor" => BrightnessMethod.Monitor,
            "windows" => BrightnessMethod.Windows,
            _ => throw new RemoteArgumentException("method"),
        };
        return Reply(SetBrightnessMethod(monitorId, method));
    }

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
        string? detail = null;
        if (!ok)
        {
            try
            {
                detail = _backend.LastError(id);
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Asking why the write failed failed");
            }
        }

        lock (_lock)
        {
            var m = _monitors.FirstOrDefault(x => x.Scan.Id == id);
            if (m is null)
            {
                return;
            }

            var error = ok ? null : "no_reply";
            changed = m.Error != error || m.ErrorDetail != detail;
            m.Error = error;
            m.ErrorDetail = detail;
        }

        if (!ok)
        {
            _logger.LogWarning("Monitor {Monitor} did not accept VCP {Code:X2} = {Value} after {Attempts} tries{Detail}", id, code, value, WriteAttempts,
                detail is null ? "" : " (" + detail + ")");
            if (code == MccsCapabilities.Brightness)
            {
                NoteBrightnessFailure(id);
            }
        }

        if (changed)
        {
            Publish();
        }
    }

    private VcpReading? ReadBack(string id, byte code)
    {
        try
        {
            return _backend.GetVcp(id, code);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Reading back VCP {Code:X2} from {Monitor} failed", code, id);
            return null;
        }
    }

    private bool WriteOnce(string id, byte code, uint value)
    {
        try
        {
            return _backend.SetVcp(id, code, value);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Writing to monitor {Monitor} failed", id);
            return false;
        }
    }

    /// <summary>
    /// Reads back what a burst of writes set (called by the monitor's writer once its queue is empty) and records
    /// whether the monitor confirmed it. The monitor gets a moment first; a brightness or contrast it doesn't report
    /// is written once more and asked again (some monitors drop a write now and then, or apply it slowly). The values
    /// shown become what the monitor reports. Values a newer write replaces are checked after that one instead.
    /// </summary>
    private async Task VerifyAsync(string id, Dictionary<byte, uint> written, Func<byte, bool> superseded)
    {
        await Task.Delay(_settle);
        var wrong = new List<string>();
        var silent = new List<string>();
        var actual = new Dictionary<byte, uint>();
        bool? brightnessOk = null;
        foreach (var (code, expected) in written)
        {
            if (superseded(code))
            {
                continue;
            }

            var reading = ReadBack(id, code);
            if (reading is { } first && code != MccsCapabilities.PowerMode && first.Current != expected && WriteOnce(id, code, expected))
            {
                await Task.Delay(_settle);
                reading = ReadBack(id, code) ?? reading;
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

            if (code == MccsCapabilities.Brightness)
            {
                brightnessOk = matches;
            }
        }

        if (actual.Count == 0 && wrong.Count == 0 && silent.Count == 0)
        {
            return; // everything was replaced by newer values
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

        if (brightnessOk == true)
        {
            NoteBrightnessConfirmed(id);
        }
        else if (brightnessOk == false)
        {
            NoteBrightnessFailure(id);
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
                    // Windows' limit on colour-table dimming: "default" (about half way down at most) or "full".
                    gammaRange = _gammaRange is null ? null : _gammaRange.Current >= 256 ? "full" : "default",
                    gammaRangeRestart = _gammaRange?.RestartNeeded == true,
                    monitors = _monitors.Select(m =>
                    {
                        var id = m.Scan.Id;
                        var via = Via(m.Scan);
                        var methods = new List<string> { "auto" };
                        if (CanMonitor(m.Scan))
                        {
                            methods.Add("monitor");
                        }

                        if (CanWindows(m.Scan))
                        {
                            methods.Add("windows");
                        }

                        var mode = _colorModes.GetValueOrDefault(id);
                        var way = Way(id);
                        double? floorLevel = via != BrightnessMethod.Windows ? (_store.WindowsFloor.TryGetValue(id, out var f) ? f : null)
                            : way == DimmingWay.SdrWhite ? SdrWhiteFloor(id) is > LowestWindowsDimming and var sdrFloor ? sdrFloor : null
                            : _store.WindowsFloor.TryGetValue(id, out var tableFloor) ? tableFloor : null;
                        int? brightness = via switch
                        {
                            BrightnessMethod.Monitor => m.BrightnessPercent,
                            BrightnessMethod.Windows => (int)Math.Round(100 * (_dimmingRequested.TryGetValue(id, out var asked)
                                ? asked
                                : _store.Dimming.TryGetValue(id, out var saved) ? saved.Level : 1)),
                            _ => null,
                        };
                        return new
                        {
                            id,
                            name = m.Scan.Name,
                            primary = m.Scan.Primary,
                            connection = m.Scan.Connection,
                            ddc = m.Scan.Ddc,
                            noDdcReason = m.Scan.NoDdcReason,
                            ddcRetrying = _ddcRetryPending && MayAnswerLater(m.Scan),
                            brightness,
                            brightnessVia = via is { } v ? MethodName(v) : null,
                            brightnessMethod = MethodName(_store.ChoiceFor(id)),
                            brightnessMethods = methods,
                            brightnessIgnored = _store.IgnoresBrightness.Contains(id) && via == BrightnessMethod.Windows,
                            windowsFloor = floorLevel is { } floor ? (int?)Math.Round(floor * 100) : null,
                            windowsError = _dimmingErrors.GetValueOrDefault(id),
                            colorMode = mode?.Name,
                            hdrSupported = mode?.HdrSupported,
                            sdrWhiteNits = mode?.SdrWhiteNits,
                            bitsPerColor = mode?.BitsPerChannel,
                            dimmingWay = via == BrightnessMethod.Windows ? WayName(way) : null,
                            dimmingConfirmed = via == BrightnessMethod.Windows && _store.DimmingSeen.TryGetValue(DisplayStore.SeenKey(id, way), out var seen)
                                ? (bool?)seen
                                : null,
                            hdrHeldBy = _store.HdrOff.TryGetValue(id, out var hold) && hold.Owners.Count > 0 ? hold.Owners.ToList() : null,
                            hdrError = _hdrErrors.GetValueOrDefault(id),
                            contrast = m.ContrastPercent,
                            canTurnOff = m.Scan.PowerOffValue is not null,
                            on = m.On,
                            error = m.Error,
                            errorDetail = m.ErrorDetail,
                            verified = m.Verified,
                            verifyDetail = m.VerifyDetail,
                        };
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

        /// <summary>Windows' reason for the last refused write, when it gave one.</summary>
        public string? ErrorDetail { get; set; }

        /// <summary>
        /// "confirmed" / "not_confirmed" after the last writes were read back; null before any write and while new writes
        /// wait to be read back (an earlier "confirmed" says nothing about a new value).
        /// </summary>
        public string? Verified { get; set; }

        public string? VerifyDetail { get; set; }

        public int? BrightnessPercent => Percent(Brightness, Scan.Brightness);

        public int? ContrastPercent => Percent(Contrast, Scan.Contrast);

        public MonitorLevels Levels => new(Brightness, Contrast, On);

        public void ClearNotes()
        {
            Error = null;
            ErrorDetail = null;
            Verified = null;
            VerifyDetail = null;
        }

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

    /// <summary>
    /// One queue per monitor: the latest value per setting wins, power changes go first, Windows dimming is applied
    /// between DDC/CI writes. A refused write is tried <see cref="WriteAttempts"/> times, waiting a little longer each
    /// time, unless a newer value for it is already waiting.
    /// </summary>
    private sealed class MonitorWriter(DisplayController owner, string monitorId)
    {
        private readonly Dictionary<byte, uint> _pending = [];
        private double? _pendingDimming;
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
                if (!Start())
                {
                    return;
                }
            }

            _ = Task.Run(RunAsync);
        }

        public void EnqueueDimming(double level)
        {
            lock (_pending)
            {
                _pendingDimming = level;
                if (!Start())
                {
                    return;
                }
            }

            _ = Task.Run(RunAsync);
        }

        /// <summary>Call with the queue locked. True when the caller must start the run.</summary>
        private bool Start()
        {
            if (_running)
            {
                return false;
            }

            _running = true;
            return true;
        }

        private bool Superseded(byte code)
        {
            lock (_pending)
            {
                return _pending.ContainsKey(code);
            }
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
                double? dimming = null;
                var verify = false;
                lock (_pending)
                {
                    if (_pendingDimming is { } level)
                    {
                        dimming = level;
                        _pendingDimming = null;
                        code = 0;
                        value = 0;
                    }
                    else if (_pending.Count == 0)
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

                if (dimming is { } d)
                {
                    try
                    {
                        owner.ApplyDimming(monitorId, d);
                    }
                    catch (Exception e)
                    {
                        owner._logger.LogWarning(e, "Windows dimming on monitor {Monitor} failed", monitorId);
                    }

                    continue;
                }

                if (verify)
                {
                    try
                    {
                        await owner.VerifyAsync(monitorId, new Dictionary<byte, uint>(written), Superseded);
                    }
                    catch (Exception e)
                    {
                        owner._logger.LogDebug(e, "Checking monitor {Monitor} failed", monitorId);
                    }

                    written.Clear();
                    continue; // new values may have arrived meanwhile
                }

                var ok = false;
                var gaveUp = false;
                for (var attempt = 1; ; attempt++)
                {
                    ok = owner.WriteOnce(monitorId, code, value);
                    if (ok || attempt >= WriteAttempts)
                    {
                        break;
                    }

                    if (Superseded(code))
                    {
                        gaveUp = true; // a newer value is waiting: write that instead
                        break;
                    }

                    await Task.Delay(owner._writeGap * attempt);
                }

                if (ok)
                {
                    written[code] = value;
                }

                if (!gaveUp)
                {
                    owner.OnWritten(monitorId, code, value, ok);
                }

                await Task.Delay(owner._writeGap);
            }
        }
    }
}
