using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Display;

namespace PocketPC.Core.Remote.Privacy;

/// <summary>What turning privacy mode on or off did.</summary>
public sealed record PrivacyOutcome(bool Changed, IReadOnlyList<string> NotRestored)
{
    public static PrivacyOutcome Unchanged { get; } = new(false, []);
}

/// <summary>
/// Privacy mode: hides the screens from the room while the PC keeps working, unlocked and awake, and screen capture
/// still sees the real desktop. Publishes the <c>privacy</c> section and handles <c>privacy.*</c> commands.
/// <list type="bullet">
/// <item>Each monitor gets the best method it supports (<see cref="Resolve"/>): its own standby over DDC/CI, else
/// brightness and contrast 0 over DDC/CI plus software (gamma) dimming, else whichever of those two works. The black
/// cover window is never picked automatically: it's a fallback you choose per monitor.</item>
/// <item>Before changing anything, the values to restore are saved to privacy.json (including the display's gamma
/// ramp). Turning it off puts them back exactly. If the PC or PocketPC restarts meanwhile, privacy mode stays on.</item>
/// <item>Verify, never assume: every monitor has a <c>state</c>: "confirmed" only when the change was read back
/// (DDC/CI values, the gamma ramp, the cover window's capture exclusion), "sent_not_confirmed" when the monitor
/// can't say (e.g. it doesn't answer in standby), "failed" otherwise.</item>
/// <item>While on: Windows keeps the signal on (no blanking, screensaver, lock or sleep), phone screen controls wait,
/// and a watchdog re-applies the method if a monitor wakes up or changes by itself (DDC/CI every 30 s, the gamma ramp
/// every 5 s). Display changes re-apply too.</item>
/// </list>
/// <item>Sound: by default the outputs the room hears are muted and kept muted (<see cref="IRoomSound"/>); turning
/// privacy mode off unmutes what wasn't muted before.</item>
/// <item>RGB lighting (optional, off by default): switched off through the lighting apps (<see cref="IRoomLighting"/>)
/// and handed back to them when privacy mode ends.</item>
/// </summary>
public sealed class PrivacyController : IDisposable
{
    public const string Section = "privacy";
    public const string LockOwner = "privacy";

    public const string Confirmed = "confirmed";
    public const string SentNotConfirmed = "sent_not_confirmed";
    public const string FailedState = "failed";

    public static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(30);

    /// <summary>The gamma ramp is cheap to read back, so it's checked more often than DDC/CI.</summary>
    public static readonly TimeSpan GammaCheckInterval = TimeSpan.FromSeconds(5);

    /// <summary>After turning on, the monitors are asked once this soon (instead of waiting for the watchdog).</summary>
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(4);

    /// <summary>A monitor that vanishes this soon after being turned off is one that disconnects when off.</summary>
    public static readonly TimeSpan DropWindow = TimeSpan.FromSeconds(90);

    /// <summary>Key for sound problems in the problem list (monitor ids never look like this).</summary>
    private const string SoundProblemKey = "#sound";

    private static readonly PrivacyMethod[] Choices =
    [
        PrivacyMethod.Auto, PrivacyMethod.Off, PrivacyMethod.DimGamma, PrivacyMethod.Dim, PrivacyMethod.Gamma,
        PrivacyMethod.Cover, PrivacyMethod.DimCover,
    ];

    private readonly DisplayController _display;
    private readonly IPrivacyBackend _backend;
    private readonly IRoomSound? _sound;
    private readonly IRoomLighting? _lighting;
    private readonly RemoteStateHub _state;
    private readonly RemoteCommandRouter _commands;
    private readonly PrivacyStore _store;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // HDR switched back on at start (privacy mode isn't staying on): turning privacy mode on waits for it first.
    private readonly Task _hdrRelease = Task.CompletedTask;
    private readonly Dictionary<string, string> _problems = new(StringComparer.Ordinal);

    // Per monitor, per part ("ddc", "gamma", "cover", "none"): the last check. Combined (worst wins) for the phone.
    private readonly Dictionary<string, Dictionary<string, (string State, string Detail)>> _checks = new(StringComparer.Ordinal);
    private ITimer? _watchdog;
    private ITimer? _gammaCheck;
    private ITimer? _firstCheck;
    private string? _restoreReason;
    private IReadOnlyList<string> _notRestored = [];
    private bool _disposed;

