using System.Text.Json;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Display;

namespace PocketPC.Core.Tests;

public class MccsCapabilitiesTests
{
    [Fact]
    public void Parses_a_spaced_capabilities_string()
    {
        var caps = MccsCapabilities.Parse("(prot(monitor)type(lcd)model(MAG242F)cmds(01 02 03 07 0C E3 F3)vcp(02 04 05 08 10 12 14(05 06 08 0B) 16 18 1A 52 60(11 12 0F) 62 AC AE B2 B6 C6 C8 C9 D6(01 05) DF)mswhql(1)mccs_ver(2.2))");
        Assert.Equal("MAG242F", caps.Model);
        Assert.True(caps.Supports(MccsCapabilities.Brightness));
        Assert.True(caps.Supports(MccsCapabilities.Contrast));
        Assert.Equal([0x11u, 0x12u, 0x0Fu], caps.ValuesOf(0x60));
        Assert.Equal(MccsCapabilities.PowerOff, caps.PowerOffValue()); // lists 01 and 05 only
    }

    [Fact]
    public void Parses_a_compact_capabilities_string()
    {
        var caps = MccsCapabilities.Parse("(prot(monitor)type(LCD)vcp(021012D6(010405)60(0F11))mccs_ver(2.1))");
        Assert.True(caps.Supports(0x10));
        Assert.True(caps.Supports(0x12));
        Assert.Equal([0x01u, 0x04u, 0x05u], caps.ValuesOf(0xD6));
        Assert.Equal(MccsCapabilities.PowerStandby, caps.PowerOffValue());
    }

    [Fact]
    public void No_power_code_means_no_power_off()
    {
        Assert.Null(MccsCapabilities.Parse("(vcp(10 12))").PowerOffValue());
        Assert.Null(MccsCapabilities.Parse("(vcp(10 D6(01)))").PowerOffValue());
        Assert.Equal(MccsCapabilities.PowerStandby, MccsCapabilities.Parse("(vcp(10 D6))").PowerOffValue());
    }

    [Fact]
    public void Ignores_vcpname_and_survives_garbage()
    {
        var caps = MccsCapabilities.Parse("(vcpname(10(Brightness))vcp(12)");
        Assert.True(caps.Supports(0x12));
        Assert.False(caps.Supports(0x10));
        Assert.False(MccsCapabilities.Parse(null).HasVcpList);
        Assert.False(MccsCapabilities.Parse("((((").HasVcpList);
        Assert.False(MccsCapabilities.Parse("vcp(").HasVcpList);
    }
}

