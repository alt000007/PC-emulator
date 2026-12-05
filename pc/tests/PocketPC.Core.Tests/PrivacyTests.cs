using System.Text.Json;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Core.Tests;

public sealed class PrivacyTests : IDisposable
{
    private const byte Brightness = MccsCapabilities.Brightness;
    private const byte Contrast = MccsCapabilities.Contrast;
    private const byte Power = MccsCapabilities.PowerMode;

    private readonly TempDir _dir = new();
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
    private RemoteControl _remote;
    private DisplayController _display;
    private PrivacyController _privacy;

    public PrivacyTests()
    {
        _monitors.Monitors.Add(new MonitorScan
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
        _monitors.Monitors.Add(new MonitorScan
        {
            Id = "dp",
            Name = "LG 27GL850",
            Left = 1920,
            Width = 2560,
            Height = 1440,
            Connection = "DisplayPort",
            Ddc = true,
            Brightness = new VcpReading(100, 255), // 39 % on the phone; restoring from percent would give 99
            Contrast = new VcpReading(50, 100),
            PowerOffValue = MccsCapabilities.PowerStandby,
            PoweredOn = true,
        });
        _monitors.Monitors.Add(new MonitorScan
        {
            Id = "msi",
            Name = "MSI MAG 242F",
            Left = -1920,
            Width = 1920,
            Height = 1080,
            Connection = "HDMI",
            Ddc = false,
            NoDdcReason = "no_handle",
        });

        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        (_remote, _display, _privacy) = Create();
    }

    public void Dispose()
    {
        _privacy.Dispose();
        _display.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private (RemoteControl, DisplayController, PrivacyController) Create()
    {
        var remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        var display = new DisplayController(_monitors, remote, writeGap: TimeSpan.FromMilliseconds(2));
        var privacy = new PrivacyController(display, _backend, remote, _dir.Paths.Privacy);
        return (remote, display, privacy);
    }

    private async Task StartAsync()
    {
        await _display.StartAsync();
        await _privacy.SettleAsync();
        _monitors.ClearWrites();
    }

    private async Task OnAsync()
    {
        Assert.True((await _privacy.SetAsync(true, "Pixel")).Changed);
        await _privacy.SettleAsync();
    }

    private async Task<PrivacyOutcome> OffAsync()
    {
        var outcome = await _privacy.SetAsync(false, "Pixel");
        await _privacy.SettleAsync();
        return outcome;
    }

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    private JsonElement Section(string name) => _remote.State.Snapshot()[name];

    private JsonElement MonitorJson(string id) =>
        Section(PrivacyController.Section).GetProperty("monitors").EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);

    private List<(string Id, byte Code, uint Value)> WritesTo(string id) => _monitors.Writes.Where(w => w.Id == id).ToList();

    [Fact]
    public async Task Each_monitor_gets_the_best_method_it_supports()
    {
        await StartAsync();

        Assert.Equal("off", MonitorJson("hdmi").GetProperty("method").GetString());      // standby over DDC/CI
        Assert.Equal("dim", MonitorJson("dp").GetProperty("method").GetString());        // DisplayPort may disconnect in standby
        Assert.Equal("none", MonitorJson("msi").GetProperty("method").GetString());      // no DDC/CI, no gamma: never a black window by default
        Assert.Equal(["auto", "cover"], MonitorJson("msi").GetProperty("available").EnumerateArray().Select(a => a.GetString())); // only as a fallback you pick
        Assert.False(Section(PrivacyController.Section).GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Turning_on_saves_the_values_first_then_hides_every_screen()
    {
        await StartAsync();
        Assert.True((await Run("privacy.setMethod", new { monitor = "msi", method = "cover" })).IsOk); // the fallback, chosen
        await OnAsync();

        // Saved to disk, in each monitor's own scale.
        var saved = new PrivacyStore(_dir.Paths.Privacy).Active!;
        Assert.Equal(100u, saved.Monitors["dp"].Brightness);
        Assert.Equal(50u, saved.Monitors["dp"].Contrast);
        Assert.Equal(70u, saved.Monitors["hdmi"].Brightness);
        Assert.True(saved.Monitors["hdmi"].On);

        Assert.Equal([("hdmi", Power, MccsCapabilities.PowerStandby)], WritesTo("hdmi"));
        Assert.Equal(0u, _monitors.Value("dp", Brightness));
        Assert.Equal(0u, _monitors.Value("dp", Contrast));
        Assert.DoesNotContain(WritesTo("dp"), w => w.Code == Power); // never standby on DisplayPort by default
        Assert.Equal(["msi"], _backend.Covers.Select(c => c.MonitorId)); // only where you chose the cover
        Assert.Equal(new CoverArea("msi", -1920, 0, 1920, 1080), _backend.Covers.Single(c => c.MonitorId == "msi"));

        Assert.True(_backend.Active); // signal kept on, no sleep, exit hotkey armed
        Assert.True(Section(PrivacyController.Section).GetProperty("on").GetBoolean());
        Assert.Equal("Pixel", Section(PrivacyController.Section).GetProperty("startedBy").GetString());
    }

    [Fact]
    public async Task Turning_off_restores_exactly_what_was_there()
    {
        await StartAsync();
        await OnAsync();
        var outcome = await OffAsync();

        Assert.True(outcome.Changed);
        Assert.Empty(outcome.NotRestored);
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("hdmi", Power));
        Assert.Equal(70u, _monitors.Value("hdmi", Brightness));
        Assert.Equal(100u, _monitors.Value("dp", Brightness)); // raw value back, not 99 from 39 %
        Assert.Equal(50u, _monitors.Value("dp", Contrast));
        Assert.Empty(_backend.Covers);
        Assert.False(_backend.Active);
        Assert.Null(_display.LockedBy);
        Assert.Null(new PrivacyStore(_dir.Paths.Privacy).Active);
        Assert.False(Section(PrivacyController.Section).GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Turning_it_on_or_off_twice_changes_nothing()
    {
        await StartAsync();
        Assert.False((await _privacy.SetAsync(false, "Pixel")).Changed);
        await OnAsync();
        _monitors.ClearWrites();
        Assert.False((await _privacy.SetAsync(true, "Pixel")).Changed);
        await _privacy.SettleAsync();
        Assert.Empty(_monitors.Writes);
    }

    [Fact]
    public async Task A_screen_that_was_already_off_stays_off()
    {
        _monitors.Change("hdmi", Power, MccsCapabilities.PowerStandby);
        await StartAsync();
        await OnAsync();
        await OffAsync();

        Assert.Empty(WritesTo("hdmi"));
        Assert.Equal(MccsCapabilities.PowerStandby, _monitors.Value("hdmi", Power));
    }

    [Fact]
    public async Task Phone_screen_controls_wait_while_privacy_mode_is_on()
    {
        await StartAsync();
        await OnAsync();

        Assert.Equal("privacy_on", (await Run("display.setBrightness", new { monitor = "dp", value = 80 })).Error);
        Assert.Equal("privacy_on", (await Run("display.setPower", new { monitor = "hdmi", on = true })).Error);
        Assert.Equal("privacy", Section(DisplayController.Section).GetProperty("locked").GetString());

        await OffAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = "dp", value = 80 })).IsOk);
        Assert.Equal(JsonValueKind.Null, Section(DisplayController.Section).GetProperty("locked").ValueKind);
    }

