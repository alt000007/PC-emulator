using System.Text.Json;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Core.Tests;

/// <summary>
/// The brightness slider has to change the screen: DDC/CI writes are tried again and checked, a monitor that ignores
/// brightness gets Windows dimming instead (and the phone says why), and Windows dimming is put back exactly.
/// The simulated "Windows" refuses colour tables darker than 50 %, like the RX 580 with the MAG 242F.
/// </summary>
public sealed class BrightnessTests : IDisposable
{
    private const string Mag = "mon-mag";
    private const string Old = "mon-old";
    private const string Virtual = "mon-virtual";
    private const string MagDisplay = @"\\.\DISPLAY1";
    private const string OldDisplay = @"\\.\DISPLAY2";

    private readonly TempDir _dir = new();
    private readonly FakeDisplays _backend = new();
    private readonly FakePrivacyBackend _gamma = new() { GammaSupported = true, MinLevel = 0.5 };
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Redmi",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly RemoteControl _remote;
    private readonly DisplayController _display;
    private readonly ushort[] _magBase;
    private readonly ushort[] _oldBase;
    private int _remotes;

    public BrightnessTests()
    {
        _remote = NewRemote();
        _backend.Monitors.Add(new MonitorScan
        {
            Id = Mag,
            Name = "MSI MAG 242F",
            Primary = true,
            Connection = "HDMI",
            GdiDevice = MagDisplay,
            Ddc = true,
            Brightness = new VcpReading(80, 100),
            Contrast = new VcpReading(70, 100),
            PowerOffValue = MccsCapabilities.PowerStandby,
            PoweredOn = true,
        });
        _backend.Monitors.Add(new MonitorScan
        {
            Id = Old,
            Name = "Old monitor",
            Left = 1920,
            Connection = "VGA",
            GdiDevice = OldDisplay,
            Ddc = false,
            NoDdcReason = "no_handle",
        });
        _backend.Monitors.Add(new MonitorScan
        {
            Id = Virtual,
            Name = "Virtual display",
            Left = 3840,
            GdiDevice = @"\\.\DISPLAY3",
            NoDdcReason = "virtual",
        });
        _magBase = _gamma.Ramp(MagDisplay);
        _oldBase = _gamma.Ramp(OldDisplay);
        _display = Create(_remote);
    }