    public PrivacyController(
        DisplayController display,
        IPrivacyBackend backend,
        RemoteControl remote,
        string filePath,
        ILogger? logger = null,
        TimeProvider? time = null,
        IRoomSound? sound = null,
        IRoomLighting? lighting = null,
        string? restoreOnStart = null)
    {
        _display = display;
        _backend = backend;
        _sound = sound;
        _lighting = lighting;
        _state = remote.State;
        _commands = remote.Commands;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _store = new PrivacyStore(filePath);
        if (_store.LoadError is not null)
        {
            _logger.LogWarning("privacy.json couldn't be read ({Error}); starting with defaults (copy kept as privacy.json.bad)", _store.LoadError);
        }

        _commands.Register("privacy.set", async call =>
        {
            await SetAsync(call.GetBool("on"), call.Device.Name);
            return RemoteReply.Ok();
        });
        _commands.Register("privacy.setMethod", SetMethodCommand);
        _commands.Register("privacy.setOptions", SetOptionsCommand);

        _display.Rescanned += OnRescanned;
        _backend.ExitHotkeyPressed += OnExitHotkey;
        if (_lighting is not null)
        {
            _lighting.Changed += OnLightingChanged;
        }

        if (_store.Active is not null && restoreOnStart is not null)
        {
            // Safe mode, or the last run crashed or was killed: start with the screens back. Nothing is applied; the
            // first monitor scan puts back the values saved when privacy mode was turned on.
            _restoreReason = restoreOnStart;
            if (_store.Active.SoundHeld)
            {
                _sound?.Release();
            }

            _logger.LogInformation("Privacy mode was on when PocketPC stopped; restoring the screens ({Reason})", restoreOnStart);
        }
        else if (_store.Active is not null)
        {
            // PocketPC (or the PC) restarted while privacy mode was on: you're probably still away. Stay on; the
            // first monitor scan re-applies it, and turning it off restores the values saved back then.
            _display.Lock(LockOwner);
            _backend.SetActive(true);
            StartWatchdog();
            _logger.LogInformation("Privacy mode was on when PocketPC stopped; it stays on");
            _commands.LogLocal("restart", "privacy.on", "still on after PocketPC restarted");
            if (_store.Active.SoundHeld)
            {
                HoldSound(); // keeps the states saved back then
            }

            if (_store.Active.LightsHeld)
            {
                _ = HoldLightsAsync(); // the lighting apps gave it back when PocketPC stopped
            }
        }
        else if (_sound?.Holding == true)
        {
            // PocketPC stopped between turning privacy mode off and unmuting: finish it.
            _sound.Release();
        }

        if (_store.Active is null || restoreOnStart is not null)
        {
            // Privacy mode isn't staying on: Windows HDR it switched off (it ignores colour tables) goes back on, even
            // if PocketPC stopped before it could do that itself.
            _hdrRelease = _display.ReleaseHdrAsync(DisplayController.PrivacyOwner);
        }

        Publish();
    }

    /// <summary>
    /// On while privacy mode is on. Right after a start with <c>restoreOnStart</c> it still reads on until the first
    /// monitor scan has put the screens back.
    /// </summary>
    public bool IsOn => _store.Active is not null;

    /// <summary>The key combination that ends privacy mode at the PC.</summary>
    public string ExitHotkey => _backend.ExitHotkey;

    /// <summary>Each monitor's verified state while privacy mode is on (self-check): id → (state, detail).</summary>
    public IReadOnlyDictionary<string, (string State, string Detail)> Verified
    {
        get
        {
            lock (_checks)
            {
                return _checks.Where(c => c.Value.Count > 0).ToDictionary(
                    c => c.Key,
                    c => c.Value.Values.Aggregate(Combine),
                    StringComparer.Ordinal);
            }
        }
    }

    /// <summary>The method a monitor gets with its current choice (what "auto" means for it).</summary>
    public PrivacyMethod Resolve(MonitorScan monitor)
    {
        var (canOff, canDim, canGamma, canCover) = Capabilities(monitor);

        switch (_store.ChoiceFor(monitor.Id))
        {
            case PrivacyMethod.Off when canOff:
                return PrivacyMethod.Off;
            case PrivacyMethod.Dim when canDim:
                return PrivacyMethod.Dim;
            case PrivacyMethod.Gamma when canGamma:
                return PrivacyMethod.Gamma;
            case PrivacyMethod.DimGamma when canDim && canGamma:
                return PrivacyMethod.DimGamma;
            case PrivacyMethod.Cover when canCover:
                return PrivacyMethod.Cover;
            case PrivacyMethod.DimCover when canDim && canCover:
                return PrivacyMethod.DimCover;
        }

        // Auto. Standby is the darkest and simplest, but DisplayPort monitors often disconnect from Windows when
        // they go to standby (Windows then moves your windows), so those are dimmed instead. The cover window is
        // never chosen here.
        if (canOff && monitor.Connection != "DisplayPort" && !_store.DropsWhenOff.Contains(monitor.Id))
        {
            return PrivacyMethod.Off;
        }

        return FallbackFor(canDim, canGamma);
    }

