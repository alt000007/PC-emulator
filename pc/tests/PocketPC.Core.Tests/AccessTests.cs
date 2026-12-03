using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Access;

namespace PocketPC.Core.Tests;

public sealed class AccessTests : IDisposable
{
    /// <summary>Shaped like <c>tailscale status --json --peers=false</c> on Windows (trimmed).</summary>
    private const string Running = """
        {
          "Version": "1.78.1-t1234abcd-g5678",
          "TUN": true,
          "BackendState": "Running",
          "HaveNodeKey": true,
          "AuthURL": "",
          "TailscaleIPs": ["100.101.102.103", "fd7a:115c:a1e0::1234:5678"],
          "Self": {
            "ID": "nAbCdEf1234CNTRL",
            "PublicKey": "nodekey:0123",
            "HostName": "GAMING-PC",
            "DNSName": "gaming-pc.tail1234.ts.net.",
            "OS": "windows",
            "UserID": 123456789,
            "TailscaleIPs": ["fd7a:115c:a1e0::1234:5678", "100.101.102.103"],
            "Online": true,
            "KeyExpiry": "2027-05-30T10:00:00Z"
          },
          "Health": [],
          "MagicDNSSuffix": "tail1234.ts.net",
          "CurrentTailnet": { "Name": "someone@example.com", "MagicDNSSuffix": "tail1234.ts.net", "MagicDNSEnabled": true },
          "Peer": null,
          "User": { "123456789": { "ID": 123456789, "LoginName": "someone@example.com", "DisplayName": "Someone" } }
        }
        """;

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 20, 0, 0, TimeSpan.Zero));
    private readonly PairedDevice _phone = new()
    {
        Id = "0123456789abcdef",
        Name = "Pixel",
        CertificateFingerprint = new string('a', 64),
        PairedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly FakeProbe _probe = new();
    private readonly RemoteControl _remote;
    private readonly AccessController _access;
    private IReadOnlyList<string> _addresses = ["192.168.1.20", "100.101.102.103"];

    public AccessTests()
    {
        var devices = new DeviceStore(_dir.Paths.Devices);
        devices.Add(_phone);
        _remote = new RemoteControl(devices, new CommandLog(_dir.Paths.CommandLog), time: _time);
        _access = new AccessController(_probe, _remote, () => _addresses, () => 47880, time: _time);
    }

    public void Dispose()
    {
        _access.Dispose();
        _remote.Dispose();
        _dir.Dispose();
    }

    private JsonElement Section => _remote.State.Snapshot()[AccessController.Section];

    private string Log => File.Exists(_dir.Paths.CommandLog) ? File.ReadAllText(_dir.Paths.CommandLog) : "";

    private static void WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            Thread.Sleep(10);
        }

        Assert.True(condition());
    }

    [Fact]
    public void Reads_what_Tailscale_says_about_this_PC_only()
    {
        var status = TailscaleStatus.Parse(Running);

        Assert.Equal("running", status.State);
        Assert.Equal("100.101.102.103", status.Address); // IPv4, even when listed second
        Assert.Equal("gaming-pc.tail1234.ts.net", status.Name);
        Assert.Equal(new DateTimeOffset(2027, 5, 30, 10, 0, 0, TimeSpan.Zero), status.KeyExpiry);

        // Key expiry switched off: Tailscale leaves the field out.
        var noExpiry = TailscaleStatus.Parse(Running.Replace("\"KeyExpiry\": \"2027-05-30T10:00:00Z\"", "\"KeyExpiry\": null"));
        Assert.Null(noExpiry.KeyExpiry);
    }

    [Theory]
    [InlineData("NeedsLogin", "needs_login")]
    [InlineData("Stopped", "stopped")]
    [InlineData("Starting", "starting")]
    [InlineData("NeedsMachineAuth", "needs_approval")]
    [InlineData("InUseOtherUser", "other_user")]
    [InlineData("NoState", "unknown")]
    public void Maps_Tailscale_states(string backend, string state)
    {
        Assert.Equal(state, TailscaleStatus.Parse($$$"""{"BackendState":"{{{backend}}}","Self":{"TailscaleIPs":[]}}""").State);
    }

    [Fact]
    public void Odd_output_reads_unknown()
    {
        Assert.Equal(TailscaleStatus.Unknown, TailscaleStatus.Parse("failed to connect to local tailscaled"));
        Assert.Equal(TailscaleStatus.Unknown, TailscaleStatus.Parse("[1,2]"));
        var odd = TailscaleStatus.Parse("""{"BackendState":"Running","TailscaleIPs":["8.8.8.8","nonsense"],"Self":{"DNSName":"","KeyExpiry":"0001-01-01T00:00:00Z"}}""");
        Assert.Equal("running", odd.State);
        Assert.Null(odd.Address); // not a Tailscale address
        Assert.Null(odd.Name);
        Assert.Null(odd.KeyExpiry);

        // The top-level list is used when Self has none.
        Assert.Equal("100.64.0.7", TailscaleStatus.Parse("""{"BackendState":"Running","TailscaleIPs":["100.64.0.7"]}""").Address);
    }

    [Fact]
    public async Task Publishes_the_PCs_Tailscale_state_without_account_details()
    {
        var before = Section;
        Assert.Equal(JsonValueKind.Null, before.GetProperty("tailscale").ValueKind); // not asked yet
        Assert.Equal(47880, before.GetProperty("port").GetInt32());

        _probe.Next = TailscaleStatus.Parse(Running);
        await _access.RefreshAsync();

        var section = Section;
        Assert.Equal("running", section.GetProperty("tailscale").GetString());
        Assert.Equal("100.101.102.103", section.GetProperty("address").GetString());
        Assert.Equal("gaming-pc.tail1234.ts.net", section.GetProperty("name").GetString());
        Assert.Equal(177, section.GetProperty("keyExpiryDays").GetInt32());
        Assert.Equal(["192.168.1.20", "100.101.102.103"], section.GetProperty("addresses").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(_time.GetLocalNow(), section.GetProperty("checkedAt").GetDateTimeOffset());

        var text = section.GetRawText();
        Assert.DoesNotContain("someone@example.com", text);
        Assert.DoesNotContain("Someone", text);
        Assert.DoesNotContain("nodekey", text);
    }

    [Fact]
    public void A_phone_opening_the_Remote_tab_gets_a_fresh_check()
    {
        _probe.Next = TailscaleStatus.Parse(Running);

        using var subscription = _remote.State.Subscribe(_phone);
        WaitUntil(() => Section.GetProperty("tailscale").ValueKind == JsonValueKind.String);
        Assert.Equal(1, _probe.Reads);

        // A second phone joining doesn't ask again.
        using var second = _remote.State.Subscribe(_phone);
        Thread.Sleep(50);
        Assert.Equal(1, _probe.Reads);
    }

    [Fact]
    public void Network_changes_are_checked_once_they_settle_and_only_while_a_phone_watches()
    {
        _probe.RaiseChanged();
        _time.Advance(TimeSpan.FromMinutes(1));
        Thread.Sleep(50);
        Assert.Equal(0, _probe.Reads); // nobody watching: nothing to do

        using var subscription = _remote.State.Subscribe(_phone);
        WaitUntil(() => _probe.Reads == 1);

        // Tailscale disconnects: a burst of address changes.
        _probe.Next = TailscaleStatus.NotRunning;
        for (var i = 0; i < 5; i++)
        {
            _probe.RaiseChanged();
            _time.Advance(TimeSpan.FromMilliseconds(500));
        }

        Assert.Equal(1, _probe.Reads);
        _time.Advance(AccessController.SettleDelay);
        WaitUntil(() => Section.GetProperty("tailscale").GetString() == "not_running");
        Thread.Sleep(50);
        Assert.Equal(2, _probe.Reads);
    }

    [Fact]
    public async Task Check_command_asks_again_and_is_logged()
    {
        _probe.Next = TailscaleStatus.NotInstalled;

        var reply = await _remote.Commands.ExecuteAsync(_phone, null, "access.check", null, CancellationToken.None);

        Assert.True(reply.IsOk);
        Assert.Equal("not_installed", reply.Result!.Value.GetProperty("tailscale").GetString());
        Assert.Equal("not_installed", Section.GetProperty("tailscale").GetString());
        Assert.Equal(JsonValueKind.Null, Section.GetProperty("address").ValueKind);
        Assert.Contains("| Pixel [01234567] | - | access.check | ok: Tailscale not_installed |", Log);
    }

    [Fact]
    public async Task A_failing_check_reads_unknown()
    {
        _probe.Throw = true;
        _addresses = null!; // listing the addresses fails too

        await _access.RefreshAsync();

        Assert.Equal("unknown", Section.GetProperty("tailscale").GetString());
        Assert.Equal(0, Section.GetProperty("addresses").GetArrayLength());
    }

    private sealed class FakeProbe : ITailscaleProbe
    {
        private int _reads;

        public event EventHandler? Changed;

        public TailscaleStatus Next { get; set; } = TailscaleStatus.NotInstalled;

        public bool Throw { get; set; }

        public int Reads => Volatile.Read(ref _reads);

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public TailscaleStatus Read()
        {
            Interlocked.Increment(ref _reads);
            return Throw ? throw new InvalidOperationException("tailscale.exe vanished") : Next;
        }
    }
}