    public void Dispose()
    {
        _display.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task A_write_the_cable_drops_is_tried_again()
    {
        await _display.StartAsync();
        _backend.FailNextWrites = 2;

        Assert.True((await Run("display.setBrightness", new { monitor = Mag, value = 40 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(3, _backend.Attempts);
        Assert.Equal(40u, _backend.Value(Mag, MccsCapabilities.Brightness));
        var mag = MonitorJson(Mag);
        Assert.Equal("monitor", mag.GetProperty("brightnessVia").GetString());
        Assert.Equal("confirmed", mag.GetProperty("verified").GetString());
        Assert.Equal(JsonValueKind.Null, mag.GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task A_refused_write_says_what_Windows_said_after_three_tries()
    {
        await _display.StartAsync();
        _backend.Refuse = true;
        _backend.RefuseError = "Windows error 0xC0262582: the graphics driver couldn't send it to the monitor";

        Assert.True((await Run("display.setContrast", new { monitor = Mag, value = 20 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(DisplayController.WriteAttempts, _backend.Attempts);
        var mag = MonitorJson(Mag);
        Assert.Equal("no_reply", mag.GetProperty("error").GetString());
        Assert.Equal(_backend.RefuseError, mag.GetProperty("errorDetail").GetString());
    }

    [Fact]
    public async Task A_value_the_monitor_dropped_is_written_once_more_and_confirmed()
    {
        await _display.StartAsync();
        _backend.IgnoreNextWrites = 1;

        Assert.True((await Run("display.setBrightness", new { monitor = Mag, value = 30 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(30u, _backend.Value(Mag, MccsCapabilities.Brightness));
        Assert.Equal(2, _backend.Writes.Count(w => w.Id == Mag && w.Code == MccsCapabilities.Brightness));
        Assert.Equal("confirmed", MonitorJson(Mag).GetProperty("verified").GetString());
        Assert.Equal(1.0, _display.WindowsDimming(Mag)); // no reason to dim through Windows
    }

    [Fact]
    public async Task A_monitor_that_ignores_brightness_twice_gets_Windows_dimming_and_the_phone_is_told()
    {
        await _display.StartAsync();
        _backend.IgnoreWrites.Add(Mag); // says "OK" and changes nothing (e.g. a picture mode that locks brightness)

        Assert.True((await Run("display.setBrightness", new { monitor = Mag, value = 40 })).IsOk);
        await _display.FlushAsync();
        var mag = MonitorJson(Mag);
        Assert.Equal("monitor", mag.GetProperty("brightnessVia").GetString());
        Assert.Contains("brightness reads 80, not 40", mag.GetProperty("verifyDetail").GetString(), StringComparison.Ordinal);

        // The second time, "auto" stops using it: the slider dims through Windows, at the brightness asked for.
        Assert.True((await Run("display.setBrightness", new { monitor = Mag, value = 60 })).IsOk);
        await _display.FlushAsync();
        mag = MonitorJson(Mag);
        Assert.Equal("windows", mag.GetProperty("brightnessVia").GetString());
        Assert.Equal("auto", mag.GetProperty("brightnessMethod").GetString());
        Assert.True(mag.GetProperty("brightnessIgnored").GetBoolean());
        Assert.Equal(60, mag.GetProperty("brightness").GetInt32());
        Assert.Equal(JsonValueKind.Null, mag.GetProperty("verified").ValueKind); // the old "didn't confirm" is gone
        Assert.True(GammaRamp.Matches(_gamma.Ramp(MagDisplay), GammaRamp.Scale(_magBase, 0.6)));

        // Next slider moves go to Windows dimming only.
        var ddcWrites = _backend.Writes.Count;
        Assert.True((await Run("display.setBrightness", new { monitor = Mag, value = 75 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(ddcWrites, _backend.Writes.Count);
        Assert.True(GammaRamp.Matches(_gamma.Ramp(MagDisplay), GammaRamp.Scale(_magBase, 0.75)));

        // Remembered across restarts.
        Assert.Contains(Mag, File.ReadAllText(_dir.Paths.Display), StringComparison.Ordinal);

        // "Find screens again" (after changing the monitor's menu) tries its own brightness again, and the colour
        // table goes back exactly.
        _backend.IgnoreWrites.Clear();
        Assert.True((await Run("display.refresh", new { })).IsOk);
        mag = MonitorJson(Mag);
        Assert.Equal("monitor", mag.GetProperty("brightnessVia").GetString());
        Assert.False(mag.GetProperty("brightnessIgnored").GetBoolean());
        Assert.Equal(_magBase, _gamma.Ramp(MagDisplay));
    }

    [Fact]
    public async Task Windows_dimming_goes_as_far_as_Windows_allows_says_so_and_comes_back_exactly()
    {
        await _display.StartAsync();
        var old = MonitorJson(Old);
        Assert.Equal("windows", old.GetProperty("brightnessVia").GetString()); // no DDC/CI, still a slider
        Assert.Equal(100, old.GetProperty("brightness").GetInt32());
        Assert.Equal(["auto", "windows"], old.GetProperty("brightnessMethods").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(JsonValueKind.Null, MonitorJson(Virtual).GetProperty("brightnessVia").ValueKind);
        Assert.Equal(JsonValueKind.Null, MonitorJson(Virtual).GetProperty("brightness").ValueKind);

        // 10 %: Windows refuses anything below 50 % here, so 50 % it is, and the phone is told the limit.
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 10 })).IsOk);
        await _display.FlushAsync();
        old = MonitorJson(Old);
        Assert.Equal(50, old.GetProperty("brightness").GetInt32());
        Assert.Equal(50, old.GetProperty("windowsFloor").GetInt32());
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(_oldBase, 0.5)));

        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 70 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(70, MonitorJson(Old).GetProperty("brightness").GetInt32());
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(_oldBase, 0.7)));

        // 100 %: the exact table from before.
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 100 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(100, MonitorJson(Old).GetProperty("brightness").GetInt32());
        Assert.Equal(_oldBase, _gamma.Ramp(OldDisplay));
        Assert.Equal(1.0, _display.WindowsDimming(Old));

        // "All screens" moves each one its own way.
        Assert.True((await Run("display.setBrightness", new { monitor = "all", value = 60 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(60u, _backend.Value(Mag, MccsCapabilities.Brightness));
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(_oldBase, 0.6)));
        Assert.Equal(_magBase, _gamma.Ramp(MagDisplay));
    }

    [Fact]
    public async Task You_can_pick_how_each_screen_is_dimmed()
    {
        await _display.StartAsync();
        Assert.Equal(["auto", "monitor", "windows"], MonitorJson(Mag).GetProperty("brightnessMethods").EnumerateArray().Select(m => m.GetString()));

        // A monitor that takes the value but doesn't change (only your eyes can tell): pick Windows dimming.
        Assert.True((await Run("display.setBrightnessMethod", new { monitor = Mag, method = "windows" })).IsOk);
        Assert.Equal("windows", MonitorJson(Mag).GetProperty("brightnessVia").GetString());
        Assert.True((await Run("display.setBrightness", new { monitor = Mag, value = 55 })).IsOk);
        await _display.FlushAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(MagDisplay), GammaRamp.Scale(_magBase, 0.55)));
        Assert.Equal(80u, _backend.Value(Mag, MccsCapabilities.Brightness)); // the backlight setting isn't touched

        // Back to the monitor's own brightness: the colour table goes back exactly.
        Assert.True((await Run("display.setBrightnessMethod", new { monitor = Mag, method = "monitor" })).IsOk);
        await _display.FlushAsync();
        Assert.Equal("monitor", MonitorJson(Mag).GetProperty("brightnessVia").GetString());
        Assert.Equal(80, MonitorJson(Mag).GetProperty("brightness").GetInt32());
        Assert.Equal(_magBase, _gamma.Ramp(MagDisplay));

        Assert.Equal("no_ddc", (await Run("display.setBrightnessMethod", new { monitor = Old, method = "monitor" })).Error);
        Assert.Equal("not_supported", (await Run("display.setBrightnessMethod", new { monitor = Virtual, method = "windows" })).Error);
        Assert.Equal("invalid_args", (await Run("display.setBrightnessMethod", new { monitor = Mag, method = "sideways" })).Error);
        Assert.Equal("unknown_monitor", (await Run("display.setBrightnessMethod", new { monitor = "nope", method = "auto" })).Error);

        // Privacy mode holds the screens: brightness and its method wait.
        _display.Lock("privacy");
        Assert.Equal("privacy_on", (await Run("display.setBrightness", new { monitor = Old, value = 60 })).Error);
        Assert.Equal("privacy_on", (await Run("display.setBrightnessMethod", new { monitor = Mag, method = "windows" })).Error);
        _display.Unlock();
    }

    [Fact]
    public async Task Windows_dimming_is_put_back_when_PocketPC_quits_and_applied_again_at_the_next_start()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 60 })).IsOk);
        await _display.FlushAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(_oldBase, 0.6)));

        _display.Dispose();
        Assert.Equal(_oldBase, _gamma.Ramp(OldDisplay)); // PocketPC's doing: gone when it quits

        using var remote = NewRemote();
        using var next = Create(remote);
        await next.StartAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(_oldBase, 0.6)));
        Assert.Equal(60, MonitorJson(Old, remote).GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task After_a_crash_or_in_safe_mode_Windows_dimming_is_put_back_instead()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 60 })).IsOk);
        await _display.FlushAsync();

        // PocketPC crashed (it never quit): the next start brings the screen back.
        using var remote = NewRemote();
        using var next = Create(remote, resetDimmingOnStart: true);
        await next.StartAsync();
        Assert.Equal(_oldBase, _gamma.Ramp(OldDisplay));
        Assert.Equal(1.0, next.WindowsDimming(Old));
        Assert.Equal(100, MonitorJson(Old, remote).GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task Windows_resetting_the_table_dims_it_again_but_another_programs_table_is_left_alone()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 60 })).IsOk);
        await _display.FlushAsync();

        // A display change put the normal table back: dimmed again after the scan.
        _gamma.SetRampFromOutside(OldDisplay, _oldBase);
        await _display.RescanAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(_oldBase, 0.6)));

        // Night light (or a colour tool) set its own table: not overwritten…
        var night = (ushort[])_oldBase.Clone();
        for (var i = 512; i < 768; i++)
        {
            night[i] = (ushort)(night[i] / 2);
        }

        _gamma.SetRampFromOutside(OldDisplay, night);
        var writes = _gamma.GammaWrites.Count;
        await _display.RescanAsync();
        Assert.Equal(writes, _gamma.GammaWrites.Count);

        // …and the next slider move dims from it, keeping its colours.
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 50 })).IsOk);
        await _display.FlushAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(OldDisplay), GammaRamp.Scale(night, 0.5)));
    }

    [Fact]
    public async Task The_ways_back_after_a_lockout_undo_Windows_dimming()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Old, value = 60 })).IsOk);
        await _display.FlushAsync();

        var said = await new CompanionSafetyActions(null, _display, null, null, null).RestoreDisplayAsync("test");

        Assert.Contains("Windows dimming off on 1 screen", said, StringComparison.Ordinal);
        Assert.Equal(_oldBase, _gamma.Ramp(OldDisplay));
        Assert.Equal(100, MonitorJson(Old).GetProperty("brightness").GetInt32());
    }

    [Fact]
    public void Display_json_keeps_the_choices_and_a_broken_file_is_set_aside()
    {
        var store = new DisplayStore(_dir.Paths.Display);
        store.Methods["x"] = BrightnessMethod.Windows;
        store.IgnoresBrightness.Add("y");
        store.Dimming["z"] = new SavedDimming { Level = 0.6, Base = GammaRamp.ToBase64(_oldBase) };
        store.Save();

        var loaded = new DisplayStore(_dir.Paths.Display);
        Assert.Equal(BrightnessMethod.Windows, loaded.ChoiceFor("x"));
        Assert.Equal(BrightnessMethod.Auto, loaded.ChoiceFor("y"));
        Assert.Contains("y", loaded.IgnoresBrightness);
        Assert.Equal(0.6, loaded.Dimming["z"].Level);

        File.WriteAllText(_dir.Paths.Display, "{ not json");
        var broken = new DisplayStore(_dir.Paths.Display);
        Assert.NotNull(broken.LoadError);
        Assert.True(File.Exists(_dir.Paths.Display + ".bad"));
    }

    private DisplayController Create(RemoteControl remote, bool resetDimmingOnStart = false) =>
        new(_backend, remote, writeGap: TimeSpan.FromMilliseconds(2), gamma: _gamma, settingsPath: _dir.Paths.Display,
            resetDimmingOnStart: resetDimmingOnStart);

    private RemoteControl NewRemote()
    {
        var n = _remotes++;
        var devices = new DeviceStore(Path.Combine(_dir.Paths.Root, $"devices-{n}.json"));
        devices.Add(_phone);
        return new RemoteControl(devices, new CommandLog(Path.Combine(_dir.Paths.Root, $"commands-{n}.log")));
    }

    private JsonElement MonitorJson(string id, RemoteControl? remote = null) =>
        (remote ?? _remote).State.Snapshot()[DisplayController.Section].GetProperty("monitors").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == id);

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);
}
