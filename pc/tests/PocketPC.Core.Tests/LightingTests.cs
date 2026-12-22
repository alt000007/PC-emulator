using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Core.Tests;

/// <summary>RGB off: the lighting apps together, and as a privacy-mode option.</summary>
public sealed class LightingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeLightingApp _steelSeries = new("SteelSeries GG");
    private readonly FakeLightingApp _logitech = new("Logitech G HUB");
    private readonly FakeLightingApp _notInstalled = new("Corsair iCUE") { Installed = false };
    private readonly FakeDisplays _monitors = new();
    private readonly FakePrivacyBackend _backend = new();
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly DeviceStore _devices;
    private RoomLighting _lighting = null!;
    private RemoteControl _remote = null!;
    private DisplayController _display = null!;
    private PrivacyController _privacy = null!;

    public LightingTests()
    {
        _monitors.Monitors.Add(new MonitorScan
        {
            Id = "msi",
            Name = "MSI MAG 242F",
            Primary = true,
            Width = 1920,
            Height = 1080,
            Connection = "HDMI",
            Ddc = false,
            NoDdcReason = "no_handle",
        });
        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        Create();
    }

    public void Dispose()
    {
        DisposeControllers();
        _dir.Dispose();
    }

    private void Create()
    {
        _lighting = new RoomLighting([_steelSeries, _notInstalled, _logitech], time: _time);
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        _display = new DisplayController(_monitors, _remote, writeGap: TimeSpan.FromMilliseconds(2));
        _privacy = new PrivacyController(_display, _backend, _remote, _dir.Paths.Privacy, time: _time, lighting: _lighting);
    }

    private void DisposeControllers()
    {
        _privacy.Dispose();
        _display.Dispose();
        _remote.Dispose();
        _lighting.Dispose();
    }

    private async Task StartAsync()
    {
        await _display.StartAsync();
        await _privacy.SettleAsync();
    }

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    private JsonElement Section => _remote.State.Snapshot()[PrivacyController.Section];

    private static List<string?> Names(JsonElement array) => array.EnumerateArray().Select(a => a.GetString()).ToList();

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task Holding_switches_every_installed_app_off_and_keeps_it_off()
    {
        Assert.Equal(["SteelSeries GG", "Logitech G HUB"], _lighting.Apps);

        await _lighting.HoldOffAsync();
        Assert.True(_lighting.Holding);
        Assert.Equal(1, _steelSeries.Offs);
        Assert.Equal(1, _logitech.Offs);
        Assert.Equal(0, _notInstalled.Offs);
        Assert.Empty(_lighting.Failed);

        // Lighting APIs give the lighting back when they stop hearing from us: it's switched off again every few seconds.
        _time.Advance(RoomLighting.KeepAliveInterval);
        await WaitUntil(() => _steelSeries.Offs == 2 && _logitech.Offs == 2);

        await _lighting.ReleaseAsync();
        Assert.False(_lighting.Holding);
        Assert.Equal(1, _steelSeries.Releases);
        Assert.Equal(1, _logitech.Releases);
        Assert.Equal(0, _notInstalled.Releases);

        // Nothing runs after the release.
        _time.Advance(RoomLighting.KeepAliveInterval * 3);
        await Task.Delay(50);
        Assert.Equal(2, _steelSeries.Offs);

        await _lighting.ReleaseAsync(); // twice is harmless
        Assert.Equal(1, _steelSeries.Releases);
    }

    [Fact]
    public async Task One_app_failing_never_stops_the_others_and_a_late_start_is_picked_up()
    {
        _steelSeries.Answer = false; // GG isn't running yet
        _logitech.Throws = true;     // G HUB's SDK is broken
        var changes = 0;
        _lighting.Changed += (_, _) => Interlocked.Increment(ref changes);

        await _lighting.HoldOffAsync();
        Assert.Equal(["SteelSeries GG", "Logitech G HUB"], _lighting.Failed);
        Assert.Equal(1, changes);

        // GG starts: the next keep-alive round switches it off and says so.
        _steelSeries.Answer = true;
        _time.Advance(RoomLighting.KeepAliveInterval);
        await WaitUntil(() => _lighting.Failed.Count == 1);
        Assert.Equal(["Logitech G HUB"], _lighting.Failed);
        Assert.Equal(2, changes);

        // Both are handed back, even the one that failed halfway.
        await _lighting.ReleaseAsync();
        Assert.Equal(1, _steelSeries.Releases);
        Assert.Equal(1, _logitech.Releases);
        Assert.Empty(_lighting.Failed);
    }

    [Fact]
    public async Task Privacy_mode_leaves_the_lighting_alone_by_default()
    {
        await StartAsync();
        Assert.Equal(["SteelSeries GG", "Logitech G HUB"], Names(Section.GetProperty("lightsApps")));
        Assert.False(Section.GetProperty("lightsOff").GetBoolean());

        await _privacy.SetAsync(true, "Pixel");
        Assert.False(_lighting.Holding);
        Assert.Equal(0, _steelSeries.Offs);
        Assert.False(Section.GetProperty("lightsHeld").GetBoolean());
        await _privacy.SetAsync(false, "Pixel");
        Assert.Equal(0, _steelSeries.Releases);
    }

    [Fact]
    public async Task Lights_off_option_goes_with_privacy_mode_and_survives_a_restart()
    {
        await StartAsync();
        Assert.True((await Run("privacy.setOptions", new { lightsOff = true })).IsOk);
        Assert.True(Section.GetProperty("lightsOff").GetBoolean());
        Assert.Equal(0, _steelSeries.Offs); // only an option until privacy mode is on

        await _privacy.SetAsync(true, "Pixel");
        Assert.True(_lighting.Holding);
        Assert.Equal(1, _steelSeries.Offs);
        Assert.True(Section.GetProperty("lightsHeld").GetBoolean());
        Assert.Empty(Names(Section.GetProperty("lightsFailed")));

        // PocketPC restarts while privacy mode is on: the lighting apps took the lighting back; it goes off again.
        DisposeControllers();
        Create();
        await StartAsync();
        Assert.True(_lighting.Holding);
        Assert.Equal(2, _steelSeries.Offs);
        Assert.True(Section.GetProperty("lightsHeld").GetBoolean());

        await _privacy.SetAsync(false, "Pixel");
        Assert.False(_lighting.Holding);
        Assert.Equal(1, _steelSeries.Releases);
        Assert.False(Section.GetProperty("lightsHeld").GetBoolean());
        Assert.True(Section.GetProperty("lightsOff").GetBoolean()); // the option stays
    }

    [Fact]
    public async Task Emergency_stop_and_the_screens_auto_restore_hand_the_lighting_back()
    {
        // Softlock audit, lighting: switched off with privacy mode, it can't be left off with no way back.
        await StartAsync();
        await Run("privacy.setOptions", new { lightsOff = true });
        await _privacy.SetAsync(true, "Pixel");
        Assert.True(_lighting.Holding);

        var actions = new CompanionSafetyActions(_privacy, _display, null, null, null);
        using (var safety = new SafetyController(_remote, _dir.Paths.Safety, actions, time: _time))
        {
            await safety.EmergencyStopAsync("hotkey");
        }

        Assert.False(_privacy.IsOn);
        Assert.False(_lighting.Holding);
        Assert.Equal(1, _steelSeries.Releases);
        Assert.Equal(1, _logitech.Releases);

        // The auto-restore takes the same path (privacy mode off), so the lights come back with the screens too.
        await _privacy.SetAsync(true, "Pixel");
        Assert.True(_lighting.Holding);
        Assert.Equal("privacy mode off", await actions.RestoreDisplayAsync("automatic"));
        Assert.False(_lighting.Holding);
        Assert.Equal(2, _steelSeries.Releases);
    }

    [Fact]
    public async Task Changing_the_option_while_privacy_mode_is_on_applies_at_once()
    {
        await StartAsync();
        await _privacy.SetAsync(true, "Pixel");
        Assert.Equal(0, _steelSeries.Offs);

        Assert.True((await Run("privacy.setOptions", new { lightsOff = true })).IsOk);
        Assert.True(_lighting.Holding);
        Assert.Equal(1, _logitech.Offs);

        Assert.True((await Run("privacy.setOptions", new { lightsOff = false })).IsOk);
        Assert.False(_lighting.Holding);
        Assert.Equal(1, _logitech.Releases);
        Assert.True(_privacy.IsOn); // the screens stay hidden
    }

    [Fact]
    public async Task The_phone_sees_which_app_did_not_switch_off()
    {
        await StartAsync();
        await Run("privacy.setOptions", new { lightsOff = true });
        _logitech.Answer = false; // "Allow games & applications to control illumination" is off

        await _privacy.SetAsync(true, "Pixel");
        Assert.Equal(["Logitech G HUB"], Names(Section.GetProperty("lightsFailed")));

        // Switched on in G HUB: the next round works, and the phone hears about it without asking.
        _logitech.Answer = true;
        _time.Advance(RoomLighting.KeepAliveInterval);
        await WaitUntil(() => Section.GetProperty("lightsFailed").GetArrayLength() == 0);
    }

    [Fact]
    public async Task Without_lighting_support_the_option_is_refused()
    {
        // A PC where PocketPC has no lighting support at all (a fresh set of controllers, as commands register once).
        using var remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        using var display = new DisplayController(_monitors, remote, writeGap: TimeSpan.FromMilliseconds(2));
        using var privacy = new PrivacyController(display, _backend, remote, _dir.Paths.Privacy + ".2", time: _time);

        var reply = await remote.Commands.ExecuteAsync(
            _phone, null, "privacy.setOptions", JsonSerializer.SerializeToElement(new { lightsOff = true }), CancellationToken.None);
        Assert.False(reply.IsOk);
        Assert.Equal("not_supported", reply.Error);
        var section = remote.State.Snapshot()[PrivacyController.Section];
        Assert.Empty(Names(section.GetProperty("lightsApps")));
        Assert.False(section.GetProperty("lightsOff").GetBoolean());
    }

    [Fact]
    public async Task Lights_are_never_reported_off_unless_the_app_read_them_back()
    {
        await StartAsync();
        await Run("privacy.setOptions", new { lightsOff = true });

        // Logitech's SDK and GameSense can't read lighting back: "sent, not confirmed", with what to do if it didn't work.
        _logitech.Result = LightingResult.SentUnconfirmed("G HUB took the command.", "Restart G HUB.");
        await _privacy.SetAsync(true, "Pixel");
        var status = _lighting.Status.Single(s => s.Name == "Logitech G HUB").Result;
        Assert.Equal(LightingState.SentNotConfirmed, status.State);
        Assert.Empty(_lighting.Failed); // it did take the command

        var phone = Section.GetProperty("lightsStatus").EnumerateArray().ToDictionary(e => e.GetProperty("app").GetString()!);
        Assert.Equal("sent_not_confirmed", phone["Logitech G HUB"].GetProperty("state").GetString());
        Assert.Equal("Restart G HUB.", phone["Logitech G HUB"].GetProperty("fix").GetString());
        Assert.DoesNotContain(Section.GetProperty("lightsStatus").EnumerateArray(), e => e.GetProperty("state").GetString() == "confirmed");

        // Only an app that reads the lights back may say "confirmed".
        _steelSeries.Result = new LightingResult(LightingState.Confirmed);
        _time.Advance(RoomLighting.KeepAliveInterval);
        await WaitUntil(() => _lighting.Status.Single(s => s.Name == "SteelSeries GG").Result.State == LightingState.Confirmed);
    }

    [Fact]
    public async Task An_app_that_needs_setup_is_sent_nothing_and_the_phone_hears_why_and_the_fix()
    {
        await StartAsync();
        await Run("privacy.setOptions", new { lightsOff = true });
        _logitech.CheckResult = LightingResult.NeedsSetup("G HUB isn't running.", "Start Logitech G HUB.");

        await _privacy.SetAsync(true, "Pixel");
        Assert.Equal(0, _logitech.Offs);
        Assert.Equal(["Logitech G HUB"], _lighting.Failed);
        var phone = Section.GetProperty("lightsStatus").EnumerateArray().Single(e => e.GetProperty("app").GetString() == "Logitech G HUB");
        Assert.Equal("needs_setup", phone.GetProperty("state").GetString());
        Assert.Equal("G HUB isn't running.", phone.GetProperty("reason").GetString());
        Assert.Equal("Start Logitech G HUB.", phone.GetProperty("fix").GetString());

        // G HUB is started: the next round sends the command.
        _logitech.CheckResult = null;
        _time.Advance(RoomLighting.KeepAliveInterval);
        await WaitUntil(() => _logitech.Offs == 1 && _lighting.Failed.Count == 0);
    }

    [Fact]
    public async Task Lights_another_app_holds_in_G_HUB_are_needs_setup_naming_it_and_still_handed_back()
    {
        await StartAsync();
        await Run("privacy.setOptions", new { lightsOff = true });

        // G HUB took the command but said Opera GX has the lights (as on the test PC): not "sent", and not left held.
        _logitech.Result = GHubLighting.HeldBy(new GHubLighting.IntegrationInfo("Opera GX", @"C:\Users\me\AppData\Local\Programs\Opera GX\opera.exe"));
        await _privacy.SetAsync(true, "Pixel");
        Assert.Equal(1, _logitech.Offs);
        Assert.Equal(["Logitech G HUB"], _lighting.Failed);
        var phone = Section.GetProperty("lightsStatus").EnumerateArray().Single(e => e.GetProperty("app").GetString() == "Logitech G HUB");
        Assert.Equal("needs_setup", phone.GetProperty("state").GetString());
        Assert.Contains("Opera GX", phone.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Contains("GX Lights", phone.GetProperty("fix").GetString(), StringComparison.Ordinal);

        // Opera GX lets go: the next round finds PocketPC in charge.
        _logitech.Result = LightingResult.SentUnconfirmed("G HUB gave PocketPC the Logitech lights (checked with G HUB).");
        _time.Advance(RoomLighting.KeepAliveInterval);
        await WaitUntil(() => _lighting.Failed.Count == 0);

        // Privacy off: PocketPC leaves G HUB's queue, so its "off" can't show up later.
        await _privacy.SetAsync(false, "Pixel");
        Assert.Equal(1, _logitech.Releases);
    }

    [Fact]
    public void An_app_with_nothing_to_light_is_not_offered_but_says_why()
    {
        // SteelSeries GG is installed, but no SteelSeries device is plugged in (e.g. only Sonar is used).
        _steelSeries.CheckResult = LightingResult.Unavailable("No SteelSeries device is connected.");
        Assert.Equal(["Logitech G HUB"], _lighting.Apps);
        var status = _lighting.Status.Single(s => s.Name == "SteelSeries GG").Result;
        Assert.Equal(LightingState.Unavailable, status.State);
        Assert.Equal("No SteelSeries device is connected.", status.Reason);
    }

    [Fact]
    public async Task An_app_that_throws_or_hangs_is_a_failure_with_a_reason_not_a_success()
    {
        _logitech.Throws = true;
        await _lighting.HoldOffAsync();
        var status = _lighting.Status.Single(s => s.Name == "Logitech G HUB").Result;
        Assert.Equal(LightingState.Failed, status.State);
        Assert.False(status.Sent);
        Assert.Contains("SDK crashed", status.Reason, StringComparison.Ordinal);
        await _lighting.ReleaseAsync();
    }

    private sealed class FakeLightingApp(string name) : ILightingApp
    {
        private int _offs;
        private int _releases;

        public string Name { get; } = name;

        public bool Installed { get; set; } = true;

        /// <summary>What switching off answers (false: the app isn't running, or refused). <see cref="Result"/> wins when set.</summary>
        public bool Answer { get; set; } = true;

        /// <summary>The exact answer to give (overrides <see cref="Answer"/>).</summary>
        public LightingResult? Result { get; set; }

        /// <summary>What the cheap check says before anything is sent (null: go ahead).</summary>
        public LightingResult? CheckResult { get; set; }

        public bool Throws { get; set; }

        public int Offs => Volatile.Read(ref _offs);

        public int Releases => Volatile.Read(ref _releases);

        public LightingResult? Check() => CheckResult;

        public Task<LightingResult> TurnOffAsync(CancellationToken cancellation)
        {
            Interlocked.Increment(ref _offs);
            if (Throws)
            {
                throw new InvalidOperationException("SDK crashed");
            }

            return Task.FromResult(Result ?? (Answer ? LightingResult.SentUnconfirmed() : LightingResult.Failed("refused")));
        }

        public Task ReleaseAsync(CancellationToken cancellation)
        {
            Interlocked.Increment(ref _releases);
            return Task.CompletedTask;
        }
    }
}
