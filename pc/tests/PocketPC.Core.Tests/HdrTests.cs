using System.Text.Json;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Core.Tests;

/// <summary>
/// Brightness and streaming with Windows HDR, simulated like the MSI MAG 242F (no DDC/CI) on the RX 580: with HDR on,
/// Windows ignores the colour table (it still "takes" it and reads it back), so the slider has to lower Windows' SDR
/// content brightness instead; with HDR off the colour table works, down to 50 % (Windows' default limit). The
/// simulated Windows keeps the SDR content brightness only while HDR is on. Everything is put back exactly: at 100 %,
/// with no phone connected, after a crash, when PocketPC quits, and with the emergency stop. Windows HDR switched off
/// for an SDR stream or privacy mode comes back on, also after a crash.
/// </summary>
public sealed class HdrTests : IDisposable
{
    private const string Screen = "mon-mag";
    private const string Gdi = @"\\.\DISPLAY1";

    private readonly TempDir _dir = new();
    private readonly FakeDisplays _backend = new();
    private readonly FakePrivacyBackend _gamma = new() { GammaSupported = true, MinLevel = 0.5 };
    private readonly FakeColorMode _color = new();
    private readonly FakeGammaRange _range = new();
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Redmi",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly RemoteControl _remote;
    private readonly DisplayController _display;
    private readonly ushort[] _base;
    private int _remotes;

    // The phone that moves the slider is watching (as in real use). Without it, "no phone for 150 ms" puts the dimming
    // back while a slow test machine is still between its steps. The no-phone test lets go of it.
    private readonly IDisposable _watching;

    public HdrTests()
    {
        _remote = NewRemote();
        _backend.Monitors.Add(new MonitorScan
        {
            Id = Screen,
            Name = "MSI MAG 242F",
            Primary = true,
            Connection = "HDMI",
            GdiDevice = Gdi,
            Ddc = false,
            NoDdcReason = "no_handle",
        });
        _color.Screens[Gdi] = new FakeColorMode.State { HdrSupported = true, HdrOn = true, SdrWhite = 200 };
        _base = _gamma.Ramp(Gdi);
        _display = Create(_remote);
        _watching = _remote.State.Subscribe(_phone);
    }

    public void Dispose()
    {
        _display.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task With_HDR_on_the_slider_lowers_the_SDR_content_brightness_and_leaves_the_colour_table_alone()
    {
        await _display.StartAsync();
        var json = MonitorJson();
        Assert.Equal("hdr", json.GetProperty("colorMode").GetString());
        Assert.Equal(200, json.GetProperty("sdrWhiteNits").GetInt32());
        Assert.Equal("windows", json.GetProperty("brightnessVia").GetString());

        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(100, _color.Screens[Gdi].SdrWhite); // read back by PocketPC before it counted
        Assert.Equal(_base, _gamma.Ramp(Gdi)); // the colour table would "work" and read back, but does nothing in HDR
        json = MonitorJson();
        Assert.Equal("sdrWhite", json.GetProperty("dimmingWay").GetString());
        Assert.Equal(50, json.GetProperty("brightness").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("windowsError").ValueKind);

        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 100 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite); // exactly what it was
        Assert.Equal(1.0, _display.WindowsDimming(Screen));
    }

