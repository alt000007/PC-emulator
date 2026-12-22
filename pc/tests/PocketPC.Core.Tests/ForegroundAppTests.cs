using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Input;
using PocketPC.TestHost;
using Xunit;

namespace PocketPC.Core.Tests;

/// <summary>What the PC says is in front, for the tests.</summary>
internal sealed class FakeForegroundApp : IForegroundAppProbe
{
    public ForegroundApp? App { get; set; }

    public Exception? Throw { get; set; }

    public int Calls { get; private set; }

    public ForegroundApp? Current()
    {
        Calls++;
        if (Throw is not null)
        {
            throw Throw;
        }

        return App;
    }
}

/// <summary>
/// The phone's game controls come back by themselves for a game: while a phone streams, the PC says which program is in
/// front (process name and description only), once it has settled; nothing is looked at or sent otherwise.
/// </summary>
public sealed class ForegroundAppTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 12, 18, 0, 0, TimeSpan.Zero));
    private readonly FakeForegroundApp _probe = new();
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Redmi",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly RemoteControl _remote;
    private readonly ForegroundAppWatcher _watcher;

    public ForegroundAppTests()
    {
        var devices = new DeviceStore(_dir.Paths.Devices);
        devices.Add(_phone);
        _remote = new RemoteControl(devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        _watcher = new ForegroundAppWatcher(_remote.State, _probe, time: _time);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Nothing_is_looked_at_or_sent_while_no_phone_streams()
    {
        _probe.App = ForegroundApp.From("RobloxPlayerBeta.exe", "Roblox");
        _time.Advance(TimeSpan.FromSeconds(5));
        using var remoteTab = _remote.State.Subscribe(_phone);
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(_watcher.Watching);
        Assert.Equal(0, _probe.Calls);
        Assert.Null(Reported());
    }

    [Fact]
    public void The_program_in_front_at_the_start_is_said_at_once()
    {
        _probe.App = ForegroundApp.From("RobloxPlayerBeta.exe", "Roblox");
        using var stream = Stream();
        _time.Advance(ForegroundAppWatcher.Interval);

        Assert.True(_watcher.Watching);
        Assert.Equal("{\"app\":\"robloxplayerbeta\",\"name\":\"Roblox\"}", Reported());
    }

    [Fact]
    public void A_switch_is_said_once_it_has_settled_and_a_quick_alt_tab_is_not()
    {
        _probe.App = ForegroundApp.From("chrome", "Google Chrome");
        using var stream = Stream();
        _time.Advance(ForegroundAppWatcher.Interval);
        Assert.Contains("chrome", Reported());

        // A glance at another window for one look: nothing changes on the phone.
        _probe.App = ForegroundApp.From("discord", "Discord");
        _time.Advance(ForegroundAppWatcher.Interval);
        _probe.App = ForegroundApp.From("chrome", "Google Chrome");
        _time.Advance(ForegroundAppWatcher.Interval);
        Assert.Contains("chrome", Reported());

        // The game stays in front: reported after it settles.
        _probe.App = ForegroundApp.From("RobloxPlayerBeta", "Roblox");
        _time.Advance(ForegroundAppWatcher.Interval);
        Assert.Contains("chrome", Reported());
        _time.Advance(ForegroundAppWatcher.Interval);
        Assert.Contains("robloxplayerbeta", Reported());
    }

    [Fact]
    public void Windows_pop_ups_and_PocketPC_itself_dont_count()
    {
        _probe.App = ForegroundApp.From("RobloxPlayerBeta", "Roblox");
        using var stream = Stream();
        _time.Advance(ForegroundAppWatcher.Interval);

        foreach (var popUp in new[] { "StartMenuExperienceHost", "SearchHost", "TextInputHost", "PocketPC" })
        {
            _probe.App = ForegroundApp.From(popUp, popUp);
            _time.Advance(ForegroundAppWatcher.Interval * 3);
            Assert.Contains("robloxplayerbeta", Reported());
        }
    }

    [Fact]
    public void When_the_stream_ends_it_stops_looking_and_the_section_is_gone()
    {
        _probe.App = ForegroundApp.From("game", "Game");
        var stream = Stream();
        _time.Advance(ForegroundAppWatcher.Interval);
        Assert.NotNull(Reported());

        stream.Dispose();
        var calls = _probe.Calls;
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(_watcher.Watching);
        Assert.Equal(calls, _probe.Calls);
        Assert.Null(Reported());
    }

    [Fact]
    public void A_probe_that_fails_says_nothing_and_keeps_trying()
    {
        _probe.App = ForegroundApp.From("game", "Game");
        using var stream = Stream();
        _time.Advance(ForegroundAppWatcher.Interval);

        _probe.Throw = new InvalidOperationException("access denied");
        _time.Advance(ForegroundAppWatcher.Interval * 3);
        Assert.Contains("\"game\"", Reported());
        Assert.True(_watcher.Watching);
    }

    [Theory]
    [InlineData("C:\\Games\\Roblox\\RobloxPlayerBeta.exe", "Roblox", "robloxplayerbeta", "Roblox")]
    [InlineData("minecraft.EXE", "", "minecraft", "minecraft")]
    [InlineData("  Game  ", null, "game", "game")]
    public void Names_are_cleaned_up(string process, string? description, string app, string name)
    {
        var result = ForegroundApp.From(process, description);
        Assert.NotNull(result);
        Assert.Equal(app, result!.App);
        Assert.Equal(name, result.Name);
    }

    [Fact]
    public void Long_or_odd_names_are_cut()
    {
        Assert.Null(ForegroundApp.From("", "x"));
        Assert.Null(ForegroundApp.From(null, null));
        var result = ForegroundApp.From(new string('a', 200), "Nice\u0007 game" + new string('b', 200));
        Assert.Equal(ForegroundApp.MaxLength, result!.App.Length);
        Assert.Equal(ForegroundApp.MaxLength, result.Name.Length);
        Assert.StartsWith("Nice game", result.Name);
    }

    private IDisposable Stream() => _remote.State.Subscribe(_phone, new LiveOptions(Streaming: true, Overlay: true));

    private string? Reported() =>
        _remote.State.Snapshot().TryGetValue(ForegroundAppWatcher.Section, out var section) ? section.GetRawText() : null;
}
