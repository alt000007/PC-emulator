using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Core.Remote.Sound;

/// <summary>
/// Sound in the Remote tab: volume and mute of each output, the volume cap, per-app volume, which output you hear,
/// SteelSeries Sonar's channels and media keys. Publishes the <c>sound</c> section and handles <c>sound.*</c> commands.
/// <list type="bullet">
/// <item>"The room" is the outputs people near the PC can hear: real devices (speakers, headphones, the monitor's
/// HDMI audio…), not virtual ones (Sonar, Voicemeeter, VB-Cable), which only pass sound on. Each output's guess
/// can be changed. The volume cap and privacy mode's mute apply to the room outputs: that's where the sound
/// reaches the room after every mixer (Sonar's included), and the stream or a recording doesn't depend on it.</item>
/// <item>The cap and privacy mode's mute are enforced on Windows' own change notifications (no polling): turning the
/// volume up at the PC past the cap, or unmuting while privacy mode is on, is undone at once.</item>
/// <item>Sonar has no notifications, so it's read every 2 s, and only while a phone has the Remote tab open.</item>
/// </list>
/// </summary>
public sealed class SoundController : IRoomSound, IDisposable
{
    public const string Section = "sound";

    /// <summary>Output id meaning "the output whose volume you hear": Sonar's output when Sonar runs, else Windows' default.</summary>
    public const string MainOutput = "main";

    public static readonly TimeSpan SonarPollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Volumes this far above the cap (0–1 scale) count as above it (devices round volumes a little).</summary>
    private const float CapTolerance = 0.005f;

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly ISoundBackend _backend;
    private readonly IMediaBackend? _media;
    private readonly ISonar? _sonar;
    private readonly RemoteStateHub _state;
    private readonly string _settingsPath;
    private readonly SoundSettings _settings;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    // Settings, the hold and every enforcing change go through this lock.
    private readonly object _lock = new();

    // One worker at a time enforces and publishes; changes that arrive meanwhile are coalesced into its next round.
    private readonly object _workLock = new();
    private Task _worker = Task.CompletedTask;
    private bool _workerRunning;
    private bool _dirty;

    private readonly object _sonarLock = new();
    private ITimer? _sonarTimer;
    private volatile SonarState? _sonarState;
    private string? _sonarSignature;
    private int _sonarPolling;
    private bool _disposed;

    public SoundController(
        ISoundBackend backend,
        IMediaBackend? media,
        ISonar? sonar,
        RemoteControl remote,
        string settingsPath,
        ILogger? logger = null,
        TimeProvider? time = null)
    {
        _backend = backend;
        _media = media;
        _sonar = sonar;
        _state = remote.State;
        _settingsPath = settingsPath;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _settings = SoundSettings.Load(settingsPath);
        if (_settings.LoadError is not null)
        {
            _logger.LogWarning("sound.json couldn't be read ({Error}); using defaults", _settings.LoadError);
        }

        var commands = remote.Commands;
        commands.Register("sound.setVolume", call => Task.FromResult(SetVolumeCommand(call)));
        commands.Register("sound.setMute", call => Task.FromResult(SetMuteCommand(call)));
        commands.Register("sound.setOutput", SetOutputCommand);
        commands.Register("sound.setCap", call => Task.FromResult(SetCapCommand(call)));
        commands.Register("sound.setRoom", call => Task.FromResult(SetRoomCommand(call)));
        commands.Register("sound.setAppVolume", call => Task.FromResult(AppCommand(call, mute: false)));
        commands.Register("sound.setAppMute", call => Task.FromResult(AppCommand(call, mute: true)));
        commands.Register("sound.sonar.setVolume", call => SonarCommand(call, mute: false));
        commands.Register("sound.sonar.setMute", call => SonarCommand(call, mute: true));
        commands.Register("sound.media", MediaCommand);

        _backend.Changed += OnChanged;
        if (_media is not null)
        {
            _media.Changed += OnChanged;
        }

        _state.ListenersChanged += OnListenersChanged;

        if (_settings.Hold is not null)
        {
            _logger.LogInformation("Privacy mode was keeping the room muted when PocketPC stopped; it still does");
        }

        Schedule();
        OnListenersChanged(this, EventArgs.Empty);
    }

    public bool Holding
    {
        get
        {
            lock (_lock)
            {
                return _settings.Hold is not null;
            }
        }
    }

