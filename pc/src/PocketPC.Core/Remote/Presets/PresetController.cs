using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;

namespace PocketPC.Core.Remote.Presets;

/// <summary>
/// Presets and schedules in the Remote tab: <b>Away</b>, <b>Night</b> and <b>Normal</b>, applied from the phone, by a
/// schedule on the PC (so they work with the phone off), or by the phone's auto-Away. Publishes the <c>presets</c>
/// section and handles <c>presets.*</c> commands.
/// <list type="bullet">
/// <item>A preset runs the same commands the phone would send (privacy mode, cap, volume, keep awake, night light,
/// Do Not Disturb, brightness), so every rule still applies: brightness waits while privacy mode is on, the cap limits
/// the volume, and so on. What couldn't be applied is reported, the rest still is.</item>
/// <item>Power actions (sleep, shut down…) are never part of a preset: they stop background work.</item>
/// <item>Schedules run on one PC timer for the next one due. A schedule that comes due more than
/// <see cref="MissedAfter"/> late (the PC was asleep) is skipped and logged, not run late.</item>
/// </list>
/// </summary>
public sealed class PresetController : IDisposable
{
    public const string Section = "presets";

    /// <summary>A schedule this late (the PC slept through it) is skipped.</summary>
    public static readonly TimeSpan MissedAfter = TimeSpan.FromMinutes(2);

    private readonly RemoteStateHub _state;
    private readonly RemoteCommandRouter _commands;
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly object _publishLock = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly PresetStore _store;
    private readonly Dictionary<string, DateTimeOffset> _due = new(StringComparer.Ordinal);
    private ITimer? _timer;
    private string? _applying;
    private bool _disposed;
    private Task _scheduled = Task.CompletedTask;
    private readonly bool _armSchedules;

    /// <param name="armSchedules">False in safe mode: schedules are kept but don't run until PocketPC starts normally.</param>
    public PresetController(RemoteControl remote, string path, ILogger? logger = null, TimeProvider? time = null, bool armSchedules = true)
    {
        _armSchedules = armSchedules;
        _state = remote.State;
        _commands = remote.Commands;
        _path = path;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _store = PresetStore.Load(path);
        if (_store.LoadError is not null)
        {
            _logger.LogWarning("presets.json couldn't be read ({Error}); starting with the default presets", _store.LoadError);
        }

        _commands.Register("presets.apply", ApplyCommand);
        _commands.Register("presets.update", call => Task.FromResult(UpdateCommand(call)));
        _commands.Register("presets.reset", call => Task.FromResult(ResetCommand(call)));
        _commands.Register("presets.saveNormal", call => Task.FromResult(SaveNormalCommand()));
        _commands.Register("presets.setSchedule", call => Task.FromResult(SetScheduleCommand(call)));
        _commands.Register("presets.deleteSchedule", call => Task.FromResult(DeleteScheduleCommand(call)));

        lock (_lock)
        {
            Arm();
        }

        Publish();
    }

    /// <summary>The settings a preset applies (a copy).</summary>
    public PresetSettings Get(string preset)
    {
        lock (_lock)
        {
            return JsonSerializer.Deserialize<PresetSettings>(JsonSerializer.Serialize(_store.Get(preset), PresetStore.Compact), PresetStore.Compact)!;
        }
    }

    /// <summary>
    /// Applies a preset as <paramref name="by"/> (shown as who started privacy mode, and in the log).
    /// Returns what couldn't be applied, as "what: error".
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(string preset, string by, CancellationToken ct = default)
    {
        if (!PresetStore.Ids.Contains(preset))
        {
            throw new ArgumentException($"Unknown preset '{preset}'", nameof(preset));
        }

        await _applyGate.WaitAsync(ct);
        try
        {
            var settings = Get(preset);
            lock (_lock)
            {
                _applying = preset;
            }

            Publish();
            var who = new PairedDevice
            {
                Id = "preset-" + preset,
                Name = by,
                CertificateFingerprint = "",
                PairedAt = _time.GetUtcNow(),
            };

            var skipped = new List<string>();
            async Task Run(string what, string action, object args)
            {
                var reply = await _commands.RunLocalAsync(who, action, args, ct);
                if (!reply.IsOk)
                {
                    skipped.Add($"{what}: {reply.Error}");
                }
            }

            // Privacy mode off first, so the screens and sound are back before anything else changes them; on last,
            // so it saves (and later restores) the values this preset set.
            if (settings.Privacy == false)
            {
                await Run("privacy", "privacy.set", new { on = false });
            }

            if (settings.Cap is { } cap)
            {
                await Run("cap", "sound.setCap", settings.CapMax is { } max ? new { enabled = cap, max } : new { enabled = cap, max = (int?)null });
            }

            if (settings.Volume is { } volume)
            {
                await Run("volume", "sound.setVolume", new { output = "main", value = volume });
            }

            if (settings.KeepAwake is { } awake)
            {
                await Run("keepAwake", "power.keepAwake", new { on = awake });
            }

            if (settings.NightLight is { } night)
            {
                await Run("nightLight", "power.nightLight", new { on = night });
            }

            if (settings.DoNotDisturb is { } quiet)
            {
                await Run("doNotDisturb", "power.doNotDisturb", new { on = quiet });
            }

            if (settings.Brightness is { } brightness)
            {
                await Run("brightness", "display.setBrightness", new { monitor = "all", value = brightness });
            }

            foreach (var (monitor, value) in settings.Monitors ?? [])
            {
                await Run("brightness " + monitor, "display.setBrightness", new { monitor, value });
            }

            if (settings.Privacy == true)
            {
                await Run("privacy", "privacy.set", new { on = true });
            }

            lock (_lock)
            {
                _store.Last = new AppliedPreset { Preset = preset, At = _time.GetLocalNow(), By = by, Skipped = skipped };
                Save();
            }

            _logger.LogInformation("Preset {Preset} applied by {By}{Skipped}", preset, by, skipped.Count > 0 ? " (skipped: " + string.Join(", ", skipped) + ")" : "");
            return skipped;
        }
        finally
        {
            lock (_lock)
            {
                _applying = null;
            }

            _applyGate.Release();
            Publish();
        }
    }

