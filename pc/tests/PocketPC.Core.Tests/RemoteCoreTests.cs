using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;

namespace PocketPC.Core.Tests;

public sealed class CommandLogTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static CommandLogEntry Entry(string action, string? args = null, string result = "ok") =>
        new(new DateTimeOffset(2026, 12, 3, 14, 2, 11, TimeSpan.FromHours(1)), "Redmi [3f9a1c2b]", "192.168.1.20", action, args, result, TimeSpan.FromMilliseconds(12.4));

    [Fact]
    public void Line_has_time_phone_address_action_arguments_result_and_duration()
    {
        Assert.Equal(
            "2026-12-03 14:02:11 +01:00 | Redmi [3f9a1c2b] | 192.168.1.20 | sound.setVolume {\"value\":30} | ok | 12 ms",
            CommandLog.Format(Entry("sound.setVolume", "{\"value\":30}")));
    }

    [Fact]
    public void Empty_arguments_are_left_out()
    {
        Assert.Equal(
            "2026-12-03 14:02:11 +01:00 | Redmi [3f9a1c2b] | 192.168.1.20 | ping | ok | 12 ms",
            CommandLog.Format(Entry("ping", "{}")));
    }

    [Fact]
    public void Lines_cannot_be_forged_or_flooded()
    {
        var line = CommandLog.Format(Entry("ping\n2026-01-01 | fake | line", new string('x', 5000)));
        Assert.DoesNotContain('\n', line);
        Assert.True(line.Length < CommandLog.MaxArgumentsLength + 300);
        Assert.Contains('…', line);
    }

    [Fact]
    public void Rotates_and_keeps_five_files()
    {
        var log = new CommandLog(_dir.Paths.CommandLog, maxFileBytes: 400);
        for (var i = 0; i < 100; i++)
        {
            log.Write(Entry("test.n" + i));
        }

        var files = log.ExistingFiles();
        Assert.Equal(CommandLog.FilesKept, files.Count);
        Assert.Equal(_dir.Paths.CommandLog, files[0]);
        Assert.All(files, f => Assert.True(new FileInfo(f).Length <= 400));
        Assert.Contains("test.n99 ", File.ReadAllText(files[0]));
        Assert.DoesNotContain("test.n0 ", string.Concat(files.Select(File.ReadAllText)));
        Assert.False(File.Exists(log.RotatedPath(CommandLog.FilesKept)));
    }

    [Fact]
    public void Raises_line_written()
    {
        var log = new CommandLog(_dir.Paths.CommandLog);
        string? seen = null;
        log.LineWritten += (_, line) => seen = line;
        log.Write(Entry("ping"));
        Assert.Contains("| ping |", seen);
    }
}

public sealed class RemoteCommandRouterTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly CommandLog _log;
    private readonly RemoteCommandRouter _router;
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    public RemoteCommandRouterTests()
    {
        _log = new CommandLog(_dir.Paths.CommandLog);
        _router = new RemoteCommandRouter(_log, time: _time);
        _router.Register("ping", _ => Task.FromResult(RemoteReply.Ok()));
    }

    public void Dispose() => _dir.Dispose();

    private Task<RemoteReply> Ping() => _router.ExecuteAsync(_phone, "10.0.0.2", "ping", null, CancellationToken.None);

    [Fact]
    public async Task Rate_limit_allows_a_burst_then_the_sustained_rate()
    {
        for (var i = 0; i < RemoteCommandRouter.BurstLimit; i++)
        {
            Assert.True((await Ping()).IsOk);
        }

        var refused = await Ping();
        Assert.Equal("rate_limited", refused.Error);
        Assert.Equal(429, refused.Status);

        _time.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < (int)RemoteCommandRouter.RefillPerSecond; i++)
        {
            Assert.True((await Ping()).IsOk);
        }

        Assert.False((await Ping()).IsOk);
    }

    [Fact]
    public async Task Rate_limit_is_per_phone()
    {
        for (var i = 0; i <= RemoteCommandRouter.BurstLimit; i++)
        {
            await Ping();
        }

        var other = _phone with { Id = "fedcba9876543210" };
        Assert.True((await _router.ExecuteAsync(other, null, "ping", null, CancellationToken.None)).IsOk);
    }

    [Fact]
    public async Task A_flood_of_refusals_does_not_flood_the_log()
    {
        for (var i = 0; i < RemoteCommandRouter.BurstLimit + 500; i++)
        {
            await Ping();
        }

        var lines = File.ReadAllLines(_log.FilePath);
        Assert.Equal(RemoteCommandRouter.BurstLimit + 1, lines.Length);
        Assert.Contains("rate_limited", lines[^1]);
        Assert.Contains("not logged", lines[^1]);
    }

    [Fact]
    public void Action_names_are_dotted_camel_case()
    {
        Assert.True(RemoteCommandRouter.IsValidActionName("display.setBrightness"));
        Assert.True(RemoteCommandRouter.IsValidActionName("ping"));
        Assert.False(RemoteCommandRouter.IsValidActionName("Display.set"));
        Assert.False(RemoteCommandRouter.IsValidActionName("a..b"));
        Assert.False(RemoteCommandRouter.IsValidActionName("a/b"));
        Assert.False(RemoteCommandRouter.IsValidActionName(new string('a', 65)));
        Assert.False(RemoteCommandRouter.IsValidActionName(null));
        Assert.Throws<InvalidOperationException>(() => _router.Register("ping", _ => Task.FromResult(RemoteReply.Ok())));
    }

    [Fact]
    public async Task Argument_helpers_validate_type_and_range()
    {
        _router.Register("t.args", call =>
        {
            var level = call.GetInt("level", 0, 100);
            var on = call.GetBool("on");
            var name = call.GetString("name", 10);
            var extra = call.GetOptionalInt("extra", 1, 5);
            return Task.FromResult(RemoteReply.Ok(new { level, on, name, extra }));
        });

        async Task<RemoteReply> Run(string json) =>
            await _router.ExecuteAsync(_phone, null, "t.args", JsonDocument.Parse(json).RootElement, CancellationToken.None);

        var ok = await Run("{\"level\":5,\"on\":true,\"name\":\"abc\"}");
        Assert.True(ok.IsOk);
        Assert.Equal(JsonValueKind.Null, ok.Result!.Value.GetProperty("extra").ValueKind);

        Assert.Equal("level", (await Run("{\"level\":101,\"on\":true,\"name\":\"abc\"}")).Detail);
        Assert.Equal("level", (await Run("{\"level\":\"5\",\"on\":true,\"name\":\"abc\"}")).Detail);
        Assert.Equal("on", (await Run("{\"level\":5,\"on\":1,\"name\":\"abc\"}")).Detail);
        Assert.Equal("name", (await Run("{\"level\":5,\"on\":true,\"name\":\"far too long\"}")).Detail);
        Assert.Equal("extra", (await Run("{\"level\":5,\"on\":true,\"name\":\"abc\",\"extra\":9}")).Detail);
    }
}