    /// <summary>Turns privacy mode on or off. <paramref name="source"/> is who asked (a phone's name, "tray"…).</summary>
    public async Task<PrivacyOutcome> SetAsync(bool on, string source)
    {
        await _gate.WaitAsync();
        try
        {
            return on ? await TurnOnAsync(source) : await TurnOffAsync(source);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Same as <see cref="SetAsync"/>, for actions on the PC itself (tray, hotkey); written to the command log.</summary>
    public async Task<PrivacyOutcome> SetFromPcAsync(bool on, string source)
    {
        var outcome = await SetAsync(on, source);
        _commands.LogLocal(source, on ? "privacy.on" : "privacy.off", !outcome.Changed
            ? "already " + (on ? "on" : "off")
            : outcome.NotRestored.Count == 0 ? "ok" : "ok, not restored: " + string.Join(", ", outcome.NotRestored));
        return outcome;
    }

    /// <summary>Turns privacy mode on for a short while, then restores (tray "Test privacy mode").</summary>
    public async Task TestAsync(TimeSpan duration)
    {
        var outcome = await SetFromPcAsync(true, "tray test");
        if (!outcome.Changed)
        {
            return; // it was already on: the test mustn't turn off a real privacy session
        }

        var since = _store.Active?.Since;
        await Task.Delay(duration, _time);
        if (_store.Active is { } session && session.Since == since)
        {
            await SetFromPcAsync(false, "tray test");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _display.Rescanned -= OnRescanned;
        _backend.ExitHotkeyPressed -= OnExitHotkey;
        if (_lighting is not null)
        {
            _lighting.Changed -= OnLightingChanged;
        }

        _watchdog?.Dispose();
        _gammaCheck?.Dispose();
        _firstCheck?.Dispose();
    }

    /// <summary>One watchdog round now (tests and the self-check; the timer calls this every 30 s while privacy mode is on).</summary>
    public async Task WatchdogTickAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_store.Active is { } session)
            {
                await EnforceAsync(session, fresh: true);
                Publish();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One gamma check now (tests; the timer calls this every 5 s while a monitor is dimmed in software).</summary>
    internal async Task GammaCheckNowAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_store.Active is not { } session)
            {
                return;
            }

            var current = _display.Monitors.ToDictionary(m => m.Id, StringComparer.Ordinal);
            var changed = false;
            foreach (var (id, saved) in session.Monitors)
            {
                if (saved.Method is not (PrivacyMethod.Gamma or PrivacyMethod.DimGamma) || !current.TryGetValue(id, out var monitor))
                {
                    continue;
                }

                var gamma = EnforceGamma(monitor, saved);
                changed |= SetCheck(id, "gamma", gamma);
            }

            if (changed)
            {
                Publish();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Waits for re-applying after a display change (tests).</summary>
    internal async Task SettleAsync()
    {
        await _gate.WaitAsync();
        _gate.Release();
        await _display.FlushAsync();
    }

    private (bool CanOff, bool CanDim, bool CanGamma, bool CanCover) Capabilities(MonitorScan m) =>
    (
        m.Ddc && m.PowerOffValue is not null,
        m.Ddc && m.Brightness is not null,
        _backend.GammaSupported && !string.IsNullOrEmpty(m.GdiDevice),
        _backend.CoverSupported
    );

    private static PrivacyMethod FallbackFor(bool canDim, bool canGamma) =>
        canDim && canGamma ? PrivacyMethod.DimGamma
        : canDim ? PrivacyMethod.Dim
        : canGamma ? PrivacyMethod.Gamma
        : PrivacyMethod.None;

    private List<PrivacyMethod> AvailableChoices(MonitorScan m)
    {
        var (canOff, canDim, canGamma, canCover) = Capabilities(m);
        return Choices.Where(c => c switch
        {
            PrivacyMethod.Off => canOff,
            PrivacyMethod.Dim => canDim,
            PrivacyMethod.Gamma => canGamma,
            PrivacyMethod.DimGamma => canDim && canGamma,
            PrivacyMethod.Cover => canCover,
            PrivacyMethod.DimCover => canDim && canCover,
            _ => true,
        }).ToList();
    }

    // ---- On / off (call with the gate held) ----

    private async Task<PrivacyOutcome> TurnOnAsync(string source)
    {
        if (_store.Active is not null)
        {
            return PrivacyOutcome.Unchanged;
        }

        // No more phone changes from here; pending slider moves land first, so the saved values are the ones you chose.
        await _hdrRelease;
        _display.Lock(LockOwner);
        var session = new PrivacySession
        {
            Since = _time.GetLocalNow(),
            StartedBy = source,
            SoundHeld = _sound is not null && _store.MuteSound,
            LightsHeld = _lighting is not null && _store.LightsOff,
        };
        try
        {
            await _display.FlushAsync();

            // Windows ignores colour tables while HDR is on: switched off first on screens hidden that way (and back
            // on when privacy mode ends), so the table saved below is the one that counts.
            var gammaScreens = _display.Monitors.Where(m => Resolve(m) is PrivacyMethod.Gamma or PrivacyMethod.DimGamma).Select(m => m.Id).ToList();
            if (gammaScreens.Count > 0)
            {
                await _display.HoldHdrOffAsync(DisplayController.PrivacyOwner, gammaScreens);
            }

            foreach (var monitor in _display.Monitors)
            {
                session.Monitors[monitor.Id] = await SnapshotAsync(monitor);
            }

            // The values to restore are on disk before anything changes.
            _store.Active = session;
            _store.Save();
        }
        catch
        {
            _store.Active = null;
            await _display.ReleaseHdrAsync(DisplayController.PrivacyOwner);
            _display.Unlock();
            throw;
        }

        _problems.Clear();
        ClearChecks(null);
        _notRestored = [];
        _backend.SetActive(true);
        await EnforceAsync(session, fresh: false);
        if (session.SoundHeld)
        {
            HoldSound();
        }

        if (session.LightsHeld)
        {
            await HoldLightsAsync();
        }

        StartWatchdog();
        _firstCheck?.Dispose();
        _firstCheck = _time.CreateTimer(_ => _ = WatchdogSafeAsync(), null, FirstCheckDelay, Timeout.InfiniteTimeSpan);
        Publish();

        _logger.LogInformation("Privacy mode on ({Source}): {Methods}", source,
            string.Join(", ", session.Monitors.Values.Select(m => $"{m.Name}: {m.Method}")));
        return new PrivacyOutcome(true, []);
    }

    private async Task<PrivacyOutcome> TurnOffAsync(string source)
    {
        if (_store.Active is not { } session)
        {
            return PrivacyOutcome.Unchanged;
        }

        StopWatchdog();
        _backend.HideCovers();

        var current = _display.Monitors.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var notRestored = new List<string>();
        foreach (var (id, saved) in session.Monitors)
        {
            if (!current.TryGetValue(id, out var monitor))
            {
                // A covered monitor needs nothing back; one we changed over DDC/CI or in software does.
                if (saved.Method is PrivacyMethod.Off or PrivacyMethod.Dim or PrivacyMethod.DimCover or PrivacyMethod.Gamma or PrivacyMethod.DimGamma)
                {
                    notRestored.Add(saved.Name);
                }

                continue;
            }

            if (!Restore(monitor, saved))
            {
                notRestored.Add(saved.Name);
            }
        }

        await _display.FlushAsync();

        // HDR back on where privacy mode switched it off (before unlocking, so Windows dimming is checked once, with
        // the colour mode it ends up in).
        await _display.ReleaseHdrAsync(DisplayController.PrivacyOwner);
        _backend.SetActive(false);
        _display.Unlock();
        notRestored.AddRange(ReleaseSound());
        await ReleaseLightsAsync();

        _store.Active = null;
        _store.Save();
        _problems.Clear();
        ClearChecks(null);
        _notRestored = notRestored;
        Publish();

        _logger.LogInformation("Privacy mode off ({Source}){NotRestored}", source,
            notRestored.Count == 0 ? "" : "; not restored: " + string.Join(", ", notRestored));
        return new PrivacyOutcome(true, notRestored);
    }

    private async Task<SavedMonitor> SnapshotAsync(MonitorScan monitor)
    {
        var levels = await _display.ReadLevelsAsync(monitor.Id);
        var (_, canDim, canGamma, _) = Capabilities(monitor);
        string? ramp = null;
        if (canGamma)
        {
            try
            {
                ramp = _backend.ReadGamma(monitor.GdiDevice!) is { } original ? GammaRamp.ToBase64(original) : null;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Reading the gamma ramp of {Monitor} failed", monitor.Name);
            }
        }

        return new SavedMonitor
        {
            Name = monitor.Name,
            Method = Resolve(monitor),
            Brightness = levels.Brightness,
            Contrast = levels.Contrast,
            On = levels.On,
            CanDim = canDim,
            CanGamma = canGamma,
            GammaRamp = ramp,
            AppliedAt = _time.GetLocalNow(),
        };
    }

    /// <summary>Puts one monitor back as it was (the cover is handled for all monitors at once). False when it couldn't.</summary>
    private bool Restore(MonitorScan monitor, SavedMonitor saved)
    {
        var id = monitor.Id;
        switch (saved.Method)
        {
            case PrivacyMethod.Off when saved.On != false:
                _display.Apply(id, MccsCapabilities.PowerMode, MccsCapabilities.PowerOn);
                break;
            case PrivacyMethod.Dim or PrivacyMethod.DimCover or PrivacyMethod.DimGamma:
                if (saved.Brightness is { } brightness)
                {
                    _display.Apply(id, MccsCapabilities.Brightness, brightness);
                }

                if (saved.Contrast is { } contrast)
                {
                    _display.Apply(id, MccsCapabilities.Contrast, contrast);
                }

                break;
        }

        if (saved.Method is PrivacyMethod.Gamma or PrivacyMethod.DimGamma)
        {
            return RestoreGamma(monitor, saved);
        }

        return true;
    }

    /// <summary>
    /// Makes every monitor match its method. <paramref name="fresh"/> asks the monitors (watchdog, first check);
    /// otherwise the last known values are used (right after turning on, or after a scan that just read them).
    /// </summary>
    private async Task EnforceAsync(PrivacySession session, bool fresh)
    {
        var current = _display.Monitors.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var covers = new List<CoverArea>();
        var anyGamma = false;

        // A colour table hides nothing while HDR is on: keep it off on those screens (switched on by hand, a game, or
        // a restart in between).
        var gammaScreens = session.Monitors
            .Where(m => m.Value.Method is PrivacyMethod.Gamma or PrivacyMethod.DimGamma && current.ContainsKey(m.Key))
            .Select(m => m.Key)
            .ToList();
        if (gammaScreens.Count > 0)
        {
            await _display.HoldHdrOffAsync(DisplayController.PrivacyOwner, gammaScreens);
        }

        foreach (var (id, saved) in session.Monitors)
        {
            if (!current.TryGetValue(id, out var monitor))
            {
                continue;
            }

            var known = _display.KnownLevels(id);
            var hadDdcCheck = CheckOf(id, "ddc") is { State: Confirmed };
            switch (saved.Method)
            {
                case PrivacyMethod.Off when saved.On != false:
                {
                    // A monitor in standby often doesn't answer. When asking it, only a clear "I'm on" counts as woken
                    // up; otherwise anything but a known "off" gets the off command (sending it twice is harmless).
                    bool needsOff;
                    uint? power = null;
                    if (fresh)
                    {
                        power = await _display.ReadAsync(id, MccsCapabilities.PowerMode);
                        needsOff = power == MccsCapabilities.PowerOn;
                    }
                    else
                    {
                        needsOff = known.On != false;
                    }

                    if (needsOff)
                    {
                        if (fresh)
                        {
                            _logger.LogInformation("Privacy mode: {Monitor} turned itself back on; turning it off again", saved.Name);
                        }

                        _display.Apply(id, MccsCapabilities.PowerMode, monitor.PowerOffValue ?? MccsCapabilities.PowerStandby);
                    }

                    if (fresh)
                    {
                        SetCheck(id, "ddc", power is null
                            ? (SentNotConfirmed, "Standby sent over DDC/CI. The monitor doesn't answer while in standby, so PocketPC can't confirm it's off; check it yourself.")
                            : power == MccsCapabilities.PowerOn
                                ? (SentNotConfirmed, "It was on again; standby sent again.")
                                : (Confirmed, $"The monitor reports standby over DDC/CI (D6 = {power})."));
                    }
                    else if (needsOff || !hadDdcCheck)
                    {
                        SetCheck(id, "ddc", (SentNotConfirmed, "Standby sent over DDC/CI; checking in a few seconds."));
                    }

                    break;
                }

                case PrivacyMethod.Off:
                    SetCheck(id, "ddc", (Confirmed, "It was already off before privacy mode; left off."));
                    break;

                case PrivacyMethod.Dim or PrivacyMethod.DimCover or PrivacyMethod.DimGamma:
                {
                    uint? brightness = null, contrast = null;
                    var sent = false;
                    if (saved.Brightness is not null)
                    {
                        brightness = fresh ? await _display.ReadAsync(id, MccsCapabilities.Brightness) : known.Brightness;
                        if (brightness is null or > 0)
                        {
                            _display.Apply(id, MccsCapabilities.Brightness, 0);
                            sent = true;
                        }
                    }

                    if (saved.Contrast is not null)
                    {
                        contrast = fresh ? await _display.ReadAsync(id, MccsCapabilities.Contrast) : known.Contrast;
                        if (contrast is null or > 0)
                        {
                            _display.Apply(id, MccsCapabilities.Contrast, 0);
                            sent = true;
                        }
                    }

                    if (fresh)
                    {
                        var dimmed = brightness == 0 && (saved.Contrast is null || contrast == 0);
                        SetCheck(id, "ddc", dimmed
                            ? (Confirmed, "The monitor reports brightness 0" + (saved.Contrast is null ? " over DDC/CI." : " and contrast 0 over DDC/CI."))
                            : brightness is null
                                ? (SentNotConfirmed, "Brightness 0 sent over DDC/CI, but the monitor didn't answer when asked.")
                                : (SentNotConfirmed, $"The monitor still reported brightness {brightness}; 0 sent again."));
                    }
                    else if (sent || !hadDdcCheck)
                    {
                        SetCheck(id, "ddc", (SentNotConfirmed, "Brightness and contrast 0 sent over DDC/CI; checking in a few seconds."));
                    }

                    break;
                }
            }

            if (saved.Method is PrivacyMethod.Gamma or PrivacyMethod.DimGamma)
            {
                anyGamma = true;
                var gamma = EnforceGamma(monitor, saved);
                SetCheck(id, "gamma", gamma);
                if (gamma.State == FailedState)
                {
                    _problems[id] = "gamma_refused";
                }
                else if (_problems.GetValueOrDefault(id) == "gamma_refused")
                {
                    _problems.Remove(id);
                }
            }

            if (saved.Method is PrivacyMethod.Cover or PrivacyMethod.DimCover)
            {
                covers.Add(new CoverArea(id, monitor.Left, monitor.Top, monitor.Width, monitor.Height));
            }

            if (saved.Method == PrivacyMethod.None)
            {
                _problems[id] = "cannot_hide";
                SetCheck(id, "none", (FailedState, "No DDC/CI and software dimming isn't possible here, so \"auto\" has nothing it may use. You can choose the black cover window for this monitor."));
            }
        }

        foreach (var id in _problems.Where(p => p.Value == "cover_failed").Select(p => p.Key).ToList())
        {
            _problems.Remove(id);
        }

        if (covers.Count == 0)
        {
            _backend.HideCovers();
        }
        else
        {
            var failed = _backend.ShowCovers(covers).ToHashSet(StringComparer.Ordinal);
            foreach (var cover in covers)
            {
                if (failed.Contains(cover.MonitorId))
                {
                    _problems[cover.MonitorId] = "cover_failed";
                    _logger.LogWarning("Privacy mode: couldn't cover monitor {Monitor}", cover.MonitorId);
                    SetCheck(cover.MonitorId, "cover", (FailedState, "The black cover window couldn't be shown (or Windows wouldn't hide it from screen capture, so it wasn't shown)."));
                }
                else
                {
                    SetCheck(cover.MonitorId, "cover", (Confirmed, "Black cover window shown (a fallback). Windows hides it from software capture (OBS, Sunshine, screenshots see the desktop); a hardware capture card sees black."));
                }
            }
        }

        if (anyGamma)
        {
            _gammaCheck ??= _time.CreateTimer(_ => _ = GammaCheckSafeAsync(), null, GammaCheckInterval, GammaCheckInterval);
        }
        else
        {
            _gammaCheck?.Dispose();
            _gammaCheck = null;
        }
    }

    /// <summary>
    /// Dims one display through its gamma ramp: keeps the level already applied if the ramp still reads back that way,
    /// else tries <see cref="GammaRamp.Levels"/> from the darkest and keeps the first Windows accepts and reads back.
    /// </summary>
    private (string State, string Detail) EnforceGamma(MonitorScan monitor, SavedMonitor saved)
    {
        if (string.IsNullOrEmpty(monitor.GdiDevice) || !_backend.GammaSupported)
        {
            return (FailedState, "Software dimming isn't available for this monitor.");
        }

        var gdi = monitor.GdiDevice;
        try
        {
            var original = GammaRamp.FromBase64(saved.GammaRamp) ?? GammaRamp.Identity();
            if (saved.GammaLevel is { } level && GammaRamp.Matches(_backend.ReadGamma(gdi), GammaRamp.Scale(original, level)))
            {
                return (Confirmed, GammaDetail(level));
            }

            if (saved.GammaLevel is not null)
            {
                _logger.LogInformation("Privacy mode: the software dimming of {Monitor} was undone (display change, another app); applying it again", saved.Name);
            }

            foreach (var candidate in GammaRamp.Levels)
            {
                var ramp = GammaRamp.Scale(original, candidate);
                if (!_backend.WriteGamma(gdi, ramp))
                {
                    continue; // refused: Windows limits how far a ramp may go
                }

                if (GammaRamp.Matches(_backend.ReadGamma(gdi), ramp))
                {
                    if (saved.GammaLevel != candidate)
                    {
                        saved.GammaLevel = candidate;
                        _store.Save();
                        _logger.LogInformation("Privacy mode: {Monitor} dimmed in software to {Level:P0} (the darkest Windows accepted)", saved.Name, candidate);
                    }

                    return (Confirmed, GammaDetail(candidate));
                }
            }

            _backend.WriteGamma(gdi, original);
            return (FailedState, "Windows refused every software dimming level for this monitor (or the driver ignored it).");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Privacy mode: software dimming of {Monitor} failed", saved.Name);
            return (FailedState, "Software dimming failed: " + e.Message);
        }
    }

    private static string GammaDetail(double level) => level <= 0
        ? "Dimmed in software to black (read back from the graphics driver). Screen capture still sees the normal desktop."
        : $"Dimmed in software to {level:P0} of normal brightness, the darkest Windows allows (read back from the graphics driver). Screen capture still sees the normal desktop.";

    private bool RestoreGamma(MonitorScan monitor, SavedMonitor saved)
    {
        if (string.IsNullOrEmpty(monitor.GdiDevice))
        {
            return false;
        }

        try
        {
            var original = GammaRamp.FromBase64(saved.GammaRamp) ?? GammaRamp.Identity();
            var ok = _backend.WriteGamma(monitor.GdiDevice, original) && GammaRamp.Matches(_backend.ReadGamma(monitor.GdiDevice), original);
            if (!ok)
            {
                _logger.LogWarning("Privacy mode: the gamma ramp of {Monitor} couldn't be put back", saved.Name);
            }

            return ok;
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Privacy mode: putting the gamma ramp of {Monitor} back failed", saved.Name);
            return false;
        }
    }

    private static (string State, string Detail) Combine((string State, string Detail) a, (string State, string Detail) b)
    {
        static int Rank(string s) => s == Confirmed ? 2 : s == SentNotConfirmed ? 1 : 0;
        var state = Rank(a.State) <= Rank(b.State) ? a.State : b.State;
        return (state, a.Detail + " " + b.Detail);
    }

    /// <summary>Records one part's check. True when it changed.</summary>
    private bool SetCheck(string id, string part, (string State, string Detail) result)
    {
        lock (_checks)
        {
            if (!_checks.TryGetValue(id, out var parts))
            {
                parts = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
                _checks[id] = parts;
            }

            if (parts.TryGetValue(part, out var before) && before == result)
            {
                return false;
            }

            parts[part] = result;
            return true;
        }
    }

    private (string State, string Detail)? CheckOf(string id, string part)
    {
        lock (_checks)
        {
            return _checks.TryGetValue(id, out var parts) && parts.TryGetValue(part, out var r) ? r : null;
        }
    }

    /// <summary>Forgets the checks of one monitor (its method changed), or of all when <paramref name="id"/> is null.</summary>
    private void ClearChecks(string? id)
    {
        lock (_checks)
        {
            if (id is null)
            {
                _checks.Clear();
            }
            else
            {
                _checks.Remove(id);
            }
        }
    }

    // ---- Sound ----

    private void HoldSound()
    {
        try
        {
            _sound?.HoldMuted();
            _problems.Remove(SoundProblemKey);
        }
        catch (Exception e)
        {
            _problems[SoundProblemKey] = "sound_failed";
            _logger.LogError(e, "Privacy mode: muting the room failed");
        }
    }

    private IReadOnlyList<string> ReleaseSound()
    {
        try
        {
            return _sound?.Release() ?? [];
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Privacy mode: unmuting the room failed");
            return [];
        }
    }

    // ---- Lighting ----

    private async Task HoldLightsAsync()
    {
        try
        {
            await _lighting!.HoldOffAsync();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Privacy mode: switching the lighting off failed");
        }
    }

    private async Task ReleaseLightsAsync()
    {
        try
        {
            if (_lighting is not null)
            {
                await _lighting.ReleaseAsync(); // no-op when it wasn't holding
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Privacy mode: handing the lighting back failed");
        }
    }

    /// <summary>A lighting app switched off (or stopped doing so) after the fact: tell the phones.</summary>
    private void OnLightingChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _ = RepublishAsync();
        }
    }

    private async Task RepublishAsync()
    {
        await _gate.WaitAsync();
        try
        {
            Publish();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Privacy mode: publishing failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- Events ----

    private void OnRescanned(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _ = ReapplyAsync();
        }
    }

    /// <summary>After a scan: learn from monitors that disconnected, include new ones, re-apply everything (when on).</summary>
    private async Task ReapplyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_restoreReason is { } reason && _store.Active is not null)
            {
                _restoreReason = null;
                var outcome = await TurnOffAsync(reason);
                _commands.LogLocal("start", "privacy.off", reason + (outcome.NotRestored.Count == 0
                    ? "; screens restored"
                    : "; not restored: " + string.Join(", ", outcome.NotRestored)));
                return;
            }

            if (_store.Active is not { } session)
            {
                Publish(); // the monitor list (and what "auto" means for each) may have changed
                return;
            }

            var now = _time.GetLocalNow();
            var current = _display.Monitors;
            var currentIds = current.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);

            foreach (var (id, saved) in session.Monitors)
            {
                if (saved.Method == PrivacyMethod.Off && !currentIds.Contains(id) && now - saved.AppliedAt < DropWindow
                    && _store.ChoiceFor(id) == PrivacyMethod.Auto && _store.DropsWhenOff.Add(id))
                {
                    // It went away right after standby: it's a monitor that disconnects when off. From now on "auto"
                    // dims it instead; this session too, once it's back (moving the mouse wakes it).
                    saved.Method = FallbackFor(saved.CanDim, saved.CanGamma);
                    ClearChecks(id);
                    _problems[id] = "dropped_when_off";
                    _logger.LogWarning("Privacy mode: {Monitor} disconnected when turned off; it will be dimmed instead", saved.Name);
                    _commands.LogLocal("automatic", "privacy.method", $"{saved.Name} disconnects when off; using {saved.Method}");
                }
            }

            foreach (var monitor in current.Where(m => !session.Monitors.ContainsKey(m.Id)))
            {
                session.Monitors[monitor.Id] = await SnapshotAsync(monitor);
                _logger.LogInformation("Privacy mode: new monitor {Monitor}, hiding it too", monitor.Name);
            }

            _store.Save();
            await EnforceAsync(session, fresh: false);
            Publish();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Privacy mode: re-applying after a display change failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnExitHotkey(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _ = SetFromPcAsync(false, "hotkey");
        }
    }