    /// <summary>Applies a preset from the PC itself (tray menu); written to the command log.</summary>
    public async Task ApplyFromPcAsync(string preset, string source)
    {
        var skipped = await ApplyAsync(preset, $"PC ({source}), {Title(preset)} preset");
        _commands.LogLocal(source, "presets.apply " + preset, skipped.Count == 0 ? "ok" : "ok: skipped " + string.Join(", ", skipped));
    }

    /// <summary>Re-plans the schedules: call when the PC's clock or time zone changed, or it woke from sleep.</summary>
    public void Rearm()
    {
        lock (_lock)
        {
            Arm();
        }

        Publish();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>Completes when the presets started by schedules so far are applied (for tests).</summary>
    internal Task SchedulesDone
    {
        get
        {
            lock (_lock)
            {
                return _scheduled;
            }
        }
    }

    // ---- Schedules ----

    /// <summary>The next time <paramref name="schedule"/> runs after <paramref name="now"/>, in the PC's time zone.</summary>
    public static DateTimeOffset? NextRun(PresetSchedule schedule, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (schedule.Days.Count == 0)
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(now, zone);
        for (var day = 0; day <= 7; day++)
        {
            var date = local.Date.AddDays(day);
            if (!schedule.Days.Contains((int)date.DayOfWeek))
            {
                continue;
            }

            var wall = DateTime.SpecifyKind(date + schedule.TimeOfDay, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall))
            {
                wall = wall.AddHours(1); // skipped by the clock change in spring: run when the clock reaches it
            }

            // Repeated in autumn: the first time round.
            var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
            var at = new DateTimeOffset(wall, offset);
            if (at > now)
            {
                return at;
            }
        }

        return null;
    }