public sealed class RemoteStateHubTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly DeviceStore _devices;
    private readonly RemoteStateHub _hub;
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    public RemoteStateHubTests()
    {
        _devices = new DeviceStore(_dir.Paths.Devices);
        _devices.Add(_phone);
        _hub = new RemoteStateHub(_devices);
    }

    public void Dispose()
    {
        _hub.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task Rapid_changes_to_a_section_are_coalesced_to_the_latest()
    {
        using var subscription = _hub.Subscribe(_phone);
        for (var i = 0; i <= 10; i++)
        {
            _hub.Publish("display", new { brightness = i * 10 });
        }

        _hub.Publish("sound", new { volume = 20 });

        Assert.True(await subscription.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None));
        var pending = subscription.TakePending().ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(2, pending.Count);
        Assert.Equal(100, pending["display"]!.Value.GetProperty("brightness").GetInt32());
        Assert.Empty(subscription.TakePending());
        Assert.False(await subscription.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None));
    }

    [Fact]
    public void Unchanged_values_are_not_pushed()
    {
        _hub.Publish("power", new { keepAwake = false });
        using var subscription = _hub.Subscribe(_phone);
        _hub.Publish("power", new { keepAwake = false });
        Assert.Empty(subscription.TakePending());
    }

    [Fact]
    public void Subscribing_a_revoked_phone_closes_at_once()
    {
        _devices.Remove(_phone.Id);
        using var subscription = _hub.Subscribe(_phone);
        Assert.True(subscription.Closed.IsCancellationRequested);
        Assert.Equal("revoked", subscription.CloseReason);
    }

    [Fact]
    public void Remote_access_switched_off_closes_the_subscription()
    {
        using var subscription = _hub.Subscribe(_phone);
        _devices.Update(_phone.Id, d => d with { RemoteAllowed = false });
        Assert.Equal("remote_not_allowed", subscription.CloseReason);
    }

    [Fact]
    public void Other_phones_stay_connected()
    {
        var other = _phone with { Id = "fedcba9876543210", CertificateFingerprint = new string('b', 64) };
        _devices.Add(other);
        using var mine = _hub.Subscribe(_phone);
        using var theirs = _hub.Subscribe(other);

        _devices.Remove(other.Id);

        Assert.Null(mine.CloseReason);
        Assert.Equal("revoked", theirs.CloseReason);
    }
}

public sealed class RemoteAllowedStorageTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Devices_paired_before_the_remote_tab_are_allowed()
    {
        // devices.json written by the previous PocketPC version: no RemoteAllowed field.
        File.WriteAllText(_dir.Paths.Devices, """
            {"Version":1,"Devices":[{"Id":"0123456789abcdef","Name":"Old phone","CertificateFingerprint":"aa","PairedAt":"2026-11-01T10:00:00+00:00"}]}
            """);
        var store = new DeviceStore(_dir.Paths.Devices);
        Assert.True(Assert.Single(store.All).RemoteAllowed);
    }

    [Fact]
    public void Switch_is_saved()
    {
        var store = new DeviceStore(_dir.Paths.Devices);
        store.Add(new PairedDevice { Id = "0123456789abcdef", Name = "P", CertificateFingerprint = "aa", PairedAt = DateTimeOffset.UnixEpoch });
        store.Update("0123456789abcdef", d => d with { RemoteAllowed = false });

        var reloaded = new DeviceStore(_dir.Paths.Devices);
        Assert.False(Assert.Single(reloaded.All).RemoteAllowed);
        Assert.DoesNotContain("LogLabel", File.ReadAllText(_dir.Paths.Devices));
    }
}