    public void HoldMuted()
    {
        lock (_lock)
        {
            if (_settings.Hold is null)
            {
                // What to put back is on disk before anything is muted.
                _settings.Hold = new Dictionary<string, HeldOutput>(StringComparer.Ordinal);
                foreach (var output in _backend.Outputs().Where(IsRoom))
                {
                    _settings.Hold[output.Id] = new HeldOutput { Name = output.Name, WasMuted = output.Muted };
                }

                Save();
                _logger.LogInformation("Room sound muted: {Outputs}", string.Join(", ", _settings.Hold.Values.Select(h => h.Name)));
            }

            Enforce();
        }

        Schedule();
    }

    /// <summary>
    /// Switches the volume cap off (emergency stop): while it's on, the PC's own volume keys and mixer are pushed back
    /// down to it. False when it was already off.
    /// </summary>
    public bool LiftCap(string by)
    {
        lock (_lock)
        {
            if (!_settings.CapEnabled)
            {
                return false;
            }

            _settings.CapEnabled = false;
            Save();
        }

        _logger.LogInformation("Volume cap switched off ({By})", by);
        Schedule();
        return true;
    }

    public IReadOnlyList<string> Release()
    {
        var notRestored = new List<string>();
        lock (_lock)
        {
            if (_settings.Hold is not { } hold)
            {
                return [];
            }

            var current = _backend.Outputs().Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (id, held) in hold)
            {
                if (held.WasMuted)
                {
                    continue;
                }

                if (current.Contains(id))
                {
                    _backend.SetMute(id, false);
                }
                else
                {
                    notRestored.Add(held.Name);
                }
            }

            _settings.Hold = null;
            Save();
        }