    [Fact]
    public async Task Slider_moves_made_just_before_turning_on_are_what_gets_restored()
    {
        await StartAsync();
        _monitors.WriteDelay = TimeSpan.FromMilliseconds(30);
        Assert.True((await Run("display.setBrightness", new { monitor = "hdmi", value = 20 })).IsOk);
        await OnAsync();
        _monitors.WriteDelay = TimeSpan.Zero;
        await OffAsync();

        Assert.Equal(20u, _monitors.Value("hdmi", Brightness));
    }

    [Fact]
    public async Task Restarting_PocketPC_keeps_privacy_mode_on_and_the_original_values()
    {
        await StartAsync();
        await OnAsync();

        // PocketPC stops without turning privacy mode off (PC restart, crash).
        _privacy.Dispose();
        _display.Dispose();
        _remote.Dispose();
        var coversBefore = _backend.Covers.Count;
        _backend.HideCovers(); // the windows died with the process
        (_remote, _display, _privacy) = Create();

        Assert.True(_privacy.IsOn);
        Assert.Equal("privacy", _display.LockedBy);
        await _display.StartAsync(); // first scan → re-applies
        await _privacy.SettleAsync();
        Assert.Equal(coversBefore, _backend.Covers.Count);

        await OffAsync();
        Assert.Equal(100u, _monitors.Value("dp", Brightness)); // the values from before the restart, not 0
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("hdmi", Power));
        Assert.Contains("still on after PocketPC restarted", File.ReadAllText(_dir.Paths.CommandLog));
    }

    [Fact]
    public async Task Watchdog_hides_a_screen_again_when_it_wakes_up_or_brightens_by_itself()
    {
        await StartAsync();
        await OnAsync();
        _monitors.ClearWrites();

        _monitors.Change("hdmi", Power, MccsCapabilities.PowerOn);  // woke up on its own
        _monitors.Change("dp", Brightness, 60);                     // someone pressed its buttons
        await _privacy.WatchdogTickAsync();
        await _privacy.SettleAsync();

        Assert.Equal(MccsCapabilities.PowerStandby, _monitors.Value("hdmi", Power));
        Assert.Equal(0u, _monitors.Value("dp", Brightness));

        await OffAsync();
        Assert.Equal(100u, _monitors.Value("dp", Brightness)); // still the value from before privacy mode
    }

    [Fact]
    public async Task Watchdog_leaves_a_quiet_standby_screen_alone()
    {
        await StartAsync();
        await OnAsync();
        _monitors.ClearWrites();
        _monitors.Silent.Add("hdmi"); // monitors in standby often don't answer

        await _privacy.WatchdogTickAsync();
        await _privacy.SettleAsync();
        Assert.Empty(WritesTo("hdmi"));
    }

    [Fact]
    public async Task A_screen_that_disconnects_in_standby_is_dimmed_from_then_on()
    {
        await StartAsync();
        await OnAsync();

        var hdmi = _monitors.Monitors.Single(m => m.Id == "hdmi");
        _monitors.Monitors.Remove(hdmi); // Windows lost it right after standby
        await _display.RescanAsync();
        await _privacy.SettleAsync();
        Assert.Equal("dropped_when_off", MonitorJson("hdmi").GetProperty("problem").GetString());
        Assert.Contains("hdmi", new PrivacyStore(_dir.Paths.Privacy).DropsWhenOff);

        // Someone moved the mouse: it's back, so it's dimmed now (never covered by default).
        _monitors.Change("hdmi", Power, MccsCapabilities.PowerOn);
        _monitors.Monitors.Insert(0, hdmi);
        await _display.RescanAsync();
        await _privacy.SettleAsync();
        Assert.Equal(0u, _monitors.Value("hdmi", Brightness));
        Assert.DoesNotContain(_backend.Covers, c => c.MonitorId == "hdmi");

        await OffAsync();
        Assert.Equal(70u, _monitors.Value("hdmi", Brightness));
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("hdmi", Power));
        Assert.Equal("dim", MonitorJson("hdmi").GetProperty("method").GetString()); // next time too
        Assert.True(MonitorJson("hdmi").GetProperty("dropsWhenOff").GetBoolean());
    }

    [Fact]
    public async Task A_screen_plugged_in_while_on_is_hidden_too_and_restored()
    {
        await StartAsync();
        await OnAsync();

        _monitors.Monitors.Add(new MonitorScan
        {
            Id = "new",
            Name = "AOC 24G2",
            Left = 4480,
            Connection = "HDMI",
            Ddc = true,
            Brightness = new VcpReading(90, 100),
            PowerOffValue = MccsCapabilities.PowerOff,
            PoweredOn = true,
        });
        await _display.RescanAsync();
        await _privacy.SettleAsync();
        Assert.Equal(MccsCapabilities.PowerOff, _monitors.Value("new", Power));

        await OffAsync();
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("new", Power));
    }

    [Fact]
    public async Task An_unplugged_screen_is_reported_as_not_restored()
    {
        await StartAsync();
        await OnAsync();
        _monitors.Monitors.RemoveAll(m => m.Id == "dp");
        await _display.RescanAsync();
        await _privacy.SettleAsync();
        Assert.Equal("gone", MonitorJson("dp").GetProperty("problem").GetString());

        var outcome = await OffAsync();
        Assert.Equal(["LG 27GL850"], outcome.NotRestored);
        Assert.Equal(["LG 27GL850"], Section(PrivacyController.Section).GetProperty("notRestored").EnumerateArray().Select(n => n.GetString()));
    }

    [Fact]
    public async Task Exit_hotkey_turns_it_off_and_is_logged()
    {
        await StartAsync();
        await OnAsync();

        _backend.PressExitHotkey();

        // The hotkey is handled in the background: privacy mode turns off, then the log line is written.
        const string line = "PC (hotkey) | - | privacy.off | ok";
        bool Logged() => File.Exists(_dir.Paths.CommandLog) && File.ReadAllText(_dir.Paths.CommandLog).Contains(line, StringComparison.Ordinal);
        for (var i = 0; i < 500 && (_privacy.IsOn || !Logged()); i++)
        {
            await Task.Delay(10);
        }

        Assert.False(_privacy.IsOn);
        Assert.Contains(line, File.ReadAllText(_dir.Paths.CommandLog));
    }

    [Fact]
    public async Task Method_choice_is_saved_and_switches_over_while_on()
    {
        await StartAsync();
        await OnAsync();
        _monitors.ClearWrites();

        Assert.True((await Run("privacy.setMethod", new { monitor = "hdmi", method = "dim" })).IsOk);
        await _privacy.SettleAsync();
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("hdmi", Power)); // standby undone…
        Assert.Equal(0u, _monitors.Value("hdmi", Brightness));                  // …dimmed instead
        Assert.Equal("dim", MonitorJson("hdmi").GetProperty("choice").GetString());
        Assert.Equal(PrivacyMethod.Dim, new PrivacyStore(_dir.Paths.Privacy).Methods["hdmi"]);

        Assert.Equal("not_supported", (await Run("privacy.setMethod", new { monitor = "msi", method = "dim" })).Error);
        Assert.Equal("invalid_args", (await Run("privacy.setMethod", new { monitor = "msi", method = "lasers" })).Error);
        Assert.Equal("invalid_args", (await Run("privacy.setMethod", new { monitor = "msi", method = "none" })).Error);
        Assert.Equal("unknown_monitor", (await Run("privacy.setMethod", new { monitor = "nope", method = "auto" })).Error);

        await OffAsync();
        Assert.Equal(70u, _monitors.Value("hdmi", Brightness));
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("hdmi", Power));
    }

    [Fact]
    public async Task Without_capture_hidden_windows_nothing_shows_a_black_window()
    {
        _backend.CoverSupported = false;
        await StartAsync();
        await OnAsync();

        Assert.Empty(_backend.Covers);
        Assert.Equal("none", MonitorJson("msi").GetProperty("method").GetString());
        Assert.Equal("cannot_hide", MonitorJson("msi").GetProperty("problem").GetString());
        Assert.Equal("dim", MonitorJson("dp").GetProperty("method").GetString());
        Assert.DoesNotContain("cover", MonitorJson("dp").GetProperty("available").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task A_cover_window_that_fails_is_reported()
    {
        _backend.FailCovers.Add("msi");
        await StartAsync();
        Assert.True((await Run("privacy.setMethod", new { monitor = "msi", method = "cover" })).IsOk);
        await OnAsync();
        Assert.Equal("cover_failed", MonitorJson("msi").GetProperty("problem").GetString());
        Assert.Equal("failed", MonitorJson("msi").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Without_DDC_CI_or_gamma_the_phone_is_told_nothing_hides_the_screen()
    {
        await StartAsync();
        await OnAsync();
        Assert.Empty(_backend.Covers); // no black window unless you choose it
        Assert.Equal("cannot_hide", MonitorJson("msi").GetProperty("problem").GetString());
        Assert.Equal("failed", MonitorJson("msi").GetProperty("state").GetString());
        Assert.False(string.IsNullOrEmpty(MonitorJson("msi").GetProperty("stateDetail").GetString()));
    }

    // ---- Gamma (software dimming through the colour table) ----

    private void UseGamma()
    {
        _backend.GammaSupported = true;
        for (var i = 0; i < _monitors.Monitors.Count; i++)
        {
            _monitors.Monitors[i] = _monitors.Monitors[i] with { GdiDevice = @"\\.\DISPLAY" + (i + 1) };
        }
    }

    private string Device(string id) => _monitors.Monitors.Single(m => m.Id == id).GdiDevice!;

    [Fact]
    public async Task With_gamma_auto_prefers_it_to_any_black_window()
    {
        UseGamma();
        await StartAsync();
        Assert.Equal("off", MonitorJson("hdmi").GetProperty("method").GetString());       // standby still comes first
        Assert.Equal("dimGamma", MonitorJson("dp").GetProperty("method").GetString());    // DDC dim + colour table
        Assert.Equal("gamma", MonitorJson("msi").GetProperty("method").GetString());      // no DDC/CI: colour table only
        Assert.True(Section(PrivacyController.Section).GetProperty("gammaSupported").GetBoolean());

        await OnAsync();
        Assert.Empty(_backend.Covers);
        Assert.Equal(0u, _monitors.Value("dp", Brightness));
        Assert.Equal("confirmed", MonitorJson("msi").GetProperty("state").GetString()); // read back as written
    }

    [Fact]
    public async Task Gamma_goes_as_dark_as_Windows_allows_and_restores_the_exact_table()
    {
        UseGamma();
        _backend.MinLevel = 0.3; // this "Windows" refuses anything darker than 30 %
        var original = _backend.Ramp(Device("msi")); // a calibrated table, not the identity
        await StartAsync();
        await OnAsync();

        var now = _backend.Ramp(Device("msi"));
        Assert.True(GammaRamp.Matches(now, GammaRamp.Scale(original, 0.3)));
        Assert.Equal(30, MonitorJson("msi").GetProperty("gammaLevel").GetInt32());
        Assert.Equal(GammaRamp.ToBase64(original), new PrivacyStore(_dir.Paths.Privacy).Active!.Monitors["msi"].GammaRamp);

        var outcome = await OffAsync();
        Assert.Empty(outcome.NotRestored);
        Assert.Equal(original, _backend.Ramp(Device("msi"))); // exactly, value for value
    }

    [Fact]
    public async Task Gamma_reset_by_something_else_is_put_back_within_seconds()
    {
        UseGamma();
        var original = _backend.Ramp(Device("msi"));
        await StartAsync();
        await OnAsync();
        var dimmed = _backend.Ramp(Device("msi"));

        _backend.SetRampFromOutside(Device("msi"), original); // e.g. Night light or a game resets the table
        await _privacy.GammaCheckNowAsync();
        await _privacy.SettleAsync();
        Assert.Equal(dimmed, _backend.Ramp(Device("msi")));

        await OffAsync();
        Assert.Equal(original, _backend.Ramp(Device("msi")));
    }

    [Fact]
    public async Task Gamma_refused_everywhere_is_reported_and_the_table_is_left_as_it_was()
    {
        UseGamma();
        _backend.MinLevel = 2; // refuses every darker table
        var original = _backend.Ramp(Device("msi"));
        await StartAsync();
        await OnAsync();

        Assert.Equal("gamma_refused", MonitorJson("msi").GetProperty("problem").GetString());
        Assert.Equal("failed", MonitorJson("msi").GetProperty("state").GetString());
        Assert.Equal(original, _backend.Ramp(Device("msi")));
        Assert.Empty(_backend.Covers); // still no black window
    }

    [Fact]
    public async Task Gamma_survives_a_PocketPC_restart_and_the_original_table_comes_back()
    {
        UseGamma();
        var original = _backend.Ramp(Device("msi"));
        await StartAsync();
        await OnAsync();

        _privacy.Dispose();
        _display.Dispose();
        _remote.Dispose();
        (_remote, _display, _privacy) = Create();
        await _display.StartAsync();
        await _privacy.SettleAsync();
        Assert.True(_privacy.IsOn);
        Assert.False(GammaRamp.Matches(_backend.Ramp(Device("msi")), original)); // still dimmed

        await OffAsync();
        Assert.Equal(original, _backend.Ramp(Device("msi")));
    }

    [Fact]
    public async Task Phone_command_turns_it_on_and_is_logged()
    {
        await StartAsync();
        Assert.True((await Run("privacy.set", new { on = true })).IsOk);
        Assert.True(_privacy.IsOn);
        Assert.Contains("| privacy.set {\"on\":true} | ok |", File.ReadAllText(_dir.Paths.CommandLog));
        Assert.Equal("invalid_args", (await Run("privacy.set", new { on = "yes" })).Error);
    }

    [Fact]
    public async Task Tray_test_restores_by_itself_and_never_ends_a_real_session()
    {
        await StartAsync();
        await _privacy.TestAsync(TimeSpan.FromMilliseconds(50));
        await _privacy.SettleAsync();
        Assert.False(_privacy.IsOn);
        Assert.Equal(70u, _monitors.Value("hdmi", Brightness));
        Assert.Equal(MccsCapabilities.PowerOn, _monitors.Value("hdmi", Power));
        Assert.Contains("PC (tray test) | - | privacy.on | ok", File.ReadAllText(_dir.Paths.CommandLog));

        await OnAsync();
        await _privacy.TestAsync(TimeSpan.FromMilliseconds(10));
        Assert.True(_privacy.IsOn);
    }

    [Fact]
    public void A_broken_privacy_file_is_kept_aside_and_defaults_are_used()
    {
        File.WriteAllText(_dir.Paths.Privacy, "{ not json");
        var store = new PrivacyStore(_dir.Paths.Privacy);
        Assert.NotNull(store.LoadError);
        Assert.Null(store.Active);
        Assert.True(File.Exists(_dir.Paths.Privacy + ".bad"));
    }
}
