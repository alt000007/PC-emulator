using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Power;
using PocketPC.Core.Remote.Presets;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Safety;
using PocketPC.Core.Remote.Sound;
using PocketPC.Core.Sunshine;
using PocketPC.TestHost;

namespace PocketPC.Core.Tests;

/// <summary>The PC's real mouse and keyboard, and what simulated input (Sunshine playing the phone's input) holds.</summary>
internal sealed class FakeLocalInput : ILocalInput
{
    public event EventHandler? RealInput;

    public bool Watching { get; private set; }

    /// <summary>Held down by simulated input, e.g. "left button", "Shift".</summary>
    public HashSet<string> SimulatedHeld { get; } = [];

    /// <summary>Held by the person's own hands.</summary>
    public HashSet<string> PhysicallyHeld { get; } = [];

    /// <summary>How long since simulated input last arrived.</summary>
    public TimeSpan Quiet { get; set; }

    public List<string> Released { get; } = [];

    public TimeSpan? SimulatedHeldQuietFor => SimulatedHeld.Count > 0 ? Quiet : null;

    public bool Throw { get; set; }

    public void SetWatching(bool on) => Watching = on;

    /// <summary>The person moves the PC's own mouse. Like the real one, nothing is reported while not watching.</summary>
    public void UseRealMouse()
    {
        if (Watching)
        {
            RealInput?.Invoke(this, EventArgs.Empty);
        }
    }

    public IReadOnlyList<string> ReleaseSimulated()
    {
        if (Throw)
        {
            throw new InvalidOperationException("SendInput failed");
        }

        var released = SimulatedHeld.Except(PhysicallyHeld).ToList();
        SimulatedHeld.Clear();
        Released.AddRange(released);
        return released;
    }

    public IReadOnlyList<string> ReleaseForEmergency()
    {
        if (Throw)
        {
            throw new InvalidOperationException("SendInput failed");
        }

        var released = SimulatedHeld.ToList();
        SimulatedHeld.Clear();
        Released.AddRange(released);
        return released;
    }

    public void Dispose()
    {
    }
}

/// <summary>Records which ways back were used; each can be made to fail or hang.</summary>
internal sealed class FakeSafetyActions : ISafetyActions
{
    public bool PrivacyOn { get; set; }

    public bool ScreenOff { get; set; }

    public bool DisplayDark => PrivacyOn || ScreenOff;

    public List<string> Calls { get; } = [];

    public bool FailStreams { get; set; }

    public bool HangStreams { get; set; }

    public Task<string> RestoreDisplayAsync(string source)
    {
        Calls.Add("display " + source);
        PrivacyOn = false;
        ScreenOff = false;
        return Task.FromResult("screens on");
    }

    public Task<string> RestoreAudioAsync(string source)
    {
        Calls.Add("audio " + source);
        return Task.FromResult("sound free");
    }

    public string StopPower(string source)
    {
        Calls.Add("power " + source);
        return "power stopped";
    }

    public async Task<string> EndStreamsAsync(CancellationToken ct)
    {
        Calls.Add("streams");
        if (FailStreams)
        {
            throw new HttpRequestException("Sunshine isn't running");
        }

        if (HangStreams)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        return "1 stream ended";
    }
}