    /// <summary>Plans the timer for the next schedule due (call with the lock held).</summary>
    private void Arm()
    {
        _timer?.Dispose();
        _timer = null;
        _due.Clear();
        if (_disposed || !_armSchedules)
        {
            return;
        }

        var now = _time.GetUtcNow();
        foreach (var schedule in _store.Schedules.Where(s => s.Enabled))
        {
            if (NextRun(schedule, now, _time.LocalTimeZone) is { } next)
            {
                _due[schedule.Id] = next;
            }
        }

        if (_due.Count > 0)
        {
            var first = _due.Values.Min();
            var wait = first - now;
            _timer = _time.CreateTimer(_ => OnTimer(), null, wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimer()
    {
        var run = new List<(PresetSchedule Schedule, DateTimeOffset Due)>();
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            foreach (var (id, due) in _due)
            {
                if (due <= now && _store.Schedules.FirstOrDefault(s => s.Id == id && s.Enabled) is { } schedule)
                {
                    run.Add((schedule, due));
                }
            }

            Arm();
        }

        foreach (var (schedule, due) in run.OrderBy(r => r.Due))
        {
            var name = Title(schedule.Preset);
            if (now - due > MissedAfter)
            {
                _commands.LogLocal("schedule", "presets.apply " + schedule.Preset, $"skipped: {schedule.Time} passed while the PC was asleep or busy");
                continue;
            }

            var task = RunScheduleAsync(schedule.Preset, $"schedule {schedule.Time}, {name} preset");
            lock (_lock)
            {
                _scheduled = Task.WhenAll(_scheduled, task);
            }
        }

        Publish();
    }

    private async Task RunScheduleAsync(string preset, string by)
    {
        try
        {
            var skipped = await ApplyAsync(preset, by);
            _commands.LogLocal("schedule", "presets.apply " + preset, skipped.Count == 0 ? "ok" : "ok: skipped " + string.Join(", ", skipped));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Scheduled preset {Preset} failed", preset);
            _commands.LogLocal("schedule", "presets.apply " + preset, "failed: " + e.Message);
        }
    }

    // ---- Commands ----

    private static string Title(string preset) => preset switch
    {
        PresetStore.Away => "Away",
        PresetStore.Night => "Night",
        _ => "Normal",
    };

    private static string PresetArg(RemoteCall call) =>
        call.GetString("preset", 20) is var preset && PresetStore.Ids.Contains(preset)
            ? preset
            : throw new RemoteArgumentException("preset");

    private async Task<RemoteReply> ApplyCommand(RemoteCall call)
    {
        var preset = PresetArg(call);
        var auto = call.Has("auto") && call.GetBool("auto");
        var by = auto ? $"{call.Device.Name}, auto-{Title(preset)}" : $"{call.Device.Name}, {Title(preset)} preset";
        // Not cancelled if the phone disconnects meanwhile: a preset half applied would be worse.
        var skipped = await ApplyAsync(preset, by);
        return RemoteReply.Ok(new { skipped })
            .WithLogNote(skipped.Count > 0 ? "skipped " + string.Join(", ", skipped) : auto ? "auto" : null);
    }

    private RemoteReply UpdateCommand(RemoteCall call)
    {
        var preset = PresetArg(call);
        if (!call.Args.TryGetProperty("settings", out var raw) || raw.ValueKind != JsonValueKind.Object)
        {
            throw new RemoteArgumentException("settings");
        }

        var s = call with { Args = raw };
        Dictionary<string, int>? monitors = null;
        if (s.Has("monitors"))
        {
            if (raw.GetProperty("monitors").ValueKind != JsonValueKind.Object)
            {
                throw new RemoteArgumentException("monitors");
            }

            monitors = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var monitor in raw.GetProperty("monitors").EnumerateObject())
            {
                if (monitor.Name.Length is 0 or > 64 || monitor.Value.ValueKind != JsonValueKind.Number
                    || !monitor.Value.TryGetInt32(out var value) || value is < 0 or > 100 || monitors.Count >= PresetStore.MaxMonitors)
                {
                    throw new RemoteArgumentException("monitors");
                }

                monitors[monitor.Name] = value;
            }
        }

        var settings = new PresetSettings
        {
            Privacy = s.Has("privacy") ? s.GetBool("privacy") : null,
            Brightness = s.GetOptionalInt("brightness", 0, 100),
            Monitors = monitors is { Count: > 0 } ? monitors : null,
            Volume = s.GetOptionalInt("volume", 0, 100),
            Cap = s.Has("cap") ? s.GetBool("cap") : null,
            CapMax = s.GetOptionalInt("capMax", Sound.SoundSettings.MinCap, 100),
            KeepAwake = s.Has("keepAwake") ? s.GetBool("keepAwake") : null,
            NightLight = s.Has("nightLight") ? s.GetBool("nightLight") : null,
            DoNotDisturb = s.Has("doNotDisturb") ? s.GetBool("doNotDisturb") : null,
        };

        lock (_lock)
        {
            _store.Presets[preset] = settings;
            Save();
        }

        Publish();
        return RemoteReply.Ok();
    }

    private RemoteReply ResetCommand(RemoteCall call)
    {
        var preset = PresetArg(call);
        lock (_lock)
        {
            _store.Presets[preset] = PresetSettings.Default(preset);
            Save();
        }

        Publish();
        return RemoteReply.Ok();
    }

    /// <summary>Normal becomes what the PC is set to now: brightness per monitor, volume, cap, keep awake, night light, DND.</summary>
    private RemoteReply SaveNormalCommand()
    {
        var sections = _state.Snapshot();
        if (sections.TryGetValue("privacy", out var privacy) && privacy.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True)
        {
            // The screens and sound are hidden: those aren't your usual values.
            return RemoteReply.Fail("privacy_on", 409);
        }

        var settings = new PresetSettings { Privacy = false };
        if (sections.TryGetValue("display", out var display) && display.TryGetProperty("monitors", out var monitors) && monitors.ValueKind == JsonValueKind.Array)
        {
            var values = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var monitor in monitors.EnumerateArray())
            {
                if (monitor.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    && monitor.TryGetProperty("brightness", out var brightness) && brightness.ValueKind == JsonValueKind.Number
                    && values.Count < PresetStore.MaxMonitors)
                {
                    values[id.GetString()!] = brightness.GetInt32();
                }
            }

            settings.Monitors = values.Count > 0 ? values : null;
        }

        if (sections.TryGetValue("sound", out var sound))
        {
            if (sound.TryGetProperty("cap", out var cap) && cap.ValueKind == JsonValueKind.Object)
            {
                settings.Cap = cap.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True;
                settings.CapMax = cap.TryGetProperty("max", out var max) && max.ValueKind == JsonValueKind.Number ? max.GetInt32() : null;
            }

            if (sound.TryGetProperty("main", out var main) && main.ValueKind == JsonValueKind.String
                && sound.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array)
            {
                foreach (var output in outputs.EnumerateArray())
                {
                    if (output.TryGetProperty("id", out var id) && id.GetString() == main.GetString()
                        && output.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Number)
                    {
                        settings.Volume = volume.GetInt32();
                    }
                }
            }
        }

        if (sections.TryGetValue("power", out var power))
        {
            settings.KeepAwake = power.TryGetProperty("keepAwake", out var awake) && awake.TryGetProperty("on", out var awakeOn)
                ? awakeOn.ValueKind == JsonValueKind.True
                : null;
            settings.NightLight = Flag(power, "nightLight");
            settings.DoNotDisturb = Flag(power, "doNotDisturb");
        }

        lock (_lock)
        {
            _store.Presets[PresetStore.Normal] = settings.Sanitized();
            Save();
        }

        Publish();
        return RemoteReply.Ok();

        static bool? Flag(JsonElement section, string name) =>
            section.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
    }