        _logger.LogInformation("Room sound restored{NotRestored}", notRestored.Count == 0 ? "" : "; not connected: " + string.Join(", ", notRestored));
        Schedule();
        return notRestored;
    }

    public void Dispose()
    {
        _disposed = true;
        _backend.Changed -= OnChanged;
        if (_media is not null)
        {
            _media.Changed -= OnChanged;
        }

        _state.ListenersChanged -= OnListenersChanged;
        lock (_sonarLock)
        {
            _sonarTimer?.Dispose();
            _sonarTimer = null;
        }
    }

    /// <summary>Waits until pending enforcing and publishing is done (tests).</summary>
    internal async Task SettleAsync()
    {
        while (true)
        {
            Task worker;
            lock (_workLock)
            {
                if (!_workerRunning && !_dirty)
                {
                    return;
                }

                worker = _worker;
            }

            await worker;
        }
    }

    /// <summary>Reads Sonar now (tests; a timer does it every 2 s while a phone watches).</summary>
    internal Task PollSonarNowAsync() => PollSonarAsync();

    // ---- Room, cap and hold ----

    private bool IsRoom(SoundOutput output) =>
        _settings.Room.TryGetValue(output.Id, out var room) ? room : output.Kind == OutputKind.Physical;

    /// <summary>Applies the cap and the hold to the current outputs. Call with <see cref="_lock"/> held.</summary>
    private void Enforce()
    {
        var outputs = _backend.Outputs();
        var cap = _settings.CapEnabled ? _settings.CapPercent / 100f : (float?)null;
        var holdChanged = false;

        foreach (var output in outputs)
        {
            var room = IsRoom(output);
            if (_settings.Hold is { } hold)
            {
                if (room && !hold.ContainsKey(output.Id))
                {
                    // Plugged in (or switched to "room") while privacy mode is on: it's muted too, and put back after.
                    hold[output.Id] = new HeldOutput { Name = output.Name, WasMuted = output.Muted };
                    holdChanged = true;
                    _logger.LogInformation("Privacy mode: muting {Output} too", output.Name);
                }
                else if (!room && hold.Remove(output.Id, out var held))
                {
                    holdChanged = true;
                    if (!held.WasMuted && output.Muted)
                    {
                        _backend.SetMute(output.Id, false);
                    }
                }

                if (room && !output.Muted)
                {
                    _backend.SetMute(output.Id, true);
                }
            }

            if (room && cap is { } max && output.Volume > max + CapTolerance)
            {
                _logger.LogDebug("{Output} went above the volume cap; back to {Cap}%", output.Name, _settings.CapPercent);
                _backend.SetVolume(output.Id, max);
            }
        }

        if (holdChanged)
        {
            Save();
        }
    }

    private void Save()
    {
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(e, "Couldn't save sound.json");
        }
    }

    // ---- Work loop ----

    private void OnChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            Schedule();
        }
    }

    private void Schedule()
    {
        lock (_workLock)
        {
            _dirty = true;
            if (_workerRunning)
            {
                return;
            }

            _workerRunning = true;
            _worker = Task.Run(WorkLoop);
        }
    }

    private void WorkLoop()
    {
        while (true)
        {
            lock (_workLock)
            {
                if (!_dirty || _disposed)
                {
                    _workerRunning = false;
                    return;
                }

                _dirty = false;
            }

            try
            {
                lock (_lock)
                {
                    Enforce();
                }

                Publish();
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Sound: updating failed");
            }
        }
    }

    // ---- Sonar polling (only while a phone watches) ----

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        if (_sonar is null)
        {
            return;
        }

        lock (_sonarLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_state.ListenerCount > 0 && _sonarTimer is null)
            {
                _sonarTimer = _time.CreateTimer(_ => _ = PollSonarAsync(), null, TimeSpan.Zero, SonarPollInterval);
            }
            else if (_state.ListenerCount == 0 && _sonarTimer is not null)
            {
                _sonarTimer.Dispose();
                _sonarTimer = null;
            }
        }
    }

    private async Task PollSonarAsync()
    {
        if (_sonar is null || Interlocked.Exchange(ref _sonarPolling, 1) == 1)
        {
            return;
        }

        try
        {
            var state = await _sonar.ReadAsync();
            var signature = JsonSerializer.Serialize(new { state, problem = _sonar.Problem }, WebJson);
            _sonarState = state;
            if (signature != _sonarSignature)
            {
                _sonarSignature = signature;
                Schedule();
            }
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Reading Sonar failed");
        }
        finally
        {
            Volatile.Write(ref _sonarPolling, 0);
        }
    }

    // ---- Commands ----

    /// <summary>"main" or an output id → the output, or null.</summary>
    private SoundOutput? Find(string id, IReadOnlyList<SoundOutput> outputs) =>
        id == MainOutput ? Main(outputs) : outputs.FirstOrDefault(o => o.Id == id);

    /// <summary>The output whose volume you hear: the real device Sonar plays on, else Windows' default output.</summary>
    private SoundOutput? Main(IReadOnlyList<SoundOutput> outputs) => SonarOutput(outputs) ?? outputs.FirstOrDefault(o => o.IsDefault);

    private SoundOutput? SonarOutput(IReadOnlyList<SoundOutput> outputs)
    {
        if (_sonarState is not { OutputDeviceId: { } id } sonar)
        {
            return null;
        }

        return outputs.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? (sonar.OutputDeviceName is { } name ? outputs.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)) : null);
    }

    private RemoteReply SetVolumeCommand(RemoteCall call)
    {
        var id = call.GetString("output", 300);
        var value = call.GetInt("value", 0, 100);
        lock (_lock)
        {
            if (Find(id, _backend.Outputs()) is not { } output)
            {
                return RemoteReply.Fail("unknown_output", 404);
            }

            var applied = IsRoom(output) && _settings.CapEnabled ? Math.Min(value, _settings.CapPercent) : value;
            if (!_backend.SetVolume(output.Id, applied / 100f))
            {
                return RemoteReply.Fail("device_error", 502);
            }

            Schedule();
            return RemoteReply.Ok(new { volume = applied, capped = applied < value });
        }
    }

    private RemoteReply SetMuteCommand(RemoteCall call)
    {
        var id = call.GetString("output", 300);
        var muted = call.GetBool("muted");
        lock (_lock)
        {
            if (Find(id, _backend.Outputs()) is not { } output)
            {
                return RemoteReply.Fail("unknown_output", 404);
            }

            if (!muted && _settings.Hold is not null && IsRoom(output))
            {
                return RemoteReply.Fail("privacy_on", 409);
            }

            if (!_backend.SetMute(output.Id, muted))
            {
                return RemoteReply.Fail("device_error", 502);
            }

            Schedule();
            return RemoteReply.Ok();
        }
    }

    /// <summary>
    /// Switches what you hear to another output. With Sonar running, Sonar keeps Windows' default (its own devices)
    /// and sends its mix to the chosen device; <c>via: "windows"</c> changes Windows' default output instead.
    /// </summary>
    private async Task<RemoteReply> SetOutputCommand(RemoteCall call)
    {
        var id = call.GetString("output", 300);
        var via = call.GetOptionalString("via", 10);
        if (via is not (null or "sonar" or "windows"))
        {
            throw new RemoteArgumentException("via");
        }

        SoundOutput? output;
        lock (_lock)
        {
            output = _backend.Outputs().FirstOrDefault(o => o.Id == id);
        }

        if (output is null)
        {
            return RemoteReply.Fail("unknown_output", 404);
        }

        var throughSonar = via == "sonar" || (via is null && output.Kind != OutputKind.Sonar && _sonar is not null && await _sonar.ReadAsync(call.Cancellation) is not null);
        if (throughSonar)
        {
            if (_sonar is null || output.Kind == OutputKind.Sonar)
            {
                return RemoteReply.Fail(_sonar is null ? "no_sonar" : "not_supported", 409);
            }

            if (!await _sonar.SetOutputAsync(output.Id, output.Name, call.Cancellation))
            {
                return RemoteReply.Fail(_sonar.Problem ?? "no_sonar", _sonar.Problem is null ? 409 : 502);
            }

            await PollSonarAsync();
            Schedule();
            return RemoteReply.Ok(new { via = "sonar" });
        }

        if (!_backend.SetDefaultOutput(output.Id))
        {
            return RemoteReply.Fail("device_error", 502);
        }

        Schedule();
        return RemoteReply.Ok(new { via = "windows" });
    }

    private RemoteReply SetCapCommand(RemoteCall call)
    {
        var enabled = call.GetBool("enabled");
        var max = call.GetOptionalInt("max", SoundSettings.MinCap, 100);
        lock (_lock)
        {
            _settings.CapEnabled = enabled;
            if (max is { } value)
            {
                _settings.CapPercent = value;
            }

            Save();
            Enforce();
        }

        Schedule();
        return RemoteReply.Ok();
    }

    /// <summary><c>{output, room}</c>: whether the room hears this output; <c>room: null</c> goes back to the automatic guess.</summary>
    private RemoteReply SetRoomCommand(RemoteCall call)
    {
        var id = call.GetString("output", 300);
        bool? room = call.Has("room") ? call.GetBool("room") : null;
        lock (_lock)
        {
            if (_backend.Outputs().FirstOrDefault(o => o.Id == id) is null)
            {
                return RemoteReply.Fail("unknown_output", 404);
            }

            if (room is { } value)
            {
                _settings.Room[id] = value;
            }
            else
            {
                _settings.Room.Remove(id);
            }

            Save();
            Enforce();
        }

        Schedule();
        return RemoteReply.Ok();
    }

    private RemoteReply AppCommand(RemoteCall call, bool mute)
    {
        var app = call.GetString("app", 40);
        var muted = mute && call.GetBool("muted");
        var value = mute ? 0 : call.GetInt("value", 0, 100);
        var sessions = _backend.Sessions().Where(s => AppKey(s) == app).ToList();
        if (sessions.Count == 0)
        {
            return RemoteReply.Fail("unknown_app", 404);
        }

        // An app can have several sessions (processes, outputs): it's only "done" when Windows took every one.
        var failed = 0;
        foreach (var session in sessions)
        {
            if (!(mute ? _backend.SetSessionMute(session.Id, muted) : _backend.SetSessionVolume(session.Id, value / 100f)))
            {
                failed++;
            }
        }

        Schedule();
        return failed == 0 ? RemoteReply.Ok()
            : failed == sessions.Count ? RemoteReply.Fail("device_error", 502)
            : RemoteReply.Fail("partly_applied", 502, $"Windows refused {failed} of the app's {sessions.Count} sound sessions.");
    }

    private async Task<RemoteReply> SonarCommand(RemoteCall call, bool mute)
    {
        var channel = call.GetString("channel", 20);
        if (!SonarClient.Channels.Contains(channel))
        {
            throw new RemoteArgumentException("channel");
        }

        var mix = call.GetOptionalString("mix", 12);
        if (mix is not (null or "monitoring" or "streaming"))
        {
            throw new RemoteArgumentException("mix");
        }

        var muted = mute && call.GetBool("muted");
        var value = mute ? 0 : call.GetInt("value", 0, 100);
        if (_sonar is null)
        {
            return RemoteReply.Fail("no_sonar", 409);
        }

        var ok = mute
            ? await _sonar.SetMuteAsync(channel, mix, muted, call.Cancellation)
            : await _sonar.SetVolumeAsync(channel, mix, value / 100f, call.Cancellation);
        if (!ok)
        {
            return RemoteReply.Fail(_sonar.Problem ?? "no_sonar", _sonar.Problem is null ? 409 : 502);
        }

        await PollSonarAsync();
        return RemoteReply.Ok();
    }

    private async Task<RemoteReply> MediaCommand(RemoteCall call)
    {
        var action = call.GetString("action", 20) switch
        {
            "playPause" => MediaAction.PlayPause,
            "next" => MediaAction.Next,
            "previous" => MediaAction.Previous,
            _ => throw new RemoteArgumentException("action"),
        };

        if (_media is null)
        {
            return RemoteReply.Fail("not_supported", 409);
        }

        return await _media.SendAsync(action) ? RemoteReply.Ok() : RemoteReply.Fail("no_media", 409);
    }

    // ---- Section ----

    /// <summary>
    /// The phone's id for an app: one entry per program (all its processes and outputs together) when the backend
    /// knows the program, else per process. At most 40 characters (the command's limit).
    /// </summary>
    private static string AppKey(SoundSession session) =>
        session.IsSystemSounds ? "system"
        : session.AppId is { Length: > 0 } app ? ("a:" + app)[..Math.Min(40, app.Length + 2)]
        : "p" + session.ProcessId;

    private static int Percent(float level) => (int)Math.Round(Math.Clamp(level, 0f, 1f) * 100);

    private static string KindName(OutputKind kind) => kind switch
    {
        OutputKind.Virtual => "virtual",
        OutputKind.Sonar => "sonar",
        _ => "physical",
    };

    private void Publish()
    {
        var outputs = _backend.Outputs();
        var sessions = _backend.Sessions();
        var sonar = _sonar is null ? null : _sonarState;
        var sonarOutput = SonarOutput(outputs);
        var main = Main(outputs);

        object section;
        lock (_lock)
        {
            section = new
            {
                main = main?.Id,
                outputs = outputs.Select(o => new
                {
                    id = o.Id,
                    name = o.Name,
                    kind = KindName(o.Kind),
                    room = IsRoom(o),
                    roomAuto = !_settings.Room.ContainsKey(o.Id),
                    isDefault = o.IsDefault,
                    volume = Percent(o.Volume),
                    muted = o.Muted,
                }).ToList(),
                playOn = sonar is not null
                    ? new { via = "sonar", output = sonarOutput?.Id }
                    : new { via = "windows", output = outputs.FirstOrDefault(o => o.IsDefault)?.Id },
                apps = sessions
                    .GroupBy(AppKey)
                    .Select(g => new
                    {
                        id = g.Key,
                        name = g.First().AppName,
                        volume = Percent(g.Max(s => s.Volume)),
                        muted = g.All(s => s.Muted),
                        playing = g.Any(s => s.Playing),

                        // Which outputs it plays on (speakers, a Sonar channel, VB-Cable…), playing ones first.
                        outputs = g.OrderByDescending(s => s.Playing)
                            .Select(s => s.OutputId)
                            .Distinct(StringComparer.Ordinal)
                            .ToList(),
                        outputNames = g.OrderByDescending(s => s.Playing)
                            .Select(s => outputs.FirstOrDefault(o => o.Id == s.OutputId)?.Name ?? "?")
                            .Distinct(StringComparer.Ordinal)
                            .ToList(),
                    })
                    .OrderByDescending(a => a.playing)
                    .ThenBy(a => a.id == "system")
                    .ThenBy(a => a.name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList(),
                cap = new { enabled = _settings.CapEnabled, max = _settings.CapPercent, min = SoundSettings.MinCap },
                held = _settings.Hold is not null,
                sonar = sonar is null ? null : new
                {
                    mode = sonar.Streamer ? "streamer" : "classic",
                    output = sonarOutput?.Id,
                    channels = sonar.Channels.Select(c => new
                    {
                        id = c.Id,
                        volume = Percent(c.Volume),
                        muted = c.Muted,
                        streamVolume = c.StreamVolume is { } v ? Percent(v) : (int?)null,
                        streamMuted = c.StreamMuted,
                    }).ToList(),
                },
                sonarProblem = _sonar?.Problem,
                media = _media?.Current() is { } media ? new
                {
                    app = media.App,
                    title = media.Title,
                    artist = media.Artist,
                    playing = media.Playing,
                    canPrevious = media.CanPrevious,
                    canNext = media.CanNext,
                } : null,
            };
        }

        _state.Publish(Section, section);
    }
}