/// <summary>
/// The ways out of a lockout on the PC side: real local input always wins, nothing stays held when a phone goes away,
/// the emergency stop, "Keep these settings?", safe mode, crash detection, reset, backups and the screens' auto-restore.
/// </summary>
public sealed class SafetyTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 21, 0, 0, TimeSpan.Zero));
    private readonly FakeLocalInput _input = new();
    private readonly FakeSafetyActions _actions = new();
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly DeviceStore _devices;
    private readonly List<string> _notices = [];
    private readonly List<LiveSubscription> _live = [];
    private RemoteControl _remote = null!;
    private SafetyController _safety = null!;

    public SafetyTests()
    {
        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        Create(new SafetyStartup());
    }

    public void Dispose()
    {
        foreach (var live in _live)
        {
            live.Dispose();
        }

        _safety.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Touchpad_open_watches_the_real_mouse_and_real_input_wins()
    {
        Assert.Null(_safety.TouchpadBlocked());
        Assert.False(_input.Watching);

        using (_safety.BeginTouchpad())
        {
            Assert.True(_input.Watching);
            Assert.Equal(1, Section.GetProperty("touchpadOpen").GetInt32());

            _input.UseRealMouse();
            Assert.Equal("local_input", _safety.TouchpadBlocked());

            // The pause ends a few seconds after the person stops.
            _time.Advance(TimeSpan.FromSeconds(SafetySettings.DefaultLocalPauseSeconds + 1));
            Assert.Null(_safety.TouchpadBlocked());
        }

        Assert.False(_input.Watching);
        Assert.Equal(0, Section.GetProperty("touchpadOpen").GetInt32());
    }

    [Fact]
    public async Task Emergency_stop_blocks_the_touchpad_until_phone_input_is_on_again()
    {
        using var touchpad = _safety.BeginTouchpad();
        await _safety.EmergencyStopAsync("hotkey");
        Assert.Equal("phone_input_off", _safety.TouchpadBlocked());

        var on = _safety.Change(new SafetyEdit { PhoneInput = true }, "tray");
        Assert.NotNull(on.Confirmation);
        Assert.Null(_safety.TouchpadBlocked());
    }

    [Fact]
    public void Safe_mode_blocks_the_touchpad()
    {
        _safety.Dispose();
        _remote.Dispose();
        Create(new SafetyStartup { SafeMode = true, SafeModeReason = "test" });
        Assert.Equal("safe_mode", _safety.TouchpadBlocked());
    }

    [Fact]
    public void Risky_actions_without_the_passkey_must_be_kept_and_admin_mode_is_saved()
    {
        Assert.True(Section.GetProperty("riskyNeedsPasskey").GetBoolean());
        var off = _safety.Change(new SafetyEdit { RiskyNeedsPasskey = false }, "tray");
        Assert.Contains("without asking for the passkey", off.Confirmation!.What);
        Assert.False(_safety.Settings.RiskyNeedsPasskey);

        // Nobody keeps it: back on by itself.
        _time.Advance(TimeSpan.FromSeconds(16));
        Assert.True(_safety.Settings.RiskyNeedsPasskey);

        Assert.False(Section.GetProperty("adminMode").GetBoolean());
        _safety.SetRunAsAdmin(true, "tray");
        Assert.True(SafetySettings.Load(_dir.Paths.Safety).RunAsAdmin);
        Assert.True(Section.GetProperty("adminMode").GetBoolean());
        Assert.Contains("input.adminMode | on", Log);
    }

    private string Log => File.Exists(_dir.Paths.CommandLog) ? File.ReadAllText(_dir.Paths.CommandLog) : "";

    private JsonElement Section => _remote.State.Snapshot()[SafetyController.Section];

    private void Create(SafetyStartup startup, SessionMarker? marker = null)
    {
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        _safety = new SafetyController(
            _remote, _dir.Paths.Safety, _actions, startup with { SettingsFolder = _dir.Path }, _input, marker,
            new SettingsBackups(_dir.Paths, time: _time), time: _time);
        _safety.Notice += (_, text) => _notices.Add(text);
    }

    private void Restart(SafetyStartup startup, SessionMarker? marker = null)
    {
        foreach (var live in _live)
        {
            live.Dispose();
        }

        _live.Clear();
        _safety.Dispose();
        _remote.Dispose();
        Create(startup, marker);
    }

    private LiveSubscription Stream(bool overlay = false)
    {
        var live = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: overlay));
        _live.Add(live);
        return live;
    }

    private LiveSubscription RemoteTab()
    {
        var live = _remote.State.Subscribe(_phone);
        _live.Add(live);
        return live;
    }

    private void Leave(LiveSubscription live)
    {
        _live.Remove(live);
        live.Dispose();
    }

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    /// <summary>The restart waits a second (fake time) on a background task, which may start a little later.</summary>
    private async Task AdvanceUntil(Task task)
    {
        for (var i = 0; i < 200 && !task.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await Task.WhenAny(task, Task.Delay(20));
        }

        await task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    // ---- Real local input always wins ----

    [Fact]
    public void Real_mouse_and_keyboard_pause_the_phone_and_let_go_of_what_it_held()
    {
        Stream(overlay: true);
        Assert.True(_input.Watching); // passive Raw Input, only while a phone streams
        _input.SimulatedHeld.Add("left button");

        _input.UseRealMouse();

        Assert.True(Section.GetProperty("localActive").GetBoolean()); // the phone pauses its input
        Assert.Equal(["left button"], _input.Released); // the stuck drag doesn't drag what the person does now
        Assert.Contains("PC (local input) | - | input.release | real mouse/keyboard used: let go of left button", Log);

        // Still using it: the pause goes on. Quiet for 3 s: the phone works again.
        _time.Advance(TimeSpan.FromSeconds(2));
        _input.UseRealMouse();
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(Section.GetProperty("localActive").GetBoolean());
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(Section.GetProperty("localActive").GetBoolean());
    }

    [Fact]
    public void Nothing_is_watched_while_no_phone_streams()
    {
        Assert.False(_input.Watching);
        var tab = RemoteTab(); // the Remote tab isn't streaming
        Assert.False(_input.Watching);
        _input.UseRealMouse();
        Assert.False(Section.GetProperty("localActive").GetBoolean());

        var stream = Stream();
        Assert.True(_input.Watching);
        Leave(stream);
        Assert.False(_input.Watching);
        Leave(tab);
    }

    [Fact]
    public async Task Real_input_winning_can_be_switched_off_but_must_be_kept()
    {
        Stream();
        var reply = await Run("input.set", new { localInputWins = false });
        Assert.True(reply.IsOk);
        var id = reply.Result!.Value.GetProperty("confirmId").GetString()!;
        Assert.True((await Run("confirm.keep", new { id })).IsOk);

        _input.SimulatedHeld.Add("left button");
        _input.UseRealMouse();
        Assert.False(Section.GetProperty("localActive").GetBoolean());
        Assert.Empty(_input.Released);
    }

    // ---- Nothing stays held when the phone goes away ----

    [Fact]
    public void A_phone_that_disconnects_sleeps_or_is_killed_leaves_nothing_held()
    {
        var stream = Stream(overlay: true);
        _input.SimulatedHeld.UnionWith(["left button", "Ctrl"]);
        _input.PhysicallyHeld.Add("Ctrl"); // the person's own hand: never let go of

        Leave(stream); // the stream's safety link drops the moment the phone goes

        Assert.Equal(["left button"], _input.Released);
        Assert.False(_input.Watching);
        Assert.Equal(0, Section.GetProperty("streaming").GetInt32());
        Assert.Contains("phone stopped streaming: let go of left button", Log);
    }

    [Fact]
    public void Held_input_with_nothing_sent_for_a_while_is_let_go_of_on_the_PC_too()
    {
        Stream();
        _input.SimulatedHeld.Add("left button");

        // The phone lets go after 5 s; the PC is the backstop 2 s later.
        _input.Quiet = TimeSpan.FromSeconds(6);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(_input.Released);

        _input.Quiet = TimeSpan.FromSeconds(7);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["left button"], _input.Released);
        Assert.Contains("nothing sent for 7 s: let go of left button", Log);
    }

    // ---- Emergency stop ----

    [Fact]
    public async Task Emergency_stop_lets_go_switches_phone_input_off_and_restores_everything()
    {
        Stream(overlay: true);
        _input.SimulatedHeld.Add("left button");
        _actions.PrivacyOn = true;

        var summary = await _safety.EmergencyStopAsync("hotkey");

        Assert.Equal(["left button"], _input.Released);
        Assert.Equal(["streams", "display hotkey", "audio hotkey", "power hotkey"], _actions.Calls);
        Assert.False(_actions.PrivacyOn);
        var section = Section;
        Assert.False(section.GetProperty("phoneInput").GetBoolean());
        Assert.False(section.GetProperty("overlayAllowed").GetBoolean());
        Assert.Contains("Ctrl+Alt+Shift+P", section.GetProperty("notice").GetString());
        Assert.False(string.IsNullOrEmpty(section.GetProperty("noticeId").GetString()));
        Assert.Contains("PC (hotkey) | - | emergency.stop | let go of left button; phone input off; 1 stream ended; screens on", Log);
        Assert.Contains("1 stream ended", summary);
        Assert.Single(_notices);

        // It stays off after a restart, until turned on again.
        Restart(new SafetyStartup());
        Assert.False(Section.GetProperty("phoneInput").GetBoolean());
    }

    [Fact]
    public async Task Emergency_stop_works_in_every_state()
    {
        // Nothing going on: it still runs every step.
        await _safety.EmergencyStopAsync("tray");
        Assert.Equal(4, _actions.Calls.Count);

        // Safe mode.
        Restart(new SafetyStartup { SafeMode = true, SafeModeReason = "--safe-mode" });
        _actions.Calls.Clear();
        await _safety.EmergencyStopAsync("hotkey");
        Assert.Equal(4, _actions.Calls.Count);

        // A step that fails (Sunshine not running) or sending input that fails doesn't stop the others.
        _actions.Calls.Clear();
        _actions.FailStreams = true;
        _input.Throw = true;
        _actions.PrivacyOn = true;
        var summary = await _safety.EmergencyStopAsync("hotkey");
        Assert.Contains("streams: failed", summary);
        Assert.False(_actions.PrivacyOn);
        Assert.Contains("power hotkey", _actions.Calls);

        // Pressed again while it runs: once is enough.
        _actions.FailStreams = false;
        _input.Throw = false;
        _actions.HangStreams = true;
        var first = _safety.EmergencyStopAsync("hotkey");
        Assert.Equal("already stopping", await _safety.EmergencyStopAsync("hotkey"));
        _actions.HangStreams = false;
        Assert.False(first.IsCompleted); // gives up on Sunshine after a while; the screens don't wait for it
    }

    [Fact]
    public async Task Emergency_stop_undoes_a_change_waiting_to_be_kept()
    {
        await _safety.EmergencyStopAsync("hotkey");
        var reply = await Run("input.set", new { phoneInput = true, overlayAllowed = true });
        Assert.True(Section.GetProperty("phoneInput").GetBoolean());
        Assert.Single(Section.GetProperty("pending").EnumerateArray());

        await _safety.EmergencyStopAsync("hotkey");

        Assert.Empty(Section.GetProperty("pending").EnumerateArray());
        Assert.False(Section.GetProperty("phoneInput").GetBoolean());
        Assert.False((await Run("confirm.keep", new { id = reply.Result!.Value.GetProperty("confirmId").GetString() })).IsOk);
    }

    [Fact]
    public async Task Emergency_stop_restores_screens_sound_and_power_through_the_real_controllers()
    {
        var monitors = new FakeDisplays();
        monitors.Monitors.Add(new MonitorScan
        {
            Id = "hdmi",
            Name = "Dell P2422H",
            Primary = true,
            Width = 1920,
            Height = 1080,
            Connection = "HDMI",
            Ddc = true,
            Brightness = new VcpReading(70, 100),
            Contrast = new VcpReading(75, 100),
            PowerOffValue = MccsCapabilities.PowerStandby,
            PoweredOn = true,
        });
        var soundBackend = new FakeSoundBackend();
        soundBackend.Add(new SoundOutput("speakers", "Speakers (Realtek)", OutputKind.Physical, true, 0.6f, false));
        var power = new FakePowerBackend();
        var sunshine = new SimulatedSunshine();
        sunshine.AddClient(new SunshineClient("Pixel", "uuid-pixel", Enabled: true));
        sunshine.AddClient(new SunshineClient("Old tablet", "uuid-tablet", Enabled: false));

        using var remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        using var display = new DisplayController(monitors, remote, writeGap: TimeSpan.FromMilliseconds(2));
        using var sound = new SoundController(soundBackend, null, null, remote, _dir.Paths.Sound);
        using var privacy = new PrivacyController(display, new FakePrivacyBackend(), remote, _dir.Paths.Privacy, sound: sound);
        using var powerController = new PowerController(power, remote, _dir.Paths.Power);
        var actions = new CompanionSafetyActions(privacy, display, sound, powerController, sunshine, _dir.Paths.SunshineReenable);
        using var safety = new SafetyController(remote, _dir.Paths.Safety, actions);

        await display.StartAsync();
        await privacy.SettleAsync();
        await remote.Commands.ExecuteAsync(_phone, null, "sound.setCap", JsonSerializer.SerializeToElement(new { enabled = true, max = 10 }), default);
        Assert.True((await privacy.SetAsync(true, "Pixel")).Changed);
        powerController.SetKeepAwake(true, null);
        Assert.True(powerController.Start(PowerAction.Shutdown, 60, "Pixel"));
        Assert.True(actions.DisplayDark);

        var summary = await safety.EmergencyStopAsync("hotkey");

        Assert.False(privacy.IsOn);
        Assert.Equal(MccsCapabilities.PowerOn, monitors.Value("hdmi", MccsCapabilities.PowerMode));
        Assert.Equal(70u, monitors.Value("hdmi", MccsCapabilities.Brightness));
        Assert.False(sound.Holding);
        Assert.False(soundBackend.Output("speakers").Muted);
        Assert.False(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_dir.Paths.Sound)).GetProperty("capEnabled").GetBoolean());
        Assert.False(power.KeepAwake);
        Assert.Null(powerController.Pending);
        Assert.False(actions.DisplayDark);

        // The stream was ended (Sunshine lets go of what the phone held) and the phone may stream again.
        Assert.Equal(["uuid-pixel:off", "uuid-pixel:on"], sunshine.EnableCalls);
        Assert.True(sunshine.Clients.Single(c => c.Uuid == "uuid-pixel").Enabled);
        Assert.False(sunshine.Clients.Single(c => c.Uuid == "uuid-tablet").Enabled); // was off; stays off
        Assert.False(File.Exists(_dir.Paths.SunshineReenable));
        Assert.Contains("1 stream ended", summary);
        Assert.Contains("privacy mode off", summary);
        Assert.Contains("volume cap off", summary);
        Assert.Contains("keep-awake off", summary);
        Assert.Contains("shutdown countdown cancelled", summary);
    }

    [Fact]
    public async Task Emergency_stop_turns_on_a_screen_a_phone_switched_off()
    {
        var monitors = new FakeDisplays();
        monitors.Monitors.Add(new MonitorScan
        {
            Id = "hdmi", Name = "Dell", Primary = true, Width = 1920, Height = 1080, Connection = "HDMI", Ddc = true,
            PowerOffValue = MccsCapabilities.PowerStandby, PoweredOn = true,
        });
        using var remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        using var display = new DisplayController(monitors, remote, writeGap: TimeSpan.FromMilliseconds(2));
        await display.StartAsync();
        Assert.True((await remote.Commands.ExecuteAsync(_phone, null, "display.setPower",
            JsonSerializer.SerializeToElement(new { monitor = "hdmi", on = false }), default)).IsOk);
        await display.FlushAsync();
        var actions = new CompanionSafetyActions(null, display, null, null, null);
        Assert.True(actions.DisplayDark);

        Assert.Equal("1 screen on", await actions.RestoreDisplayAsync("hotkey"));
        Assert.Equal(MccsCapabilities.PowerOn, monitors.Value("hdmi", MccsCapabilities.PowerMode));
        Assert.False(actions.DisplayDark);
    }

    // ---- Keep these settings? ----

    [Fact]
    public async Task A_riskier_setting_goes_back_by_itself_unless_kept_within_15_seconds()
    {
        await _safety.EmergencyStopAsync("hotkey"); // phone input and the on-screen controller off
        _notices.Clear();

        var reply = await Run("input.set", new { phoneInput = true, overlayAllowed = true });
        Assert.True(reply.IsOk);
        Assert.Equal(15, reply.Result!.Value.GetProperty("seconds").GetInt32());
        Assert.True(Section.GetProperty("phoneInput").GetBoolean()); // in effect at once
        Assert.True(Section.GetProperty("overlayAllowed").GetBoolean());
        Assert.Equal(15, Section.GetProperty("pending")[0].GetProperty("seconds").GetInt32());

        _time.Advance(TimeSpan.FromSeconds(14));
        Assert.True(Section.GetProperty("phoneInput").GetBoolean());
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(Section.GetProperty("phoneInput").GetBoolean());
        Assert.False(Section.GetProperty("overlayAllowed").GetBoolean());
        Assert.Empty(Section.GetProperty("pending").EnumerateArray());
        Assert.Contains("PC (automatic) | - | confirm.revert | phone input on, on-screen controller allowed (by Pixel): not kept in time, undone", Log);
        Assert.Single(_notices);

        // Saved that way too.
        Restart(new SafetyStartup());
        Assert.False(Section.GetProperty("phoneInput").GetBoolean());
    }

    [Fact]
    public async Task Keeping_in_time_keeps_it_and_reverting_undoes_it_at_once()
    {
        await _safety.EmergencyStopAsync("hotkey");
        var kept = await Run("input.set", new { phoneInput = true });
        Assert.True((await Run("confirm.keep", new { id = kept.Result!.Value.GetProperty("confirmId").GetString() })).IsOk);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(Section.GetProperty("phoneInput").GetBoolean());

        var undone = await Run("input.set", new { displayAutoRestoreMinutes = 0 });
        Assert.Equal(0, _safety.Settings.DisplayAutoRestoreMinutes);
        Assert.True((await Run("confirm.revert", new { id = undone.Result!.Value.GetProperty("confirmId").GetString() })).IsOk);
        Assert.Equal(60, Section.GetProperty("displayAutoRestoreMinutes").GetInt32());
        Assert.False((await Run("confirm.keep", new { id = "nope" })).IsOk);
    }

    [Fact]
    public async Task Safer_changes_need_no_confirmation()
    {
        var reply = await Run("input.set", new { phoneInput = false, idleReleaseSeconds = 2, displayAutoRestoreMinutes = 15 });
        Assert.True(reply.IsOk);
        Assert.False(reply.Result!.Value.TryGetProperty("confirmId", out _));
        Assert.Empty(_safety.PendingConfirmations);
        Assert.Equal(2, Section.GetProperty("idleReleaseSeconds").GetInt32());

        Assert.Equal("invalid_args", (await Run("input.set", new { displayAutoRestoreMinutes = 2 })).Error);
        Assert.Equal("invalid_args", (await Run("input.set", new { idleReleaseSeconds = 3600 })).Error);
    }

    [Fact]
    public void Changes_from_the_tray_are_confirmed_the_same_way_and_logged()
    {
        _safety.Change(new SafetyEdit { PhoneInput = false }, "tray");
        var result = _safety.Change(new SafetyEdit { PhoneInput = true }, "tray");
        Assert.NotNull(result.Confirmation);
        Assert.Contains("PC (tray) | - | input.set | phoneInput=true", Log);
        _time.Advance(KeepConfirmations.Window);
        Assert.False(_safety.Settings.PhoneInput);
    }

    [Fact]
    public async Task Quitting_with_a_change_still_waiting_undoes_it()
    {
        await _safety.EmergencyStopAsync("hotkey");
        await Run("input.set", new { phoneInput = true });
        Restart(new SafetyStartup());
        Assert.False(Section.GetProperty("phoneInput").GetBoolean());
    }

    // ---- Safe mode and crash detection ----

    [Fact]
    public async Task Safe_mode_starts_with_phone_input_and_the_on_screen_controller_off()
    {
        Restart(new SafetyStartup { SafeMode = true, SafeModeReason = "Shift was held" });

        var section = Section;
        Assert.True(section.GetProperty("safeMode").GetBoolean());
        Assert.False(section.GetProperty("phoneInput").GetBoolean());
        Assert.False(section.GetProperty("overlayAllowed").GetBoolean());
        Assert.Equal("safe-mode", section.GetProperty("noticeId").GetString());
        Assert.Contains(_safety.StartupNotices, n => n.StartsWith("Safe mode (Shift was held)", StringComparison.Ordinal));
        Assert.True(_safety.Settings.PhoneInput); // your settings are kept, just not applied

        var reply = await Run("input.set", new { phoneInput = true });
        Assert.Equal("safe_mode", reply.Error);
        Assert.Contains("PC (start) | - | safety.safeMode | Shift was held", Log);

        Restart(new SafetyStartup());
        Assert.True(Section.GetProperty("phoneInput").GetBoolean());
    }

    [Fact]
    public void Killed_while_the_on_screen_controller_was_in_use_it_starts_off_and_says_why()
    {
        var marker = SessionMarker.Begin(_dir.Paths.Session, _time);
        Restart(new SafetyStartup(), marker);
        Stream(overlay: true); // a phone streams with its on-screen controller
        Assert.True(marker.Overlay);

        // PocketPC is killed here: nothing marks the session as ended. Next start:
        var next = SessionMarker.Begin(_dir.Paths.Session, _time);
        Assert.NotNull(next.Previous);
        Assert.True(next.Previous!.Overlay);
        Restart(new SafetyStartup { UncleanExit = next.Previous }, next);

        var section = Section;
        Assert.False(section.GetProperty("overlayAllowed").GetBoolean());
        Assert.True(section.GetProperty("phoneInput").GetBoolean());
        Assert.Contains("stopped unexpectedly", section.GetProperty("notice").GetString());
        Assert.Contains(_safety.StartupNotices, n => n.Contains("on-screen controller is off", StringComparison.Ordinal));
        Assert.Contains("PC (start) | - | safety.uncleanExit | on-screen controller switched off", Log);
    }

    [Fact]
    public void A_normal_exit_is_not_a_crash()
    {
        var marker = SessionMarker.Begin(_dir.Paths.Session, _time);
        marker.Update(streaming: true, overlay: true, privacyOn: false);
        marker.End();
        Assert.Null(SessionMarker.Begin(_dir.Paths.Session, _time).Previous);
    }

    [Fact]
    public void A_crash_without_the_on_screen_controller_still_starts_safely_and_says_so()
    {
        var marker = SessionMarker.Begin(_dir.Paths.Session, _time);
        marker.Update(streaming: false, overlay: false, privacyOn: true);
        var next = SessionMarker.Begin(_dir.Paths.Session, _time);
        Assert.True(next.Previous!.PrivacyOn);
        Restart(new SafetyStartup { UncleanExit = next.Previous });
        Assert.True(Section.GetProperty("overlayAllowed").GetBoolean());
        Assert.Contains(_safety.StartupNotices, n => n.Contains("didn't close normally", StringComparison.Ordinal));
    }

    [Fact]
    public void A_damaged_session_marker_counts_as_a_crash_and_a_damaged_safety_file_gives_the_safe_defaults()
    {
        File.WriteAllText(_dir.Paths.Session, "{\"running\": tr");
        Assert.NotNull(SessionMarker.Begin(_dir.Paths.Session, _time).Previous);

        File.WriteAllText(_dir.Paths.Safety, "{\"phoneInput\": false, \"idleReleaseSeconds\": 99999, ");
        var loaded = SafetySettings.Load(_dir.Paths.Safety);
        Assert.NotNull(loaded.LoadError);
        Assert.True(loaded.LocalInputWins);
        Assert.Equal(5, loaded.IdleReleaseSeconds);
        Assert.True(File.Exists(_dir.Paths.Safety + ".bad"));

        File.WriteAllText(_dir.Paths.Safety, "{\"localPauseSeconds\": 0, \"idleReleaseSeconds\": 99999, \"displayAutoRestoreMinutes\": 1}");
        loaded = SafetySettings.Load(_dir.Paths.Safety);
        Assert.Equal(1, loaded.LocalPauseSeconds);
        Assert.Equal(60, loaded.IdleReleaseSeconds);
        Assert.Equal(5, loaded.DisplayAutoRestoreMinutes);
    }

    [Fact]
    public async Task After_a_crash_privacy_mode_brings_the_screens_back_instead_of_hiding_them_again()
    {
        var monitors = new FakeDisplays();
        monitors.Monitors.Add(new MonitorScan
        {
            Id = "hdmi", Name = "Dell", Primary = true, Width = 1920, Height = 1080, Connection = "HDMI", Ddc = true,
            Brightness = new VcpReading(70, 100), Contrast = new VcpReading(75, 100),
            PowerOffValue = MccsCapabilities.PowerStandby, PoweredOn = true,
        });
        var backend = new FakePrivacyBackend();
        using (var remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog)))
        using (var display = new DisplayController(monitors, remote, writeGap: TimeSpan.FromMilliseconds(2)))
        using (var privacy = new PrivacyController(display, backend, remote, _dir.Paths.Privacy))
        {
            await display.StartAsync();
            await privacy.SettleAsync();
            Assert.True((await privacy.SetAsync(true, "Pixel")).Changed);
            await display.FlushAsync();
            Assert.Equal(MccsCapabilities.PowerStandby, monitors.Value("hdmi", MccsCapabilities.PowerMode));
        }

        // Killed here. The next start knows it (session marker) and restores.
        using var remote2 = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        using var display2 = new DisplayController(monitors, remote2, writeGap: TimeSpan.FromMilliseconds(2));
        var backend2 = new FakePrivacyBackend(); // a new process: no cover windows or power request of the old one
        using var privacy2 = new PrivacyController(display2, backend2, remote2, _dir.Paths.Privacy, restoreOnStart: "last run crashed");
        Assert.False(backend2.Active); // not re-applied
        await display2.StartAsync();
        await Eventually(() => !privacy2.IsOn);
        await display2.FlushAsync();
        Assert.Equal(MccsCapabilities.PowerOn, monitors.Value("hdmi", MccsCapabilities.PowerMode));
        // The log line is written after the screens come back, so wait for it rather than reading at once.
        await Eventually(() => LogContains("PC (start) | - | privacy.off | last run crashed; screens restored"));
    }

    private bool LogContains(string text)
    {
        try
        {
            return File.Exists(_dir.Paths.CommandLog) && File.ReadAllText(_dir.Paths.CommandLog).Contains(text, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false; // being written right now
        }
    }

    [Fact]
    public async Task Safe_mode_starts_keep_awake_off_and_leaves_schedules_unarmed()
    {
        var backend = new FakePowerBackend();
        using (var remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog)))
        using (var power = new PowerController(backend, remote, _dir.Paths.Power))
        {
            power.SetKeepAwake(true, null);
        }

        // A new process: Windows dropped the old one's power request.
        var backend2 = new FakePowerBackend();
        using var remote2 = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        using var power2 = new PowerController(backend2, remote2, _dir.Paths.Power, restoreKeepAwake: false);
        Assert.False(power2.KeepAwake);
        Assert.False(backend2.KeepAwake);

        // A schedule due in a minute doesn't run in safe mode.
        using var presets = new PresetController(remote2, _dir.Paths.Presets, time: _time, armSchedules: false);
        var applied = new List<string>();
        remote2.Commands.Register("privacy.set", call =>
        {
            applied.Add("privacy");
            return Task.FromResult(RemoteReply.Ok());
        });
        Assert.True((await remote2.Commands.ExecuteAsync(_phone, null, "presets.setSchedule", JsonSerializer.SerializeToElement(new
        {
            preset = "away",
            time = "21:01",
            days = new[] { 0, 1, 2, 3, 4, 5, 6 },
            enabled = true,
        }), default)).IsOk);
        _time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50);
        Assert.Empty(applied);
    }

    // ---- Screens come back by themselves ----

    [Fact]
    public void Screens_a_phone_left_dark_come_back_after_the_set_time()
    {
        var tab = RemoteTab();
        _actions.PrivacyOn = true;
        Leave(tab); // the phone goes away with the screens dark

        Assert.NotNull(Section.GetProperty("autoRestoreAt").GetString());
        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.True(_actions.PrivacyOn);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.False(_actions.PrivacyOn);
        Assert.Equal(["display auto-restore"], _actions.Calls);
        Assert.Contains("PC (automatic) | - | display.autoRestore | no phone for 60 min: screens on", Log);
        Assert.Contains(_notices, n => n.StartsWith("No phone for 60 minutes", StringComparison.Ordinal));
    }

    [Fact]
    public void A_phone_coming_back_or_never_cancels_the_auto_restore()
    {
        _actions.PrivacyOn = true;
        Leave(RemoteTab());
        _time.Advance(TimeSpan.FromMinutes(30));
        var back = RemoteTab(); // the phone is back
        _time.Advance(TimeSpan.FromHours(2));
        Assert.True(_actions.PrivacyOn);

        // "Never": nothing comes back by itself (after keeping the change).
        var result = _safety.Change(new SafetyEdit { DisplayAutoRestoreMinutes = 0 }, "tray");
        _safety.Keep(result.Confirmation!.Id);
        Leave(back);
        _time.Advance(TimeSpan.FromDays(1));
        Assert.True(_actions.PrivacyOn);
        Assert.Empty(_actions.Calls);
    }

    [Fact]
    public void Screens_darkened_with_no_phone_connected_are_left_alone()
    {
        // Auto-Away or a schedule hid the screens while no phone was connected: that's on purpose.
        _actions.PrivacyOn = true;
        _time.Advance(TimeSpan.FromHours(3));
        Assert.True(_actions.PrivacyOn);
        Assert.Equal(JsonValueKind.Null, Section.GetProperty("autoRestoreAt").ValueKind);
    }

    // ---- Reset and backups ----

    [Fact]
    public async Task Reset_input_settings_from_the_phone_goes_back_to_the_safe_defaults_at_once()
    {
        await Run("input.set", new { phoneInput = false, idleReleaseSeconds = 2 });
        await _safety.EmergencyStopAsync("hotkey");

        var reply = await Run("settings.reset", new { scope = "input" });

        Assert.True(reply.IsOk);
        Assert.False(reply.Result!.Value.GetProperty("restart").GetBoolean());
        var section = Section;
        Assert.True(section.GetProperty("phoneInput").GetBoolean());
        Assert.True(section.GetProperty("overlayAllowed").GetBoolean());
        Assert.True(section.GetProperty("localInputWins").GetBoolean());
        Assert.Equal(5, section.GetProperty("idleReleaseSeconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, section.GetProperty("notice").ValueKind);
        Assert.Contains("Pixel [01234567] | - | settings.reset {\"scope\":\"input\"} | ok", Log);
        Assert.Contains(_safety.Backups!.List(), b => b.Reason == "before input reset");
    }

    [Fact]
    public async Task Reset_everything_from_the_tray_restarts_and_keeps_pairing()
    {
        var restarted = new TaskCompletionSource();
        Restart(new SafetyStartup { Paths = _dir.Paths, Restart = () => { restarted.TrySetResult(); return Task.CompletedTask; } });
        var settings = CompanionSettings.LoadOrCreate(_dir.Paths.Settings);
        File.WriteAllText(_dir.Paths.Sound, "{\"capEnabled\": true, \"capPercent\": 5}");
        File.WriteAllText(_dir.Paths.ServerCertificate, "key");
        _actions.PrivacyOn = true;

        Assert.True(await _safety.ResetAsync(ResetScope.Everything, forgetPairing: false, "tray"));
        Assert.Contains("PC (tray) | - | settings.reset | everything, pairing kept", Log);
        Assert.False(_actions.PrivacyOn); // screens restored while the values to restore are still known
        await AdvanceUntil(restarted.Task);

        // The fresh start applies it before loading anything.
        var message = PendingSettingsChange.ApplyAtStartup(_dir.Paths, new SettingsBackups(_dir.Paths, time: _time));
        Assert.Equal("All settings were reset; pairing was kept (asked by tray).", message);
        Assert.False(File.Exists(_dir.Paths.Sound));
        Assert.False(File.Exists(_dir.Paths.PendingChange));
        Assert.Single(_devices.All);
        Assert.True(File.Exists(_dir.Paths.ServerCertificate));
        Assert.Equal(settings.PcId, CompanionSettings.LoadOrCreate(_dir.Paths.Settings).PcId);
        Assert.Null(PendingSettingsChange.ApplyAtStartup(_dir.Paths, new SettingsBackups(_dir.Paths))); // once only
    }

    [Fact]
    public async Task Reset_everything_from_the_phone_can_also_forget_pairing()
    {
        var forgotten = false;
        var restarted = new TaskCompletionSource();
        Restart(new SafetyStartup
        {
            Paths = _dir.Paths,
            Restart = () => { restarted.TrySetResult(); return Task.CompletedTask; },
            ForgetAllPhones = () => { forgotten = true; return Task.CompletedTask; },
        });
        var oldId = CompanionSettings.LoadOrCreate(_dir.Paths.Settings).PcId;
        File.WriteAllText(_dir.Paths.ServerCertificate, "key");

        var reply = await Run("settings.reset", new { scope = "everything", forgetPairing = true });
        Assert.True(reply.Result!.Value.GetProperty("restart").GetBoolean());
        await AdvanceUntil(restarted.Task);
        Assert.True(forgotten); // after the phone got its answer

        PendingSettingsChange.ApplyAtStartup(_dir.Paths, new SettingsBackups(_dir.Paths, time: _time));
        Assert.False(File.Exists(_dir.Paths.Devices));
        Assert.False(File.Exists(_dir.Paths.ServerCertificate));
        Assert.NotEqual(oldId, CompanionSettings.LoadOrCreate(_dir.Paths.Settings).PcId);
    }

    [Fact]
    public async Task Without_a_restart_the_files_are_reset_in_place()
    {
        Restart(new SafetyStartup { Paths = _dir.Paths });
        await Run("input.set", new { idleReleaseSeconds = 2 });
        File.WriteAllText(_dir.Paths.Power, "{\"keepAwake\": true}");

        var reply = await Run("settings.reset", new { scope = "everything" });

        Assert.False(reply.Result!.Value.GetProperty("restart").GetBoolean());
        Assert.False(File.Exists(_dir.Paths.Power));
        Assert.Equal(5, Section.GetProperty("idleReleaseSeconds").GetInt32());
        Assert.Contains(_notices, n => n.StartsWith("All settings were reset", StringComparison.Ordinal));
    }

    [Fact]
    public void Backups_keep_the_last_five_skip_duplicates_and_restore_settings_but_never_a_running_state()
    {
        var backups = new SettingsBackups(_dir.Paths, time: _time);
        Assert.Null(backups.Create("start")); // nothing to back up yet

        CompanionSettings.LoadOrCreate(_dir.Paths.Settings);
        var pcId = CompanionSettings.LoadOrCreate(_dir.Paths.Settings).PcId;
        File.WriteAllText(_dir.Paths.Privacy, "{\"muteSound\": false, \"active\": {\"since\": \"2026-12-01T10:00:00Z\"}}");
        File.WriteAllText(_dir.Paths.Sound, "{\"capEnabled\": true, \"capPercent\": 30, \"hold\": {}}");
        File.WriteAllText(_dir.Paths.Power, "{\"keepAwake\": true}");
        var first = backups.Create("start")!;
        Assert.Null(backups.Create("start")); // same files: not taken again

        for (var i = 0; i < 6; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            File.WriteAllText(_dir.Paths.Sound, $"{{\"capEnabled\": false, \"capPercent\": {40 + i}}}");
            backups.Create("start");
        }

        var list = backups.List();
        Assert.Equal(5, list.Count);
        Assert.DoesNotContain(list, b => b.Id == first.Id); // the oldest went

        // Restore the oldest kept one; settings come back, running state doesn't, and the PC keeps its identity.
        File.WriteAllText(_dir.Paths.Privacy, "{\"muteSound\": true}");
        File.WriteAllText(_dir.Paths.Settings, File.ReadAllText(_dir.Paths.Settings).Replace(pcId, "changedid0000000", StringComparison.Ordinal));
        var oldest = list[^1];
        Assert.True(backups.Restore(oldest.Id));
        var privacy = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_dir.Paths.Privacy));
        Assert.False(privacy.GetProperty("muteSound").GetBoolean());
        Assert.False(privacy.TryGetProperty("active", out _));
        Assert.False(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_dir.Paths.Power)).TryGetProperty("keepAwake", out _));
        Assert.Equal("changedid0000000", CompanionSettings.LoadOrCreate(_dir.Paths.Settings).PcId);
        Assert.Contains(backups.List(), b => b.Reason == "before restoring " + oldest.Id);

        // Ids from a phone are checked: no paths.
        Assert.False(backups.Restore("..\\..\\Windows"));
        Assert.False(SettingsBackups.IsValidId("../x"));
    }

    [Fact]
    public async Task Restoring_a_backup_from_the_phone_restarts_PocketPC_and_an_unknown_one_is_refused()
    {
        var restarted = new TaskCompletionSource();
        Restart(new SafetyStartup { Paths = _dir.Paths, Restart = () => { restarted.TrySetResult(); return Task.CompletedTask; } });
        File.WriteAllText(_dir.Paths.Sound, "{\"capEnabled\": true, \"capPercent\": 30}");
        var backup = _safety.Backups!.Create("start")!;

        var list = await Run("settings.backups", new { });
        Assert.Equal(backup.Id, list.Result!.Value.GetProperty("backups")[0].GetProperty("id").GetString());
        Assert.Equal(_dir.Path, list.Result!.Value.GetProperty("folder").GetString());

        Assert.Equal("unknown_backup", (await Run("settings.restore", new { id = "20200101-000000-000" })).Error);
        Assert.Equal("invalid_args", (await Run("settings.restore", new { id = "../../evil" })).Error);

        var reply = await Run("settings.restore", new { id = backup.Id });
        Assert.True(reply.Result!.Value.GetProperty("restart").GetBoolean());
        await AdvanceUntil(restarted.Task);
        Assert.True(File.Exists(_dir.Paths.PendingChange));
    }

    // ---- Ending streams through Sunshine ----

    [Fact]
    public async Task Ending_streams_on_an_older_Sunshine_closes_the_running_app()
    {
        var sunshine = new SimulatedSunshine { SupportsClientUpdate = false };
        sunshine.AddClient(new SunshineClient("Pixel", "uuid-pixel", Enabled: true));
        Assert.Contains("running app closed", await SunshineStreams.EndAllAsync(sunshine, _dir.Paths.SunshineReenable));
        Assert.Equal(1, sunshine.CloseRunningAppCalls);
    }

    [Fact]
    public async Task Clients_left_disabled_by_an_interrupted_stop_are_enabled_again_at_the_next_start()
    {
        var sunshine = new SimulatedSunshine();
        sunshine.AddClient(new SunshineClient("Pixel", "uuid-pixel", Enabled: false)); // PocketPC stopped mid-way
        File.WriteAllText(_dir.Paths.SunshineReenable, "[\"uuid-pixel\"]");

        Assert.Equal(1, await SunshineStreams.RecoverAsync(sunshine, _dir.Paths.SunshineReenable));
        Assert.True(sunshine.Clients.Single().Enabled);
        Assert.False(File.Exists(_dir.Paths.SunshineReenable));
    }

    // ---- The live connection says what a phone is doing ----

    [Fact]
    public void Streaming_phones_and_their_on_screen_controllers_are_counted()
    {
        var tab = RemoteTab();
        var plain = Stream();
        var overlay = Stream(overlay: true);
        Assert.Equal(3, _remote.State.ListenerCount);
        Assert.Equal(2, _remote.State.StreamingCount);
        Assert.Equal(1, _remote.State.OverlayCount);
        Assert.Equal(1, Section.GetProperty("overlayInUse").GetInt32());
        Leave(overlay);
        Leave(plain);
        Leave(tab);
        Assert.Equal(0, _remote.State.StreamingCount);
    }
}