    [Fact]
    public async Task With_HDR_on_the_slider_stops_at_Windows_lowest_SDR_content_brightness()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 20 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(DisplayController.LowestSdrWhite, _color.Screens[Gdi].SdrWhite);
        var json = MonitorJson();
        Assert.Equal(40, json.GetProperty("brightness").GetInt32()); // 80 of 200 nits: what it really is
        Assert.Equal(40, json.GetProperty("windowsFloor").GetInt32());
    }

    [Fact]
    public async Task A_refused_SDR_content_brightness_is_reported_and_not_claimed()
    {
        await _display.StartAsync();
        _color.Screens[Gdi].RefuseSdrWhite = true;

        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);
        var json = MonitorJson();
        Assert.Equal("sdr_white_refused", json.GetProperty("windowsError").GetString());
        Assert.Equal(100, json.GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task In_SDR_the_colour_table_is_used_as_far_as_Windows_takes_it()
    {
        _color.Screens[Gdi].HdrOn = false;
        await _display.StartAsync();

        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 30 })).IsOk);
        await _display.FlushAsync();

        Assert.True(GammaRamp.Matches(_gamma.Ramp(Gdi), GammaRamp.Scale(_base, 0.5))); // Windows refused darker tables
        var json = MonitorJson();
        Assert.Equal("colorTable", json.GetProperty("dimmingWay").GetString());
        Assert.Equal("sdr", json.GetProperty("colorMode").GetString());
        Assert.Equal(50, json.GetProperty("brightness").GetInt32());
        Assert.Equal(50, json.GetProperty("windowsFloor").GetInt32());
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);
    }

    [Fact]
    public async Task Switching_HDR_on_or_off_moves_the_dimming_to_the_way_that_works_and_keeps_the_level()
    {
        _color.Screens[Gdi].HdrOn = false;
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 60 })).IsOk);
        await _display.FlushAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(Gdi), GammaRamp.Scale(_base, 0.6)));

        // You (or a game) switch HDR on: the table is put back and the SDR content brightness lowered instead.
        _color.Screens[Gdi].HdrOn = true;
        await CheckAsync();
        Assert.Equal(_base, _gamma.Ramp(Gdi));
        Assert.Equal(120, _color.Screens[Gdi].SdrWhite);
        Assert.Equal(60, MonitorJson().GetProperty("brightness").GetInt32());
        Assert.Equal("sdrWhite", MonitorJson().GetProperty("dimmingWay").GetString());

        // HDR off again: the colour table again. Windows can't take the SDR content brightness back while HDR is off…
        _color.Screens[Gdi].HdrOn = false;
        await CheckAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(Gdi), GammaRamp.Scale(_base, 0.6)));
        Assert.Equal(60, MonitorJson().GetProperty("brightness").GetInt32());

        // …so it's remembered: once HDR is on again, it's dimmed from the real 200 nits, not from the lowered value.
        _color.Screens[Gdi].HdrOn = true;
        await CheckAsync();
        Assert.Equal(_base, _gamma.Ramp(Gdi));
        Assert.Equal(120, _color.Screens[Gdi].SdrWhite);

        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 100 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);
        Assert.Equal(_base, _gamma.Ramp(Gdi));
    }

    [Fact]
    public async Task An_SDR_content_brightness_left_lowered_while_HDR_was_off_is_put_back_when_HDR_is_on_again()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        _color.Screens[Gdi].HdrOn = false;
        await CheckAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 100 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(_base, _gamma.Ramp(Gdi));
        Assert.Equal(100, _color.Screens[Gdi].SdrWhite); // Windows didn't take it with HDR off

        _color.Screens[Gdi].HdrOn = true;
        await CheckAsync();
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);
    }

    [Fact]
    public async Task No_phone_for_a_while_puts_the_dimming_back_exactly()
    {
        await _display.StartAsync();
        var live = _remote.State.Subscribe(_phone);
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        await Task.Delay(400); // a phone is connected: nothing goes back
        Assert.Equal(100, _color.Screens[Gdi].SdrWhite);

        live.Dispose();
        _watching.Dispose();
        await WaitUntil(() => _color.Screens[Gdi].SdrWhite == 200);
        await _display.FlushAsync();
        Assert.Equal(100, MonitorJson().GetProperty("brightness").GetInt32());
        Assert.Equal(_base, _gamma.Ramp(Gdi));
    }

    [Fact]
    public async Task After_a_crash_the_SDR_content_brightness_is_put_back()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        // PocketPC crashed (it never quit): the next start brings the screen back instead of dimming it again.
        using var remote = NewRemote();
        using var next = Create(remote, resetDimmingOnStart: true);
        await next.StartAsync();
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);
        Assert.Equal(1.0, next.WindowsDimming(Screen));
    }

    [Fact]
    public async Task Quitting_puts_the_SDR_content_brightness_back_and_the_next_start_applies_it_again()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        _display.Dispose();
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);

        using var remote = NewRemote();
        using var next = Create(remote);
        await next.StartAsync();
        await next.FlushAsync();
        Assert.Equal(100, _color.Screens[Gdi].SdrWhite);
        Assert.Equal(50, MonitorJson(remote).GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task An_SDR_stream_switches_HDR_off_and_back_on_after_it_ends()
    {
        await _display.StartAsync();
        var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false, CleanSdr: true));
        await WaitUntil(() => !_color.Screens[Gdi].HdrOn && MonitorJson().GetProperty("hdrHeldBy").ValueKind == JsonValueKind.Array);
        Assert.Equal("stream", Assert.Single(MonitorJson().GetProperty("hdrHeldBy").EnumerateArray()).GetString());
        Assert.Contains("\"hdrOff\"", File.ReadAllText(_dir.Paths.Display), StringComparison.Ordinal); // remembered for a crash

        // While it streams in SDR: the colour table dims the screen (applied after capture: the stream stays normal).
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();
        Assert.True(GammaRamp.Matches(_gamma.Ramp(Gdi), GammaRamp.Scale(_base, 0.5)));
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);

        stream.Dispose();
        await WaitUntil(() => _color.Screens[Gdi].HdrOn);
        await WaitUntil(() => _color.Screens[Gdi].SdrWhite == 100);
        await _display.FlushAsync();
        Assert.Equal(_base, _gamma.Ramp(Gdi));
        Assert.Equal(50, MonitorJson().GetProperty("brightness").GetInt32()); // the setting survived both switches
        Assert.Equal(JsonValueKind.Null, MonitorJson().GetProperty("hdrHeldBy").ValueKind);
        Assert.Equal(2, _color.Screens[Gdi].HdrSwitches);
    }

    [Fact]
    public async Task HDR_that_was_off_is_never_switched_on()
    {
        _color.Screens[Gdi].HdrOn = false;
        await _display.StartAsync();
        using (_remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false, CleanSdr: true)))
        {
            await Task.Delay(200);
        }

        await Task.Delay(400);
        Assert.False(_color.Screens[Gdi].HdrOn);
        Assert.Equal(0, _color.Screens[Gdi].HdrSwitches);
    }

    [Fact]
    public async Task A_stream_without_clean_SDR_leaves_HDR_alone()
    {
        await _display.StartAsync();
        using (_remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: true)))
        {
            await Task.Delay(300);
            Assert.True(_color.Screens[Gdi].HdrOn);
        }

        Assert.Equal(0, _color.Screens[Gdi].HdrSwitches);
    }

    [Fact]
    public async Task If_PocketPC_stops_while_HDR_is_off_the_next_start_switches_it_back_on()
    {
        await _display.StartAsync();
        _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false, CleanSdr: true));
        await WaitUntil(() => !_color.Screens[Gdi].HdrOn);

        // Killed or crashed: nothing switched HDR back on. The next start does, from display.json.
        using var remote = NewRemote();
        using var next = Create(remote, resetDimmingOnStart: true);
        await next.StartAsync();
        Assert.True(_color.Screens[Gdi].HdrOn);
        Assert.False(next.HoldsHdrOff(DisplayController.StreamOwner));
    }

    [Fact]
    public async Task Privacy_mode_and_a_stream_share_the_switch_and_HDR_comes_back_when_both_are_done()
    {
        await _display.StartAsync();
        Assert.Equal(1, await _display.HoldHdrOffAsync(DisplayController.PrivacyOwner));
        Assert.False(_color.Screens[Gdi].HdrOn);

        var stream = _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false, CleanSdr: true));
        await WaitUntil(() => _display.HoldsHdrOff(DisplayController.StreamOwner));
        stream.Dispose();
        await WaitUntil(() => !_display.HoldsHdrOff(DisplayController.StreamOwner));
        Assert.False(_color.Screens[Gdi].HdrOn); // privacy mode still needs it off

        Assert.Equal(1, await _display.ReleaseHdrAsync(DisplayController.PrivacyOwner));
        Assert.True(_color.Screens[Gdi].HdrOn);
        Assert.Equal(2, _color.Screens[Gdi].HdrSwitches);
    }

    [Fact]
    public async Task Privacy_mode_switches_HDR_off_on_screens_it_hides_with_the_colour_table_and_back_on_after()
    {
        var privacyBackend = _gamma;
        using var privacy = new PrivacyController(_display, privacyBackend, _remote, _dir.Paths.Privacy);
        await _display.StartAsync();

        Assert.True((await privacy.SetAsync(true, "Redmi")).Changed);
        Assert.False(_color.Screens[Gdi].HdrOn); // a colour table hides nothing while HDR is on
        Assert.True(_display.HoldsHdrOff(DisplayController.PrivacyOwner));

        Assert.True((await privacy.SetAsync(false, "Redmi")).Changed);
        Assert.True(_color.Screens[Gdi].HdrOn);
        Assert.Equal(_base, _gamma.Ramp(Gdi));
    }

    [Fact]
    public async Task The_emergency_stop_switches_HDR_back_on_and_puts_the_dimming_back()
    {
        await _display.StartAsync();
        _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false, CleanSdr: true));
        await WaitUntil(() => !_color.Screens[Gdi].HdrOn);
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();

        var said = await new CompanionSafetyActions(null, _display, null, null, null).RestoreDisplayAsync("hotkey");

        Assert.Contains("HDR back on", said, StringComparison.Ordinal);
        Assert.Contains("Windows dimming off", said, StringComparison.Ordinal);
        Assert.True(_color.Screens[Gdi].HdrOn);
        Assert.Equal(_base, _gamma.Ramp(Gdi));
        Assert.Equal(200, _color.Screens[Gdi].SdrWhite);
        Assert.Equal(100, MonitorJson().GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task Whether_the_screen_got_darker_is_asked_once_per_way_and_kept()
    {
        await _display.StartAsync();
        Assert.True((await Run("display.setBrightness", new { monitor = Screen, value = 50 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal(JsonValueKind.Null, MonitorJson().GetProperty("dimmingConfirmed").ValueKind);

        Assert.True((await Run("display.confirmDimming", new { monitor = Screen, worked = false })).IsOk);
        Assert.False(MonitorJson().GetProperty("dimmingConfirmed").GetBoolean());

        // The colour table (HDR off) is a different way: asked again.
        _color.Screens[Gdi].HdrOn = false;
        await CheckAsync();
        Assert.Equal(JsonValueKind.Null, MonitorJson().GetProperty("dimmingConfirmed").ValueKind);
        Assert.True((await Run("display.confirmDimming", new { monitor = Screen, worked = true })).IsOk);
        Assert.True(MonitorJson().GetProperty("dimmingConfirmed").GetBoolean());

        // Kept across a restart; "Find screens again" asks again where the answer was no.
        using var remote = NewRemote();
        using var next = Create(remote);
        await next.StartAsync();
        Assert.True(MonitorJson(remote).GetProperty("dimmingConfirmed").GetBoolean());
        Assert.Equal("unknown_monitor", (await Run("display.confirmDimming", new { monitor = "nope", worked = true })).Error);
    }

    [Fact]
    public async Task Allowing_darker_dimming_asks_Windows_and_says_a_restart_is_needed()
    {
        await _display.StartAsync();
        Assert.Equal("default", Section().GetProperty("gammaRange").GetString());

        _range.Allow = false;
        Assert.Equal("not_allowed", (await Run("display.allowDarkerDimming", new { })).Error);
        Assert.Equal("default", Section().GetProperty("gammaRange").GetString());

        _range.Allow = true;
        var reply = await Run("display.allowDarkerDimming", new { });
        Assert.True(reply.IsOk);
        Assert.Equal("full", Section().GetProperty("gammaRange").GetString());
        Assert.True(Section().GetProperty("gammaRangeRestart").GetBoolean());
    }

    [Fact]
    public void The_SDR_stream_flag_only_counts_for_a_stream()
    {
        using var remote = NewRemote();
        using var tab = remote.State.Subscribe(_phone, new LiveOptions(Streaming: false, Overlay: false, CleanSdr: true));
        Assert.Equal(0, remote.State.CleanSdrCount);
        using var stream = remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: false, CleanSdr: true));
        Assert.Equal(1, remote.State.CleanSdrCount);
    }

    private async Task CheckAsync()
    {
        _display.CheckColorModes();
        await _display.FlushAsync();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private DisplayController Create(RemoteControl remote, bool resetDimmingOnStart = false) =>
        new(_backend, remote, writeGap: TimeSpan.FromMilliseconds(2), gamma: _gamma, settingsPath: _dir.Paths.Display,
            resetDimmingOnStart: resetDimmingOnStart, colorMode: _color, gammaRange: _range,
            restoreAfterDisconnect: TimeSpan.FromMilliseconds(150), colorCheckInterval: Timeout.InfiniteTimeSpan,
            streamHdrReleaseDelay: TimeSpan.FromMilliseconds(50), hdrSwitchWait: TimeSpan.FromMilliseconds(200));

    private RemoteControl NewRemote()
    {
        var n = _remotes++;
        var devices = new DeviceStore(Path.Combine(_dir.Paths.Root, $"devices-{n}.json"));
        devices.Add(_phone);
        return new RemoteControl(devices, new CommandLog(Path.Combine(_dir.Paths.Root, $"commands-{n}.log")));
    }

    private JsonElement Section(RemoteControl? remote = null) => (remote ?? _remote).State.Snapshot()[DisplayController.Section];

    private JsonElement MonitorJson(RemoteControl? remote = null) =>
        Section(remote).GetProperty("monitors").EnumerateArray().Single(m => m.GetProperty("id").GetString() == Screen);

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);
}

/// <summary>Windows HDR and SDR content brightness, like Windows: the SDR content brightness only takes while HDR is on.</summary>
internal sealed class FakeColorMode : IColorModeControl
{
    private readonly object _lock = new();

    public Dictionary<string, State> Screens { get; } = new(StringComparer.Ordinal);

    public DisplayColorMode? Read(string gdiDevice)
    {
        lock (_lock)
        {
            return Screens.TryGetValue(gdiDevice, out var s)
                ? new DisplayColorMode { HdrSupported = s.HdrSupported, HdrOn = s.HdrOn, SdrWhiteNits = s.SdrWhite, BitsPerChannel = s.HdrOn ? 10 : 8 }
                : null;
        }
    }

    public bool SetHdr(string gdiDevice, bool on)
    {
        lock (_lock)
        {
            if (!Screens.TryGetValue(gdiDevice, out var s) || !s.HdrSupported || s.RefuseHdr)
            {
                return false;
            }

            if (s.HdrOn != on)
            {
                s.HdrOn = on;
                s.HdrSwitches++;
            }

            return true;
        }
    }

    public bool SetSdrWhiteNits(string gdiDevice, int nits)
    {
        lock (_lock)
        {
            if (!Screens.TryGetValue(gdiDevice, out var s) || s.RefuseSdrWhite || !s.HdrOn)
            {
                return false;
            }

            s.SdrWhite = Math.Clamp(nits, 80, 480);
            return true;
        }
    }

    public sealed class State
    {
        public bool HdrSupported { get; set; }

        public bool HdrOn { get; set; }

        public int SdrWhite { get; set; } = 200;

        public bool RefuseSdrWhite { get; set; }

        public bool RefuseHdr { get; set; }

        public int HdrSwitches { get; set; }
    }
}

internal sealed class FakeGammaRange : IGammaRangeSetting
{
    public int? Current { get; set; }

    public bool RestartNeeded { get; set; }

    public bool Allow { get; set; } = true;

    public Task<bool> AllowFullRangeAsync()
    {
        if (Allow)
        {
            Current = 256;
            RestartNeeded = true;
        }

        return Task.FromResult(Allow);
    }
}