public sealed class DisplayControllerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeDisplays _backend = new();
    private readonly RemoteControl _remote;
    private readonly DisplayController _display;
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    public DisplayControllerTests()
    {
        var devices = new DeviceStore(_dir.Paths.Devices);
        devices.Add(_phone);
        _remote = new RemoteControl(devices, new CommandLog(_dir.Paths.CommandLog));
        _backend.Monitors.Add(new MonitorScan
        {
            Id = "mon-a",
            Name = "Dell U2723QE",
            Primary = true,
            Connection = "DisplayPort",
            Ddc = true,
            Brightness = new VcpReading(70, 100),
            Contrast = new VcpReading(75, 100),
            PowerOffValue = MccsCapabilities.PowerStandby,
            PoweredOn = true,
        });
        _backend.Monitors.Add(new MonitorScan
        {
            Id = "mon-b",
            Name = "BenQ GW2480",
            Left = 2560,
            Connection = "HDMI",
            Ddc = true,
            Brightness = new VcpReading(128, 255), // not every monitor counts to 100
            PowerOffValue = null,
        });
        _backend.Monitors.Add(new MonitorScan
        {
            Id = "mon-c",
            Name = "MSI MAG 242F",
            Left = -1920,
            Connection = "HDMI",
            Ddc = false,
            NoDdcReason = "no_handle",
        });
        _display = new DisplayController(_backend, _remote, writeGap: TimeSpan.FromMilliseconds(5));
    }

    public void Dispose()
    {
        _display.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private JsonElement Section() => _remote.State.Snapshot()[DisplayController.Section];

    private JsonElement MonitorJson(string id) =>
        Section().GetProperty("monitors").EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);

    private Task<RemoteReply> Run(string action, object args) =>
        _remote.Commands.ExecuteAsync(_phone, null, action, JsonSerializer.SerializeToElement(args), CancellationToken.None);

    [Fact]
    public async Task Publishes_monitors_in_percent_primary_first()
    {
        await _display.StartAsync();

        var monitors = Section().GetProperty("monitors").EnumerateArray().Select(m => m.GetProperty("id").GetString()).ToList();
        Assert.Equal(["mon-a", "mon-c", "mon-b"], monitors);
        Assert.Equal(70, MonitorJson("mon-a").GetProperty("brightness").GetInt32());
        Assert.Equal(50, MonitorJson("mon-b").GetProperty("brightness").GetInt32()); // 128 of 255
        Assert.Equal(JsonValueKind.Null, MonitorJson("mon-b").GetProperty("contrast").ValueKind);
        Assert.False(MonitorJson("mon-b").GetProperty("canTurnOff").GetBoolean());
        Assert.False(MonitorJson("mon-c").GetProperty("ddc").GetBoolean());
        Assert.Equal("no_handle", MonitorJson("mon-c").GetProperty("noDdcReason").GetString());
        Assert.False(Section().GetProperty("scanning").GetBoolean());
    }

    [Fact]
    public async Task A_change_is_only_confirmed_when_the_monitor_reports_it_back()
    {
        await _display.StartAsync();

        Assert.True((await Run("display.setBrightness", new { monitor = "mon-a", value = 40 })).IsOk);
        await _display.FlushAsync();
        Assert.Equal("confirmed", MonitorJson("mon-a").GetProperty("verified").GetString());

        // A new value isn't "confirmed" by the last one's read-back: unverified until the monitor reports it.
        _backend.WriteDelay = TimeSpan.FromSeconds(1);
        Assert.True((await Run("display.setBrightness", new { monitor = "mon-a", value = 45 })).IsOk);
        Assert.Equal(JsonValueKind.Null, MonitorJson("mon-a").GetProperty("verified").ValueKind);
        await _display.FlushAsync();
        Assert.Equal("confirmed", MonitorJson("mon-a").GetProperty("verified").GetString());
        _backend.WriteDelay = TimeSpan.Zero;

        // The monitor says "OK" to the write but doesn't change: the phone shows what it really is, and why.
        _backend.IgnoreWrites.Add("mon-a");
        Assert.True((await Run("display.setBrightness", new { monitor = "mon-a", value = 10 })).IsOk);
        await _display.FlushAsync();
        var monitor = MonitorJson("mon-a");
        Assert.Equal("not_confirmed", monitor.GetProperty("verified").GetString());
        Assert.Contains("brightness reads 45, not 10", monitor.GetProperty("verifyDetail").GetString(), StringComparison.Ordinal);
        Assert.Equal(45, monitor.GetProperty("brightness").GetInt32()); // what the monitor says, not what was asked

        // A monitor that doesn't answer at all isn't "confirmed" either.
        _backend.IgnoreWrites.Clear();
        _backend.Silent.Add("mon-a");
        Assert.True((await Run("display.setContrast", new { monitor = "mon-a", value = 30 })).IsOk);
        await _display.FlushAsync();
        monitor = MonitorJson("mon-a");
        Assert.Equal("not_confirmed", monitor.GetProperty("verified").GetString());
        Assert.Contains("no answer when asked for contrast", monitor.GetProperty("verifyDetail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_monitor_that_did_not_answer_DDC_CI_is_asked_again_and_appears_when_it_does()
    {
        var devices = new DeviceStore(Path.Combine(_dir.Paths.Root, "retry-devices.json"));
        using var remote = new RemoteControl(devices, new CommandLog(Path.Combine(_dir.Paths.Root, "retry-log.txt")));
        var delay = TimeSpan.FromMilliseconds(150);
        using var display = new DisplayController(_backend, remote, writeGap: TimeSpan.FromMilliseconds(5), ddcRetryDelays: [delay, delay, delay]);
        JsonElement Msi() => remote.State.Snapshot()[DisplayController.Section].GetProperty("monitors").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == "mon-c");

        await display.StartAsync();
        Assert.False(Msi().GetProperty("ddc").GetBoolean());
        Assert.True(Msi().GetProperty("ddcRetrying").GetBoolean()); // the phone says "asking again…", not "no DDC/CI"
        var scans = _backend.Scans;

        // It answers on the next try (it was waking up, or the GPU driver was busy).
        _backend.Monitors[2] = _backend.Monitors[2] with { Ddc = true, NoDdcReason = null, Brightness = new VcpReading(50, 100) };
        for (var i = 0; i < 200 && !Msi().GetProperty("ddc").GetBoolean(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(Msi().GetProperty("ddc").GetBoolean());
        Assert.False(Msi().GetProperty("ddcRetrying").GetBoolean());
        Assert.Equal(50, Msi().GetProperty("brightness").GetInt32());
        await Task.Delay(delay * 3);
        Assert.Equal(scans + 1, _backend.Scans); // nothing left to ask: no more scans
    }

    [Fact]
    public async Task A_monitor_that_never_answers_is_asked_a_few_times_then_left_alone()
    {
        var devices = new DeviceStore(Path.Combine(_dir.Paths.Root, "retry-devices.json"));
        using var remote = new RemoteControl(devices, new CommandLog(Path.Combine(_dir.Paths.Root, "retry-log.txt")));
        var delay = TimeSpan.FromMilliseconds(40);
        using var display = new DisplayController(_backend, remote, writeGap: TimeSpan.FromMilliseconds(5), ddcRetryDelays: [delay, delay]);

        await display.StartAsync();
        var scans = _backend.Scans;

        // Two more scans 40 ms apart (waited for, as a busy test machine can be slow), then no more.
        for (var i = 0; i < 500 && _backend.Scans < scans + 2; i++)
        {
            await Task.Delay(10);
        }

        await Task.Delay(delay * 6);
        Assert.Equal(scans + 2, _backend.Scans);
        var msi = remote.State.Snapshot()[DisplayController.Section].GetProperty("monitors").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == "mon-c");
        Assert.False(msi.GetProperty("ddc").GetBoolean());
        Assert.False(msi.GetProperty("ddcRetrying").GetBoolean()); // final: the phone shows the reason and the fix
        Assert.Equal("no_handle", msi.GetProperty("noDdcReason").GetString());
    }

    [Fact]
    public async Task Brightness_is_converted_to_the_monitors_own_scale()
    {
        await _display.StartAsync();

        Assert.True((await Run("display.setBrightness", new { monitor = "mon-b", value = 40 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(("mon-b", MccsCapabilities.Brightness, 102u), Assert.Single(_backend.Writes));
        Assert.Equal(40, MonitorJson("mon-b").GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task All_monitors_skips_the_ones_without_ddc()
    {
        await _display.StartAsync();

        Assert.True((await Run("display.setBrightness", new { monitor = "all", value = 0 })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(["mon-a", "mon-b"], _backend.Writes.Select(w => w.Id).Order());
        Assert.All(_backend.Writes, w => Assert.Equal(0u, w.Value));
    }

    [Fact]
    public async Task Clear_errors_for_monitors_that_cannot_do_it()
    {
        await _display.StartAsync();

        Assert.Equal("no_ddc", (await Run("display.setBrightness", new { monitor = "mon-c", value = 10 })).Error);
        Assert.Equal("not_supported", (await Run("display.setContrast", new { monitor = "mon-b", value = 10 })).Error);
        Assert.Equal("not_supported", (await Run("display.setPower", new { monitor = "mon-b", on = false })).Error);
        Assert.Equal("unknown_monitor", (await Run("display.setBrightness", new { monitor = "nope", value = 10 })).Error);
        Assert.Equal("invalid_args", (await Run("display.setBrightness", new { monitor = "mon-a", value = 101 })).Error);
        Assert.Empty(_backend.Writes);
    }

    [Fact]
    public async Task Dragging_a_slider_writes_only_the_latest_value()
    {
        await _display.StartAsync();
        _backend.WriteDelay = TimeSpan.FromMilliseconds(100);

        for (var v = 0; v <= 100; v += 5)
        {
            _display.SetLevel("mon-a", MccsCapabilities.Brightness, v);
        }

        await _display.FlushAsync();
        var writes = _backend.Writes.Where(w => w.Id == "mon-a").ToList();
        Assert.True(writes.Count <= 3, $"{writes.Count} writes");
        Assert.Equal(100u, writes[^1].Value);
    }

    [Fact]
    public async Task Power_off_uses_the_monitors_off_value_and_on_uses_01()
    {
        await _display.StartAsync();

        Assert.True((await Run("display.setPower", new { monitor = "mon-a", on = false })).IsOk);
        await _display.FlushAsync();
        Assert.False(MonitorJson("mon-a").GetProperty("on").GetBoolean());

        Assert.True((await Run("display.setPower", new { monitor = "mon-a", on = true })).IsOk);
        await _display.FlushAsync();

        Assert.Equal(
            [("mon-a", MccsCapabilities.PowerMode, MccsCapabilities.PowerStandby), ("mon-a", MccsCapabilities.PowerMode, MccsCapabilities.PowerOn)],
            _backend.Writes);
    }

    [Fact]
    public async Task A_refused_write_is_reported_and_cleared_by_the_next_good_one()
    {
        await _display.StartAsync();
        _backend.Refuse = true;
        _display.SetLevel("mon-a", MccsCapabilities.Brightness, 10);
        await _display.FlushAsync();
        Assert.Equal("no_reply", MonitorJson("mon-a").GetProperty("error").GetString());

        _backend.Refuse = false;
        _display.SetLevel("mon-a", MccsCapabilities.Brightness, 20);
        await _display.FlushAsync();
        Assert.Equal(JsonValueKind.Null, MonitorJson("mon-a").GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task Display_changes_trigger_a_rescan()
    {
        await _display.StartAsync();
        _backend.Monitors.RemoveAll(m => m.Id == "mon-b");

        _backend.RaiseChanged();
        for (var i = 0; i < 100 && _display.Monitors.Count != 2; i++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(2, _display.Monitors.Count);
    }

    [Fact]
    public async Task Refresh_command_rescans()
    {
        await _display.StartAsync();
        _backend.Monitors.Clear();
        Assert.True((await Run("display.refresh", new { })).IsOk);
        Assert.Empty(Section().GetProperty("monitors").EnumerateArray());
        Assert.Equal(2, _backend.Scans);
    }
}