    private RemoteReply SetScheduleCommand(RemoteCall call)
    {
        var preset = PresetArg(call);
        var time = call.GetString("time", 5);
        if (!PresetSchedule.TryParseTime(time, out _))
        {
            throw new RemoteArgumentException("time");
        }

        if (!call.Args.TryGetProperty("days", out var daysRaw) || daysRaw.ValueKind != JsonValueKind.Array)
        {
            throw new RemoteArgumentException("days");
        }

        var days = new List<int>();
        foreach (var day in daysRaw.EnumerateArray())
        {
            if (day.ValueKind != JsonValueKind.Number || !day.TryGetInt32(out var d) || d is < 0 or > 6)
            {
                throw new RemoteArgumentException("days");
            }

            days.Add(d);
        }

        var enabled = call.GetBool("enabled");
        var id = call.GetOptionalString("id", 32);
        lock (_lock)
        {
            var schedule = id is null ? null : _store.Schedules.FirstOrDefault(s => s.Id == id);
            if (id is not null && schedule is null)
            {
                return RemoteReply.Fail("unknown_schedule", 404);
            }

            if (schedule is null)
            {
                if (_store.Schedules.Count >= PresetStore.MaxSchedules)
                {
                    return RemoteReply.Fail("too_many_schedules", 409);
                }

                schedule = new PresetSchedule { Id = Convert.ToHexString(Guid.NewGuid().ToByteArray()[..5]).ToLowerInvariant() };
                _store.Schedules.Add(schedule);
            }

            schedule.Preset = preset;
            schedule.Time = time;
            schedule.Days = days.Distinct().Order().ToList();
            schedule.Enabled = enabled;
            Save();
            Arm();
            id = schedule.Id;
        }

        Publish();
        return RemoteReply.Ok(new { id });
    }

    private RemoteReply DeleteScheduleCommand(RemoteCall call)
    {
        var id = call.GetString("id", 32);
        lock (_lock)
        {
            if (_store.Schedules.RemoveAll(s => s.Id == id) == 0)
            {
                return RemoteReply.Fail("unknown_schedule", 404);
            }

            Save();
            Arm();
        }

        Publish();
        return RemoteReply.Ok();
    }

    private void Save()
    {
        try
        {
            _store.Save(_path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(e, "Couldn't save presets.json");
        }
    }

    // ---- Section ----

    private void Publish()
    {
        lock (_publishLock)
        {
            PublishLocked();
        }
    }

    private void PublishLocked()
    {
        object section;
        lock (_lock)
        {
            var offset = _time.GetLocalNow().Offset;
            section = new
            {
                presets = PresetStore.Ids.Select(id => new
                {
                    id,
                    settings = JsonSerializer.SerializeToElement(_store.Get(id), PresetStore.Compact),
                    isDefault = _store.Get(id).SameAs(PresetSettings.Default(id)),
                }),
                schedules = _store.Schedules.Select(s => new
                {
                    s.Id,
                    s.Preset,
                    s.Time,
                    s.Days,
                    s.Enabled,
                    next = _due.TryGetValue(s.Id, out var next) ? next.ToOffset(TimeZoneInfo.ConvertTime(next, _time.LocalTimeZone).Offset) : (DateTimeOffset?)null,
                }),
                last = _store.Last is { } last ? new { last.Preset, at = last.At.ToOffset(offset), last.By, last.Skipped } : null,
                applying = _applying,
                maxSchedules = PresetStore.MaxSchedules,
            };
        }

        _state.Publish(Section, section);
    }
}