    private void StartWatchdog()
    {
        _watchdog?.Dispose();
        _watchdog = _time.CreateTimer(_ => _ = WatchdogSafeAsync(), null, WatchdogInterval, WatchdogInterval);
    }

    private void StopWatchdog()
    {
        _watchdog?.Dispose();
        _watchdog = null;
        _gammaCheck?.Dispose();
        _gammaCheck = null;
        _firstCheck?.Dispose();
        _firstCheck = null;
    }

    private async Task WatchdogSafeAsync()
    {
        try
        {
            await WatchdogTickAsync();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Privacy mode watchdog failed");
        }
    }

    private async Task GammaCheckSafeAsync()
    {
        try
        {
            await GammaCheckNowAsync();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Privacy mode gamma check failed");
        }
    }

    // ---- Commands ----

    private async Task<RemoteReply> SetMethodCommand(RemoteCall call)
    {
        var monitorId = call.GetString("monitor", 64);
        var methodName = call.GetString("method", 20);
        var method = Choices.Cast<PrivacyMethod?>().FirstOrDefault(c => MethodName(c!.Value) == methodName)
            ?? throw new RemoteArgumentException("method");

        await _gate.WaitAsync();
        try
        {
            var monitor = _display.Monitors.FirstOrDefault(m => m.Id == monitorId);
            if (monitor is null)
            {
                return RemoteReply.Fail("unknown_monitor", 404);
            }

            if (!AvailableChoices(monitor).Contains(method))
            {
                return RemoteReply.Fail("not_supported", 409);
            }

            if (method == PrivacyMethod.Auto)
            {
                _store.Methods.Remove(monitorId);
            }
            else
            {
                _store.Methods[monitorId] = method;
            }

            // Privacy mode is on: switch this monitor over now (undo the old method, apply the new one).
            if (_store.Active is { } session && session.Monitors.TryGetValue(monitorId, out var saved))
            {
                var next = Resolve(monitor);
                if (next != saved.Method)
                {
                    Restore(monitor, saved);
                    saved.Method = next;
                    saved.AppliedAt = _time.GetLocalNow();
                    _problems.Remove(monitorId);
                    ClearChecks(monitorId);
                    await EnforceAsync(session, fresh: false);
                }
            }

            _store.Save();
            Publish();
            return RemoteReply.Ok();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// <c>{muteSound, lightsOff}</c> (either or both): whether privacy mode mutes the room and switches the RGB lighting
    /// off. While it's on, a change applies at once.
    /// </summary>
    private async Task<RemoteReply> SetOptionsCommand(RemoteCall call)
    {
        var muteSound = call.Has("muteSound") ? call.GetBool("muteSound") : (bool?)null;
        var lightsOff = call.Has("lightsOff") ? call.GetBool("lightsOff") : (bool?)null;
        if (lightsOff == true && _lighting is null)
        {
            return RemoteReply.Fail("not_supported", 409);
        }

        await _gate.WaitAsync();
        try
        {
            if (muteSound is { } mute)
            {
                if (mute && _sound is null)
                {
                    return RemoteReply.Fail("not_supported", 409);
                }

                _store.MuteSound = mute;
                if (_store.Active is { } session && session.SoundHeld != mute)
                {
                    session.SoundHeld = mute;
                    if (mute)
                    {
                        _store.Save(); // saved before muting, like the rest
                        HoldSound();
                    }
                    else
                    {
                        _notRestored = ReleaseSound();
                        _problems.Remove(SoundProblemKey);
                    }
                }
            }

            if (lightsOff is { } lights)
            {
                _store.LightsOff = lights;
                if (_store.Active is { } session && session.LightsHeld != lights)
                {
                    session.LightsHeld = lights;
                    _store.Save();
                    if (lights)
                    {
                        await HoldLightsAsync();
                    }
                    else
                    {
                        await ReleaseLightsAsync();
                    }
                }
            }

            _store.Save();
            Publish();
            return RemoteReply.Ok();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- Section ----

    public static string MethodName(PrivacyMethod method) => method switch
    {
        PrivacyMethod.Auto => "auto",
        PrivacyMethod.Off => "off",
        PrivacyMethod.Dim => "dim",
        PrivacyMethod.Gamma => "gamma",
        PrivacyMethod.DimGamma => "dimGamma",
        PrivacyMethod.Cover => "cover",
        PrivacyMethod.DimCover => "dimCover",
        _ => "none",
    };

    private IReadOnlyList<string> LightingApps()
    {
        try
        {
            return _lighting?.Apps ?? [];
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Listing the lighting apps failed");
            return [];
        }
    }

    private IReadOnlyList<LightingAppStatus> LightingStatus()
    {
        try
        {
            return _lighting?.Status ?? [];
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Reading the lighting apps' state failed");
            return [];
        }
    }

    private void Publish()
    {
        var session = _store.Active;
        var current = _display.Monitors;
        var verified = Verified;
        var monitors = current.Select(m =>
        {
            SavedMonitor? saved = null;
            var applied = session is not null && session.Monitors.TryGetValue(m.Id, out saved) ? saved.Method : (PrivacyMethod?)null;
            var check = verified.TryGetValue(m.Id, out var v) ? v : ((string State, string Detail)?)null;
            return new
            {
                id = m.Id,
                name = m.Name,
                choice = MethodName(_store.ChoiceFor(m.Id)),
                method = MethodName(applied ?? Resolve(m)),
                available = AvailableChoices(m).Select(MethodName).ToList(),
                dropsWhenOff = _store.DropsWhenOff.Contains(m.Id),
                problem = _problems.GetValueOrDefault(m.Id),
                state = session is null ? null : check?.State ?? SentNotConfirmed,
                stateDetail = session is null ? null : check?.Detail,
                gammaLevel = saved?.GammaLevel is { } level ? (int?)Math.Round(level * 100) : null,
            };
        }).ToList();

        // Monitors privacy mode changed that are gone now (unplugged, or disconnected in standby).
        if (session is not null)
        {
            var ids = current.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            monitors.AddRange(session.Monitors.Where(s => !ids.Contains(s.Key)).Select(s => new
            {
                id = s.Key,
                name = s.Value.Name,
                choice = MethodName(_store.ChoiceFor(s.Key)),
                method = MethodName(s.Value.Method),
                available = new List<string>(),
                dropsWhenOff = _store.DropsWhenOff.Contains(s.Key),
                problem = (string?)(_problems.GetValueOrDefault(s.Key) ?? "gone"),
                state = (string?)SentNotConfirmed,
                stateDetail = (string?)"Not connected to Windows right now.",
                gammaLevel = s.Value.GammaLevel is { } level ? (int?)Math.Round(level * 100) : null,
            }));
        }

        var lightsHeld = session?.LightsHeld == true;
        _state.Publish(Section, new
        {
            on = session is not null,
            since = session?.Since,
            startedBy = session?.StartedBy,
            coverSupported = _backend.CoverSupported,
            gammaSupported = _backend.GammaSupported,
            exitHotkey = _backend.ExitHotkey,
            monitors,
            notRestored = _notRestored,
            soundAvailable = _sound is not null,
            muteSound = _sound is not null && _store.MuteSound,
            soundHeld = session?.SoundHeld == true,
            soundProblem = _problems.GetValueOrDefault(SoundProblemKey),
            lightsApps = LightingApps(),
            lightsOff = _lighting is not null && _store.LightsOff,
            lightsHeld,
            lightsFailed = lightsHeld && _lighting is not null ? _lighting.Failed : [],
            lightsStatus = LightingStatus().Select(s => new
            {
                app = s.Name,
                state = s.Result.StateName,
                reason = s.Result.Reason,
                fix = s.Result.Fix,
            }).ToList(),
        });
    }
}
