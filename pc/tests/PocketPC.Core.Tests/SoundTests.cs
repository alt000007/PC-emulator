using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Sound;

namespace PocketPC.Core.Tests;

public sealed class SoundTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeSoundBackend _sound = new();
    private readonly FakeMedia _media = new();
    private readonly FakeSonar _sonar = new() { Running = false };
    private readonly FakeTimeProvider _time = new();
    private readonly FakeDisplays _monitors = new();
    private readonly FakePrivacyBackend _privacyBackend = new();
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly DeviceStore _devices;
    private RemoteControl _remote = null!;
    private SoundController _controller = null!;
    private DisplayController _display = null!;
    private PrivacyController _privacy = null!;

    public SoundTests()
    {
        // Like the setup in the hardware report: Sonar is Windows' default, the room hears the HDMI monitor and S/PDIF.
        _sound.Add(new SoundOutput("speakers", "Speakers (Realtek)", OutputKind.Physical, false, 0.6f, false));
        _sound.Add(new SoundOutput("spdif", "Audio digitale (S/PDIF)", OutputKind.Physical, false, 1f, true));
        _sound.Add(new SoundOutput("sonar-game", "SteelSeries Sonar - Gaming", OutputKind.Sonar, true, 1f, false));
        _sound.Add(new SoundOutput("vm", "Voicemeeter Input", OutputKind.Virtual, false, 0.35f, false));
        _sound.Add(new SoundSession("s1", 100, "Spotify", false, "sonar-game", 0.8f, false, true));
        _sound.Add(new SoundSession("s2", 200, "Google Chrome", false, "sonar-game", 1f, false, false));
        _sound.Add(new SoundSession("s3", 200, "Google Chrome", false, "speakers", 0.5f, false, false));
        _sound.Add(new SoundSession("s4", 0, "System sounds", true, "sonar-game", 1f, false, false));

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
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        _controller = new SoundController(_sound, _media, _sonar, _remote, _dir.Paths.Sound, time: _time);
        _display = new DisplayController(_monitors, _remote, writeGap: TimeSpan.FromMilliseconds(2));
        _privacy = new PrivacyController(_display, _privacyBackend, _remote, _dir.Paths.Privacy, sound: _controller);
    }

    private void DisposeControllers()
    {
        _privacy.Dispose();
        _display.Dispose();
        _controller.Dispose();
        _remote.Dispose();
    }

    /// <summary>PocketPC restarts (files kept).</summary>
    private async Task RestartAsync()
    {
        await _controller.SettleAsync();
        DisposeControllers();
        Create();
        await _controller.SettleAsync();
    }

    private async Task<RemoteReply> Run(string action, object args)
    {
        var reply = await _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);
        await _controller.SettleAsync();
        return reply;
    }

    private async Task<JsonElement> SectionAsync(string name = SoundController.Section)
    {
        await _controller.SettleAsync();
        return _remote.State.Snapshot()[name];
    }

    private async Task<JsonElement> OutputJsonAsync(string id) =>
        (await SectionAsync()).GetProperty("outputs").EnumerateArray().Single(o => o.GetProperty("id").GetString() == id);

    private async Task PrivacyAsync(bool on)
    {
        await _privacy.SetAsync(on, "Pixel");
        await _controller.SettleAsync();
    }

    private async Task AtPcAsync(string output, float? volume = null, bool? muted = null)
    {
        _sound.ChangeAtPc(output, volume, muted);
        await _controller.SettleAsync();
    }

    private float Volume(string id) => _sound.Output(id).Volume;

    private bool Muted(string id) => _sound.Output(id).Muted;

    [Fact]
    public async Task Outputs_are_sorted_into_room_and_pass_through_and_apps_are_grouped()
    {
        var section = await SectionAsync();

        Assert.True((await OutputJsonAsync("speakers")).GetProperty("room").GetBoolean());
        Assert.True((await OutputJsonAsync("spdif")).GetProperty("room").GetBoolean());
        Assert.False((await OutputJsonAsync("sonar-game")).GetProperty("room").GetBoolean()); // Sonar passes it on
        Assert.False((await OutputJsonAsync("vm")).GetProperty("room").GetBoolean());
        Assert.Equal("sonar", (await OutputJsonAsync("sonar-game")).GetProperty("kind").GetString());
        Assert.Equal(60, (await OutputJsonAsync("speakers")).GetProperty("volume").GetInt32());

        Assert.Equal("sonar-game", section.GetProperty("main").GetString());
        Assert.Equal("windows", section.GetProperty("playOn").GetProperty("via").GetString());
        Assert.Equal(JsonValueKind.Null, section.GetProperty("sonar").ValueKind);

        var apps = section.GetProperty("apps").EnumerateArray().ToList();
        Assert.Equal(["p100", "p200", "system"], apps.Select(a => a.GetProperty("id").GetString()));
        Assert.True(apps[0].GetProperty("playing").GetBoolean());
        Assert.Equal("Google Chrome", apps[1].GetProperty("name").GetString());
        Assert.Equal(100, apps[1].GetProperty("volume").GetInt32()); // the louder of its two sessions
    }

    [Fact]
    public async Task One_app_on_several_outputs_and_processes_is_one_entry_that_says_where_it_plays()
    {
        // Like the hardware test: Discord in Sonar's Chat channel and on VB-Cable (for OBS), from two processes,
        // and a browser whose tabs share one session (process id 0, named from Windows' session id).
        _sound.Add(new SoundOutput("sonar-chat", "SteelSeries Sonar - Chat", OutputKind.Sonar, false, 1f, false));
        _sound.Add(new SoundOutput("cable", "CABLE Input (VB-Audio Virtual Cable)", OutputKind.Virtual, false, 1f, false));
        _sound.Add(new SoundSession("d1", 300, "Discord", false, "cable", 0.5f, false, false, AppId: "discord.exe"));
        _sound.Add(new SoundSession("d2", 301, "Discord", false, "sonar-chat", 0.7f, false, true, AppId: "discord.exe"));
        _sound.Add(new SoundSession("o1", 0, "opera", false, "sonar-game", 1f, false, true, AppId: "opera.exe"));

        var apps = (await SectionAsync()).GetProperty("apps").EnumerateArray().ToList();

        var discord = Assert.Single(apps, a => a.GetProperty("id").GetString() == "a:discord.exe");
        Assert.Equal("Discord", discord.GetProperty("name").GetString());
        Assert.True(discord.GetProperty("playing").GetBoolean());
        Assert.Equal(70, discord.GetProperty("volume").GetInt32());
        Assert.Equal(["sonar-chat", "cable"], discord.GetProperty("outputs").EnumerateArray().Select(o => o.GetString())); // playing first
        Assert.Equal(["SteelSeries Sonar - Chat", "CABLE Input (VB-Audio Virtual Cable)"], discord.GetProperty("outputNames").EnumerateArray().Select(o => o.GetString()));
        Assert.Single(apps, a => a.GetProperty("id").GetString() == "a:opera.exe"); // shared session (pid 0) still listed

        // One slider moves every Discord session, on every output.
        Assert.True((await Run("sound.setAppVolume", new { app = "a:discord.exe", value = 40 })).IsOk);
        Assert.Equal(0.40f, _sound.Session("d1").Volume, 2);
        Assert.Equal(0.40f, _sound.Session("d2").Volume, 2);
        Assert.Equal(0.8f, _sound.Session("s1").Volume, 2); // others untouched
    }

    [Fact]
    public async Task An_app_volume_Windows_only_partly_took_is_not_reported_as_done()
    {
        _sound.Add(new SoundOutput("cable", "CABLE Input (VB-Audio Virtual Cable)", OutputKind.Virtual, false, 1f, false));
        _sound.Add(new SoundSession("d1", 300, "Discord", false, "cable", 0.5f, false, false, AppId: "discord.exe"));
        _sound.Add(new SoundSession("d2", 301, "Discord", false, "sonar-game", 0.5f, false, true, AppId: "discord.exe"));
        _sound.RefusedSessions.Add("d1");

        var partly = await Run("sound.setAppMute", new { app = "a:discord.exe", muted = true });
        Assert.False(partly.IsOk);
        Assert.Equal("partly_applied", partly.Error);
        Assert.Contains("1 of the app's 2", partly.Detail, StringComparison.Ordinal);

        _sound.RefusedSessions.Add("d2");
        Assert.Equal("device_error", (await Run("sound.setAppVolume", new { app = "a:discord.exe", value = 10 })).Error);
        Assert.Equal("unknown_app", (await Run("sound.setAppVolume", new { app = "a:nothere.exe", value = 10 })).Error);
    }

    [Fact]
    public async Task The_cap_lowers_the_room_and_keeps_it_there_even_after_a_restart()
    {
        Assert.True((await Run("sound.setCap", new { enabled = true, max = 40 })).IsOk);
        Assert.Equal(0.40f, Volume("speakers"), 2);
        Assert.Equal(0.40f, Volume("spdif"), 2);
        Assert.Equal(0.35f, Volume("vm"), 2);          // virtual: not the room
        Assert.Equal(1f, Volume("sonar-game"), 2);     // the room output after Sonar is what's capped

        // Volume up at the PC: undone right away.
        await AtPcAsync("speakers", volume: 0.9f);
        Assert.Equal(0.40f, Volume("speakers"), 2);

        // From the phone: clamped.
        var reply = await Run("sound.setVolume", new { output = "speakers", value = 80 });
        Assert.Equal(40, reply.Result!.Value.GetProperty("volume").GetInt32());
        Assert.True(reply.Result!.Value.GetProperty("capped").GetBoolean());
        Assert.True((await Run("sound.setVolume", new { output = "vm", value = 80 })).IsOk);
        Assert.Equal(0.80f, Volume("vm"), 2);

        await RestartAsync();
        var cap = (await SectionAsync()).GetProperty("cap");
        Assert.True(cap.GetProperty("enabled").GetBoolean());
        Assert.Equal(40, cap.GetProperty("max").GetInt32());
        await AtPcAsync("speakers", volume: 1f);
        Assert.Equal(0.40f, Volume("speakers"), 2);

        Assert.True((await Run("sound.setCap", new { enabled = false })).IsOk);
        await AtPcAsync("speakers", volume: 0.9f);
        Assert.Equal(0.90f, Volume("speakers"), 2);
    }

    [Fact]
    public async Task What_counts_as_the_room_can_be_changed()
    {
        await Run("sound.setCap", new { enabled = true, max = 30 });

        Assert.True((await Run("sound.setRoom", new { output = "vm", room = true })).IsOk);
        Assert.Equal(0.30f, Volume("vm"), 2);
        Assert.False((await OutputJsonAsync("vm")).GetProperty("roomAuto").GetBoolean());

        Assert.True((await Run("sound.setRoom", new { output = "speakers", room = false })).IsOk);
        await AtPcAsync("speakers", volume: 0.9f);
        Assert.Equal(0.90f, Volume("speakers"), 2);

        Assert.True((await Run("sound.setRoom", new { output = "speakers", room = (bool?)null })).IsOk);
        Assert.True((await OutputJsonAsync("speakers")).GetProperty("roomAuto").GetBoolean());
        Assert.Equal(0.30f, Volume("speakers"), 2);

        Assert.Equal("unknown_output", (await Run("sound.setRoom", new { output = "nope", room = true })).Error);
    }

    [Fact]
    public async Task Privacy_mode_mutes_the_room_keeps_it_muted_and_puts_it_back()
    {
        await PrivacyAsync(true);
        Assert.True(Muted("speakers"));
        Assert.True(Muted("spdif"));                   // it already was
        Assert.False(Muted("vm"));
        Assert.False(Muted("sonar-game"));             // the stream and recordings still get the sound
        Assert.True((await SectionAsync()).GetProperty("held").GetBoolean());
        var privacy = await SectionAsync(PrivacyController.Section);
        Assert.True(privacy.GetProperty("soundHeld").GetBoolean());
        Assert.True(privacy.GetProperty("muteSound").GetBoolean());

        // Unmuted at the PC: muted again at once.
        await AtPcAsync("speakers", muted: false);
        Assert.True(Muted("speakers"));

        // The phone can't unmute the room while privacy mode is on (but can touch the rest).
        Assert.Equal("privacy_on", (await Run("sound.setMute", new { output = "speakers", muted = false })).Error);
        Assert.True((await Run("sound.setMute", new { output = "vm", muted = true })).IsOk);

        // Headphones plugged in meanwhile: muted too.
        _sound.Add(new SoundOutput("headphones", "Cuffie (FreeBuds 5i)", OutputKind.Physical, false, 0.46f, false));
        await _controller.SettleAsync();
        Assert.True(Muted("headphones"));

        await PrivacyAsync(false);
        Assert.False(Muted("speakers"));
        Assert.False(Muted("headphones"));
        Assert.True(Muted("spdif"));                   // muted before, so it stays muted
        Assert.False((await SectionAsync()).GetProperty("held").GetBoolean());
    }

    [Fact]
    public async Task The_mute_survives_a_restart_and_an_unplugged_output_is_reported()
    {
        await PrivacyAsync(true);
        await RestartAsync();

        Assert.True(_controller.Holding);
        await AtPcAsync("speakers", muted: false);
        Assert.True(Muted("speakers"));

        _sound.Remove("speakers");
        await _controller.SettleAsync();
        var outcome = await _privacy.SetAsync(false, "Pixel");
        Assert.Contains("Speakers (Realtek)", outcome.NotRestored);
        Assert.False(_controller.Holding);
    }

    [Fact]
    public async Task A_mute_left_over_without_privacy_mode_is_undone_at_start()
    {
        await PrivacyAsync(true);
        await _controller.SettleAsync();
        DisposeControllers();
        File.Delete(_dir.Paths.Privacy); // PocketPC stopped after privacy mode ended, before unmuting

        Create();
        await _controller.SettleAsync();
        Assert.False(_controller.Holding);
        Assert.False(Muted("speakers"));
        Assert.True(Muted("spdif"));
    }

    [Fact]
    public async Task Privacy_mode_can_leave_the_sound_alone()
    {
        Assert.True((await Run("privacy.setOptions", new { muteSound = false })).IsOk);
        await PrivacyAsync(true);
        Assert.False(Muted("speakers"));
        Assert.False((await SectionAsync(PrivacyController.Section)).GetProperty("muteSound").GetBoolean());

        // Changing it while privacy mode is on applies at once.
        Assert.True((await Run("privacy.setOptions", new { muteSound = true })).IsOk);
        Assert.True(Muted("speakers"));
        Assert.True((await Run("privacy.setOptions", new { muteSound = false })).IsOk);
        Assert.False(Muted("speakers"));
        Assert.True(Muted("spdif"));

        await PrivacyAsync(false);
        await RestartAsync();
        Assert.False((await SectionAsync(PrivacyController.Section)).GetProperty("muteSound").GetBoolean());
    }

    [Fact]
    public async Task Apps_have_their_own_volume_and_mute()
    {
        Assert.True((await Run("sound.setAppVolume", new { app = "p200", value = 50 })).IsOk);
        Assert.Equal(0.50f, _sound.Session("s2").Volume, 2);
        Assert.Equal(0.50f, _sound.Session("s3").Volume, 2);

        Assert.True((await Run("sound.setAppMute", new { app = "p100", muted = true })).IsOk);
        Assert.True(_sound.Session("s1").Muted);
        var spotify = (await SectionAsync()).GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "p100");
        Assert.True(spotify.GetProperty("muted").GetBoolean());

        Assert.Equal("unknown_app", (await Run("sound.setAppVolume", new { app = "p999", value = 10 })).Error);
        Assert.Equal("invalid_args", (await Run("sound.setAppVolume", new { app = "p100", value = 101 })).Error);
    }

    [Fact]
    public async Task Without_Sonar_the_output_switch_changes_the_Windows_default()
    {
        var reply = await Run("sound.setOutput", new { output = "speakers" });
        Assert.Equal("windows", reply.Result!.Value.GetProperty("via").GetString());
        Assert.True(_sound.Output("speakers").IsDefault);
        Assert.Equal("speakers", (await SectionAsync()).GetProperty("main").GetString());

        Assert.True((await Run("sound.setVolume", new { output = "main", value = 25 })).IsOk);
        Assert.Equal(0.25f, Volume("speakers"), 2);
        Assert.Equal("no_sonar", (await Run("sound.setOutput", new { output = "spdif", via = "sonar" })).Error);
        Assert.Equal("unknown_output", (await Run("sound.setOutput", new { output = "nope" })).Error);
    }

    [Fact]
    public async Task With_Sonar_the_output_switch_moves_Sonar_and_the_main_volume_follows()
    {
        _sonar.Running = true;
        _sonar.OutputDeviceId = "spdif";
        await _controller.PollSonarNowAsync();

        var section = await SectionAsync();
        Assert.Equal("sonar", section.GetProperty("playOn").GetProperty("via").GetString());
        Assert.Equal("spdif", section.GetProperty("playOn").GetProperty("output").GetString());
        Assert.Equal("spdif", section.GetProperty("main").GetString()); // what you hear is S/PDIF's volume
        Assert.Equal("streamer", section.GetProperty("sonar").GetProperty("mode").GetString());

        var reply = await Run("sound.setOutput", new { output = "speakers" });
        Assert.Equal("sonar", reply.Result!.Value.GetProperty("via").GetString());
        Assert.Contains("output speakers", _sonar.Calls);
        Assert.True(_sound.Output("sonar-game").IsDefault); // Windows keeps sending everything to Sonar
        Assert.Equal("speakers", (await SectionAsync()).GetProperty("main").GetString());

        Assert.True((await Run("sound.setVolume", new { output = "main", value = 30 })).IsOk);
        Assert.Equal(0.30f, Volume("speakers"), 2);

        Assert.True((await Run("sound.setOutput", new { output = "speakers", via = "windows" })).IsOk);
        Assert.True(_sound.Output("speakers").IsDefault);
    }

    [Fact]
    public async Task Sonar_is_read_only_while_a_phone_watches_and_its_channels_can_be_changed()
    {
        _sonar.Running = true;
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, _sonar.Reads);

        using (_remote.State.Subscribe(_phone))
        {
            _time.Advance(SoundController.SonarPollInterval);
            Assert.True(_sonar.Reads >= 1);

            Assert.True((await Run("sound.sonar.setVolume", new { channel = "game", value = 50, mix = "streaming" })).IsOk);
            Assert.Contains("volume game streaming 0.50", _sonar.Calls);
            var game = (await SectionAsync()).GetProperty("sonar").GetProperty("channels").EnumerateArray()
                .Single(c => c.GetProperty("id").GetString() == "game");
            Assert.Equal(50, game.GetProperty("streamVolume").GetInt32());
            Assert.Equal(50, game.GetProperty("volume").GetInt32());

            Assert.True((await Run("sound.sonar.setMute", new { channel = "media", muted = true })).IsOk);
            Assert.Contains("mute media monitoring True", _sonar.Calls);
            Assert.Equal("invalid_args", (await Run("sound.sonar.setVolume", new { channel = "nope", value = 5 })).Error);
            Assert.Equal("invalid_args", (await Run("sound.sonar.setVolume", new { channel = "game", value = 5, mix = "x" })).Error);
        }

        var reads = _sonar.Reads;
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(reads, _sonar.Reads);

        _sonar.Running = false;
        Assert.Equal("no_sonar", (await Run("sound.sonar.setVolume", new { channel = "game", value = 5 })).Error);
    }

    [Fact]
    public async Task Sonar_needing_an_update_is_shown()
    {
        _sonar.Running = false;
        _sonar.Problem = "needs_update";
        await _controller.PollSonarNowAsync();
        Assert.Equal("needs_update", (await SectionAsync()).GetProperty("sonarProblem").GetString());
    }

    [Fact]
    public async Task Media_keys()
    {
        Assert.Equal(JsonValueKind.Null, (await SectionAsync()).GetProperty("media").ValueKind);
        Assert.Equal("no_media", (await Run("sound.media", new { action = "playPause" })).Error);

        _media.Playing = new MediaInfo("Spotify", "Song", "Artist", true, true, true);
        Assert.True((await Run("sound.media", new { action = "playPause" })).IsOk);
        Assert.True((await Run("sound.media", new { action = "next" })).IsOk);
        Assert.Equal([MediaAction.PlayPause, MediaAction.Next], _media.Sent);
        var media = (await SectionAsync()).GetProperty("media");
        Assert.Equal("Song", media.GetProperty("title").GetString());
        Assert.False(media.GetProperty("playing").GetBoolean());

        Assert.Equal("invalid_args", (await Run("sound.media", new { action = "rewind" })).Error);
    }

    [Fact]
    public async Task Every_sound_command_is_in_the_command_log()
    {
        await Run("sound.setVolume", new { output = "vm", value = 20 });
        await Run("sound.setMute", new { output = "vm", muted = true });
        var log = File.ReadAllText(_dir.Paths.CommandLog);
        Assert.Contains("sound.setVolume {\"output\":\"vm\",\"value\":20} | ok", log);
        Assert.Contains("sound.setMute {\"output\":\"vm\",\"muted\":true} | ok", log);
    }

    [Fact]
    public void A_broken_settings_file_gives_defaults()
    {
        File.WriteAllText(_dir.Paths.Sound, "{ not json");
        var settings = SoundSettings.Load(_dir.Paths.Sound);
        Assert.NotNull(settings.LoadError);
        Assert.False(settings.CapEnabled);
        Assert.Equal(SoundSettings.DefaultCap, settings.CapPercent);
        Assert.Null(settings.Hold);
    }
}
