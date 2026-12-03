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
/// brightness and contrast 0 plus a capture-hidden black window, else just that window.</item>
/// <item>Before changing anything, the values to restore are saved to privacy.json. Turning it off puts them back
/// exactly (in the monitor's own scale). If the PC or PocketPC restarts meanwhile, privacy mode stays on.</item>
/// <item>While on: Windows keeps the signal on (no blanking, screensaver, lock or sleep), phone screen controls wait,
/// and a watchdog re-applies the method if a monitor wakes up or changes by itself. Display changes re-apply too.</item>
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

    public static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(30);

    /// <summary>A monitor that vanishes this soon after being turned off is one that disconnects when off.</summary>
    public static readonly TimeSpan DropWindow = TimeSpan.FromSeconds(90);

    /// <summary>Key for sound problems in the problem list (monitor ids never look like this).</summary>
    private const string SoundProblemKey = "#sound";

    private static readonly PrivacyMethod[] Choices =
        [PrivacyMethod.Auto, PrivacyMethod.Off, PrivacyMethod.Dim, PrivacyMethod.Cover, PrivacyMethod.DimCover];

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
    private readonly Dictionary<string, string> _problems = new(StringComparer.Ordinal);
    private ITimer? _watchdog;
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
        IRoomLighting? lighting = null)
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

        if (_store.Active is not null)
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

        Publish();
    }

    public bool IsOn => _store.Active is not null;

    /// <summary>The key combination that ends privacy mode at the PC.</summary>
    public string ExitHotkey => _backend.ExitHotkey;

    /// <summary>The method a monitor gets with its current choice (what "auto" means for it).</summary>
    public PrivacyMethod Resolve(MonitorScan monitor)
    {
        var canOff = monitor.Ddc && monitor.PowerOffValue is not null;
        var canDim = monitor.Ddc && monitor.Brightness is not null;
        var canCover = _backend.CoverSupported;

        switch (_store.ChoiceFor(monitor.Id))
        {
            case PrivacyMethod.Off when canOff:
                return PrivacyMethod.Off;
            case PrivacyMethod.Dim when canDim:
                return PrivacyMethod.Dim;
            case PrivacyMethod.Cover when canCover:
                return PrivacyMethod.Cover;
            case PrivacyMethod.DimCover when canDim && canCover:
                return PrivacyMethod.DimCover;
        }

        // Auto. Standby is the darkest and simplest, but DisplayPort monitors often disconnect from Windows when
        // they go to standby (Windows then moves your windows), so those are dimmed and covered instead.
        if (canOff && monitor.Connection != "DisplayPort" && !_store.DropsWhenOff.Contains(monitor.Id))
        {
            return PrivacyMethod.Off;
        }

        return FallbackFor(canDim);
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
    }

    /// <summary>One watchdog round now (tests; the timer calls this every 30 s while privacy mode is on).</summary>
    internal async Task WatchdogTickAsync()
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

    /// <summary>Waits for re-applying after a display change (tests).</summary>
    internal async Task SettleAsync()
    {
        await _gate.WaitAsync();
        _gate.Release();
        await _display.FlushAsync();
    }

    private PrivacyMethod FallbackFor(bool canDim) =>
        canDim && _backend.CoverSupported ? PrivacyMethod.DimCover
        : canDim ? PrivacyMethod.Dim
        : _backend.CoverSupported ? PrivacyMethod.Cover
        : PrivacyMethod.None;

    private List<PrivacyMethod> AvailableChoices(MonitorScan m)
    {
        var canOff = m.Ddc && m.PowerOffValue is not null;
        var canDim = m.Ddc && m.Brightness is not null;
        var canCover = _backend.CoverSupported;
        return Choices.Where(c => c switch
        {
            PrivacyMethod.Off => canOff,
            PrivacyMethod.Dim => canDim,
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
            _display.Unlock();
            throw;
        }

        _problems.Clear();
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

        var current = _display.Monitors.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var notRestored = new List<string>();
        foreach (var (id, saved) in session.Monitors)
        {
            if (!current.Contains(id))
            {
                // A covered monitor needs nothing back; one we changed over DDC/CI does.
                if (saved.Method is PrivacyMethod.Off or PrivacyMethod.Dim or PrivacyMethod.DimCover)
                {
                    notRestored.Add(saved.Name);
                }

                continue;
            }

            Restore(id, saved);
        }

        await _display.FlushAsync();
        _backend.SetActive(false);
        _display.Unlock();
        notRestored.AddRange(ReleaseSound());
        await ReleaseLightsAsync();

        _store.Active = null;
        _store.Save();
        _problems.Clear();
        _notRestored = notRestored;
        Publish();

        _logger.LogInformation("Privacy mode off ({Source}){NotRestored}", source,
            notRestored.Count == 0 ? "" : "; not connected, so not restored: " + string.Join(", ", notRestored));
        return new PrivacyOutcome(true, notRestored);
    }

    private async Task<SavedMonitor> SnapshotAsync(MonitorScan monitor)
    {
        var levels = await _display.ReadLevelsAsync(monitor.Id);
        return new SavedMonitor
        {
            Name = monitor.Name,
            Method = Resolve(monitor),
            Brightness = levels.Brightness,
            Contrast = levels.Contrast,
            On = levels.On,
            CanDim = monitor.Ddc && monitor.Brightness is not null,
            AppliedAt = _time.GetLocalNow(),
        };
    }

    /// <summary>Puts one monitor back as it was (the cover is handled for all monitors at once).</summary>
    private void Restore(string id, SavedMonitor saved)
    {
        switch (saved.Method)
        {
            case PrivacyMethod.Off when saved.On != false:
                _display.Apply(id, MccsCapabilities.PowerMode, MccsCapabilities.PowerOn);
                break;
            case PrivacyMethod.Dim or PrivacyMethod.DimCover:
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
    }

    /// <summary>
    /// Makes every monitor match its method. <paramref name="fresh"/> asks the monitors (watchdog); otherwise the
    /// last known values are used (right after turning on, or after a scan that just read them).
    /// </summary>
    private async Task EnforceAsync(PrivacySession session, bool fresh)
    {
        var current = _display.Monitors.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var covers = new List<CoverArea>();

        foreach (var (id, saved) in session.Monitors)
        {
            if (!current.TryGetValue(id, out var monitor))
            {
                continue;
            }

            var known = _display.KnownLevels(id);
            switch (saved.Method)
            {
                case PrivacyMethod.Off when saved.On != false:
                {
                    // A monitor in standby often doesn't answer. When asking it, only a clear "I'm on" counts as woken
                    // up; otherwise anything but a known "off" gets the off command (sending it twice is harmless).
                    bool needsOff;
                    if (fresh)
                    {
                        var power = await _display.ReadAsync(id, MccsCapabilities.PowerMode);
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

                    break;
                }

                case PrivacyMethod.Dim or PrivacyMethod.DimCover:
                    if (saved.Brightness is not null)
                    {
                        var brightness = fresh ? await _display.ReadAsync(id, MccsCapabilities.Brightness) : known.Brightness;
                        if (brightness is null or > 0)
                        {
                            _display.Apply(id, MccsCapabilities.Brightness, 0);
                        }
                    }

                    if (saved.Contrast is not null)
                    {
                        var contrast = fresh ? await _display.ReadAsync(id, MccsCapabilities.Contrast) : known.Contrast;
                        if (contrast is null or > 0)
                        {
                            _display.Apply(id, MccsCapabilities.Contrast, 0);
                        }
                    }

                    break;
            }

            if (saved.Method is PrivacyMethod.Cover or PrivacyMethod.DimCover)
            {
                covers.Add(new CoverArea(id, monitor.Left, monitor.Top, monitor.Width, monitor.Height));
            }

            if (saved.Method == PrivacyMethod.None)
            {
                _problems[id] = "cannot_hide";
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
            foreach (var failed in _backend.ShowCovers(covers))
            {
                _problems[failed] = "cover_failed";
                _logger.LogWarning("Privacy mode: couldn't cover monitor {Monitor}", failed);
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
                    // dims and covers it instead; this session too, once it's back (moving the mouse wakes it).
                    saved.Method = FallbackFor(saved.CanDim);
                    _problems[id] = "dropped_when_off";
                    _logger.LogWarning("Privacy mode: {Monitor} disconnected when turned off; it will be dimmed and covered instead", saved.Name);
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
                    Restore(monitorId, saved);
                    saved.Method = next;
                    saved.AppliedAt = _time.GetLocalNow();
                    _problems.Remove(monitorId);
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

    private static string MethodName(PrivacyMethod method) => method switch
    {
        PrivacyMethod.Auto => "auto",
        PrivacyMethod.Off => "off",
        PrivacyMethod.Dim => "dim",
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

    private void Publish()
    {
        var session = _store.Active;
        var current = _display.Monitors;
        var monitors = current.Select(m =>
        {
            var applied = session is not null && session.Monitors.TryGetValue(m.Id, out var saved) ? saved.Method : (PrivacyMethod?)null;
            return new
            {
                id = m.Id,
                name = m.Name,
                choice = MethodName(_store.ChoiceFor(m.Id)),
                method = MethodName(applied ?? Resolve(m)),
                available = AvailableChoices(m).Select(MethodName).ToList(),
                dropsWhenOff = _store.DropsWhenOff.Contains(m.Id),
                problem = _problems.GetValueOrDefault(m.Id),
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
            }));
        }

        _state.Publish(Section, new
        {
            on = session is not null,
            since = session?.Since,
            startedBy = session?.StartedBy,
            coverSupported = _backend.CoverSupported,
            exitHotkey = _backend.ExitHotkey,
            monitors,
            notRestored = _notRestored,
            soundAvailable = _sound is not null,
            muteSound = _sound is not null && _store.MuteSound,
            soundHeld = session?.SoundHeld == true,
            soundProblem = _problems.GetValueOrDefault(SoundProblemKey),
            lightsApps = LightingApps(),
            lightsOff = _lighting is not null && _store.LightsOff,
            lightsHeld = session?.LightsHeld == true,
            lightsFailed = session?.LightsHeld == true && _lighting is not null ? _lighting.Failed : [],
        });
    }
}
