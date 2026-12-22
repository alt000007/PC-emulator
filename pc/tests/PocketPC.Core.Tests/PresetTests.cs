using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Power;
using PocketPC.Core.Remote.Presets;

namespace PocketPC.Core.Tests;

public sealed class PresetTests : IDisposable
{
    private static readonly string[] Handled =
    [
        "privacy.set", "sound.setCap", "sound.setVolume", "power.keepAwake", "power.nightLight", "power.doNotDisturb",
        "display.setBrightness",
    ];

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 22, 0, 0, TimeSpan.Zero));
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly DeviceStore _devices;
    private RemoteControl _remote = null!;
    private PresetController _presets = null!;

    /// <summary>What the preset ran: action, args, and who it ran as.</summary>
    private readonly List<(string Action, JsonElement Args, string By)> _ran = [];

    /// <summary>Replies other than ok, by action (and monitor for brightness).</summary>
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);

    public PresetTests()
    {
        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        Create();
    }

    public void Dispose()
    {
        _presets.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private void Create()
    {
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        foreach (var action in Handled)
        {
            _remote.Commands.Register(action, call =>
            {
                lock (_ran)
                {
                    _ran.Add((call.Action, call.Args.Clone(), call.Device.Name));
                }

                var key = call.Action + (call.Args.TryGetProperty("monitor", out var m) ? " " + m.GetString() : "");
                return Task.FromResult(_errors.TryGetValue(key, out var error) ? RemoteReply.Fail(error, 409) : RemoteReply.Ok());
            });
        }

        _presets = new PresetController(_remote, _dir.Paths.Presets, time: _time);
    }

    private void Restart()
    {
        _presets.Dispose();
        _remote.Dispose();
        Create();
    }

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    private JsonElement Section => _remote.State.Snapshot()[PresetController.Section];

    private string Log => File.ReadAllText(_dir.Paths.CommandLog);

    private List<string> Actions() => _ran.Select(r => r.Action + (r.Args.TryGetProperty("on", out var on) ? " " + on.GetBoolean().ToString().ToLowerInvariant() : "")).ToList();

    private JsonElement Preset(string id) => Section.GetProperty("presets").EnumerateArray().Single(p => p.GetProperty("id").GetString() == id);

    private JsonElement Schedule(string id) => Section.GetProperty("schedules").EnumerateArray().Single(s => s.GetProperty("id").GetString() == id);

    private async Task<string> AddSchedule(string preset, string time, int[] days, bool enabled = true)
    {
        var reply = await Run("presets.setSchedule", new { preset, time, days, enabled });
        Assert.True(reply.IsOk, reply.Error);
        return reply.Result!.Value.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Away_caps_the_sound_keeps_the_PC_awake_and_turns_privacy_on_last()
    {
        var reply = await Run("presets.apply", new { preset = "away" });
        Assert.True(reply.IsOk);
        Assert.Equal(["sound.setCap", "power.keepAwake true", "privacy.set true"], Actions());
        Assert.Equal(20, _ran[0].Args.GetProperty("max").GetInt32());
        Assert.All(_ran, r => Assert.Equal("Pixel, Away preset", r.By)); // privacy mode shows "On since … (Pixel, Away preset)"

        var last = Section.GetProperty("last");
        Assert.Equal("away", last.GetProperty("preset").GetString());
        Assert.Equal(0, last.GetProperty("skipped").GetArrayLength());
        Assert.Contains("| presets.apply {\"preset\":\"away\"} | ok |", Log);
    }

    [Fact]
    public async Task Normal_turns_privacy_off_first_and_reports_what_it_could_not_apply()
    {
        await Run("presets.update", new { preset = "normal", settings = new { privacy = false, brightness = 70, volume = 35, nightLight = false } });
        _errors["display.setBrightness all"] = "no_ddc";

        var reply = await Run("presets.apply", new { preset = "normal" });
        Assert.True(reply.IsOk);
        Assert.Equal(["privacy.set false", "sound.setVolume", "power.nightLight false", "display.setBrightness"], Actions());
        Assert.Equal("brightness: no_ddc", Assert.Single(reply.Result!.Value.GetProperty("skipped").EnumerateArray()).GetString());
        Assert.Equal("brightness: no_ddc", Section.GetProperty("last").GetProperty("skipped")[0].GetString());
        Assert.Contains("ok: skipped brightness: no_ddc", Log);
    }

    [Fact]
    public async Task Night_while_privacy_mode_is_on_skips_brightness_but_applies_the_rest()
    {
        _errors["display.setBrightness all"] = "privacy_on";
        var reply = await Run("presets.apply", new { preset = "night" });
        Assert.Equal(["sound.setCap", "power.nightLight true", "display.setBrightness"], Actions());
        Assert.Equal(30, _ran[0].Args.GetProperty("max").GetInt32());
        Assert.Equal(30, _ran[2].Args.GetProperty("value").GetInt32());
        Assert.Equal("brightness: privacy_on", reply.Result!.Value.GetProperty("skipped")[0].GetString());
    }

    [Fact]
    public async Task Presets_can_be_edited_reset_and_survive_a_restart()
    {
        Assert.True(Preset("away").GetProperty("isDefault").GetBoolean());
        var reply = await Run("presets.update", new
        {
            preset = "away",
            settings = new { privacy = true, cap = true, capMax = 10, doNotDisturb = true, monitors = new Dictionary<string, int> { ["m1"] = 0 } },
        });
        Assert.True(reply.IsOk, reply.Error);
        Assert.False(Preset("away").GetProperty("isDefault").GetBoolean());
        Assert.Equal(10, Preset("away").GetProperty("settings").GetProperty("capMax").GetInt32());

        Assert.Equal("invalid_args", (await Run("presets.update", new { preset = "away", settings = new { capMax = 2 } })).Error);
        Assert.Equal("invalid_args", (await Run("presets.update", new { preset = "away", settings = new { privacy = "yes" } })).Error);
        Assert.Equal("invalid_args", (await Run("presets.update", new { preset = "party", settings = new { } })).Error);
        Assert.Equal("invalid_args", (await Run("presets.apply", new { preset = "party" })).Error);

        Restart();
        var settings = Preset("away").GetProperty("settings");
        Assert.True(settings.GetProperty("doNotDisturb").GetBoolean());
        Assert.Equal(0, settings.GetProperty("monitors").GetProperty("m1").GetInt32());
        Assert.False(settings.TryGetProperty("keepAwake", out _)); // left alone: not in the preset any more

        await Run("presets.reset", new { preset = "away" });
        Assert.True(Preset("away").GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task Save_current_as_Normal_reads_what_the_PC_shows_and_refuses_while_privacy_hides_it()
    {
        _remote.State.Publish("privacy", new { on = true });
        Assert.Equal("privacy_on", (await Run("presets.saveNormal", new { })).Error);

        _remote.State.Publish("privacy", new { on = false });
        _remote.State.Publish("display", new
        {
            monitors = new object[]
            {
                new { id = "m1", brightness = 65 },
                new { id = "m2", brightness = (int?)null }, // no DDC/CI
            },
        });
        _remote.State.Publish("sound", new
        {
            main = "spk",
            outputs = new[] { new { id = "hp", volume = 90 }, new { id = "spk", volume = 33 } },
            cap = new { enabled = true, max = 45 },
        });
        _remote.State.Publish("power", new { keepAwake = new { on = false }, nightLight = (bool?)null, doNotDisturb = true });

        Assert.True((await Run("presets.saveNormal", new { })).IsOk);
        var normal = Preset("normal").GetProperty("settings");
        Assert.False(normal.GetProperty("privacy").GetBoolean());
        Assert.Equal(65, normal.GetProperty("monitors").GetProperty("m1").GetInt32());
        Assert.False(normal.GetProperty("monitors").TryGetProperty("m2", out _));
        Assert.Equal(33, normal.GetProperty("volume").GetInt32());
        Assert.True(normal.GetProperty("cap").GetBoolean());
        Assert.Equal(45, normal.GetProperty("capMax").GetInt32());
        Assert.False(normal.GetProperty("keepAwake").GetBoolean());
        Assert.False(normal.TryGetProperty("nightLight", out _)); // this Windows has none: left alone
        Assert.True(normal.GetProperty("doNotDisturb").GetBoolean());

        _ran.Clear();
        await Run("presets.apply", new { preset = "normal" });
        Assert.Contains(_ran, r => r.Action == "display.setBrightness" && r.Args.GetProperty("monitor").GetString() == "m1" && r.Args.GetProperty("value").GetInt32() == 65);
    }

    [Fact]
    public async Task Schedules_start_off_and_run_on_time_on_their_days()
    {
        // Shipped switched off: nothing runs.
        Assert.False(Schedule("night").GetProperty("enabled").GetBoolean());
        _time.Advance(TimeSpan.FromDays(2));
        Assert.Empty(_ran);

        // Now Saturday 2026-12-05 22:00 UTC. Night at 23:00 on weekdays only, Away at 22:30 on Saturdays.
        var weekdays = await AddSchedule("night", "23:00", [1, 2, 3, 4, 5]);
        var saturday = await AddSchedule("away", "22:30", [6]);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 23, 0, 0, TimeSpan.Zero), Schedule(weekdays).GetProperty("next").GetDateTimeOffset());

        _time.Advance(TimeSpan.FromMinutes(30));
        await _presets.SchedulesDone;
        Assert.Equal("privacy.set true", Actions()[^1]);
        Assert.Equal("schedule 22:30, Away preset", _ran[^1].By);
        Assert.Contains("PC (schedule) | - | presets.apply away | ok", Log);

        _ran.Clear();
        _time.Advance(TimeSpan.FromMinutes(30)); // Saturday 23:00: not a weekday
        Assert.Empty(_ran);
        _time.Advance(TimeSpan.FromHours(48)); // Monday 23:00
        await _presets.SchedulesDone;
        Assert.Contains("power.nightLight true", Actions());
        Assert.Equal("night", Section.GetProperty("last").GetProperty("preset").GetString());
    }

    [Fact]
    public async Task A_schedule_the_PC_slept_through_is_skipped_not_run_late()
    {
        await AddSchedule("night", "23:00", [0, 1, 2, 3, 4, 5, 6]);
        _time.Advance(TimeSpan.FromHours(5)); // asleep from 22:00 to 03:00
        await _presets.SchedulesDone;
        Assert.Empty(_ran);
        Assert.Contains("presets.apply night | skipped: 23:00 passed while the PC was asleep or busy", Log);

        _time.Advance(TimeSpan.FromHours(20)); // the next night, on time
        await _presets.SchedulesDone;
        Assert.NotEmpty(_ran);
    }

    [Fact]
    public async Task Schedules_can_be_changed_deleted_and_survive_a_restart()
    {
        var id = await AddSchedule("night", "23:00", [0, 1, 2, 3, 4, 5, 6]);
        Assert.Equal("invalid_args", (await Run("presets.setSchedule", new { preset = "night", time = "25:00", days = new[] { 1 }, enabled = true })).Error);
        Assert.Equal("invalid_args", (await Run("presets.setSchedule", new { preset = "night", time = "23:00", days = new[] { 7 }, enabled = true })).Error);
        Assert.Equal("unknown_schedule", (await Run("presets.setSchedule", new { id = "nope", preset = "night", time = "23:00", days = new[] { 1 }, enabled = true })).Error);

        Assert.True((await Run("presets.setSchedule", new { id, preset = "normal", time = "07:15", days = new[] { 4 }, enabled = true })).IsOk);
        Restart();
        Assert.Equal("normal", Schedule(id).GetProperty("preset").GetString());
        Assert.Equal("07:15", Schedule(id).GetProperty("time").GetString());
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 7, 15, 0, TimeSpan.Zero), Schedule(id).GetProperty("next").GetDateTimeOffset());

        Assert.True((await Run("presets.deleteSchedule", new { id })).IsOk);
        Assert.Equal("unknown_schedule", (await Run("presets.deleteSchedule", new { id })).Error);
        _time.Advance(TimeSpan.FromDays(8));
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task Schedules_follow_the_PCs_clock_changes()
    {
        var id = await AddSchedule("night", "23:00", [0, 1, 2, 3, 4, 5, 6]);
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2"));
        _presets.Rearm(); // Windows reported the time zone change
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 23, 0, 0, TimeSpan.FromHours(2)), Schedule(id).GetProperty("next").GetDateTimeOffset());
        Assert.Equal("+02:00", Schedule(id).GetProperty("next").GetString()![^6..]);
    }

    [Fact]
    public void Daylight_saving_changes_run_a_skipped_time_an_hour_later_and_a_repeated_time_once()
    {
        // Central Europe: clocks go 02:00 → 03:00 on the last Sunday of March, 03:00 → 02:00 on the last Sunday of October.
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("CET test", TimeSpan.FromHours(1), "CET", "CET", "CEST", [rule]);
        var schedule = new PresetSchedule { Preset = "night", Time = "02:30", Days = [0] };

        var spring = PresetController.NextRun(schedule, new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero), zone);
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero), spring); // 03:30 summer time

        var autumn = PresetController.NextRun(schedule, new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero), zone);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), autumn); // the first 02:30
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.Zero),
            PresetController.NextRun(schedule, autumn!.Value, zone)); // not again an hour later

        Assert.Null(PresetController.NextRun(new PresetSchedule { Time = "02:30", Days = [] }, DateTimeOffset.UnixEpoch, zone));
    }

    [Fact]
    public async Task Auto_Away_from_the_phone_is_named_as_such()
    {
        var reply = await Run("presets.apply", new { preset = "away", auto = true });
        Assert.True(reply.IsOk);
        Assert.Equal("Pixel, auto-Away", _ran[^1].By);
        Assert.Contains("| presets.apply {\"preset\":\"away\",\"auto\":true} | ok: auto |", Log);
        Assert.Equal("Pixel, auto-Away", Section.GetProperty("last").GetProperty("by").GetString());
    }

    [Fact]
    public async Task Presets_drive_the_real_controllers_and_name_what_is_missing()
    {
        using var dir = new TempDir();
        var devices = new DeviceStore(dir.Paths.Devices);
        devices.Add(_phone);
        using var remote = new RemoteControl(devices, new CommandLog(dir.Paths.CommandLog), time: _time);
        var backend = new FakePowerBackend();
        using var power = new PowerController(backend, remote, dir.Paths.Power, time: _time);
        using var presets = new PresetController(remote, dir.Paths.Presets, time: _time);

        var skipped = await presets.ApplyAsync("away", "test");
        Assert.True(backend.KeepAwake);
        Assert.True(remote.State.Snapshot()["power"].GetProperty("keepAwake").GetProperty("on").GetBoolean());
        Assert.Equal(["cap: unknown_action", "privacy: unknown_action"], skipped); // no sound or privacy here

        await presets.ApplyAsync("normal", "test");
        Assert.False(backend.KeepAwake);
        Assert.Empty(backend.Executed); // presets never sleep, restart or shut down
    }

    [Fact]
    public async Task The_tray_can_apply_a_preset_too()
    {
        await _presets.ApplyFromPcAsync("night", "tray");
        Assert.Equal("PC (tray), Night preset", _ran[0].By);
        Assert.Contains("PC (tray) | - | presets.apply night | ok", Log);
    }

    [Fact]
    public void A_broken_presets_file_falls_back_to_the_defaults()
    {
        _presets.Dispose();
        File.WriteAllText(_dir.Paths.Presets, "{ \"presets\": { \"away\": { \"capMax\": 999, \"privacy\": true } }, \"schedules\": [ { \"id\": \"x\", \"preset\": \"party\", \"time\": \"23:00\" } ] }");
        Restart();
        var away = Preset("away").GetProperty("settings");
        Assert.True(away.GetProperty("privacy").GetBoolean());
        Assert.False(away.TryGetProperty("capMax", out _));
        Assert.Equal(0, Section.GetProperty("schedules").GetArrayLength());
        Assert.True(Preset("night").GetProperty("isDefault").GetBoolean());

        File.WriteAllText(_dir.Paths.Presets, "not json");
        Restart();
        Assert.Equal(2, Section.GetProperty("schedules").GetArrayLength());
    }
}
