using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Pairing;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Input;
using PocketPC.Core.Security;
using PocketPC.Core.Server;
using PocketPC.Core.Sunshine;
using PocketPC.TestHost;

namespace PocketPC.Core.Tests;

/// <summary>
/// The passkey lock and the touchpad through the real server, over mutual TLS: no command without a valid, recent
/// session; passkeys registered once and reset only on the PC; risky actions ask for a fresh unlock; the touchpad's
/// WebSocket lets go of everything when the connection drops.
/// </summary>
public sealed class SessionServerTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly SimulatedSunshine _sunshine = new();
    private readonly PairingWindow _pairing = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly RecordingInputInjector _pc = new();
    private readonly FakeGate _gate = new();
    private X509Certificate2 _serverCert = null!;
    private DeviceStore _devices = null!;
    private CommandLog _log = null!;
    private RemoteControl _remote = null!;
    private CompanionServer _server = null!;
    private bool _riskyNeedsPasskey = true;

    public async Task InitializeAsync()
    {
        _serverCert = ServerCertificate.LoadOrCreate(_dir.Paths.ServerCertificate, new EphemeralSecretProtector(), "TEST-PC");
        _devices = new DeviceStore(_dir.Paths.Devices);
        _log = new CommandLog(_dir.Paths.CommandLog);
        _remote = new RemoteControl(_devices, _log);
        _remote.Touchpad = new TouchpadService(_remote, _pc, _gate);
        _remote.Commands.Register("power.action", _ => Task.FromResult(RemoteReply.Ok(new { started = true })));
        _server = new CompanionServer(
            new CompanionServerOptions
            {
                Certificate = _serverCert,
                PcId = "pc-1",
                PcName = () => "Test PC",
                Port = 0,
                Sunshine = () => new SunshineInfo(true, 47989, "sunshine-fp"),
                LiveHeartbeat = TimeSpan.FromMilliseconds(200),
                RiskyNeedsPasskey = () => _riskyNeedsPasskey,
            },
            _devices,
            _pairing,
            new SunshinePairing(_sunshine, _devices, waitForRequest: TimeSpan.FromSeconds(1)),
            new DeviceRevoker(_devices, _sunshine),
            _remote,
            time: _time);
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _remote.Dispose();
        _serverCert.Dispose();
        _dir.Dispose();
    }

    /// <summary>refused.log: requests turned away before reaching a command (kept out of the command log).</summary>
    private string RefusedText()
    {
        _remote.RefusedLog.Flush();
        return File.Exists(_remote.RefusedLog.FilePath) ? File.ReadAllText(_remote.RefusedLog.FilePath) : "";
    }

    [Fact]
    public async Task A_paired_phone_without_a_session_can_do_nothing()
    {
        var (client, _, deviceId) = await PairNewPhone();
        using var phone = client;

        // Paired, no passkey yet.
        foreach (var response in await RemoteRequests(client))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("passkey_not_registered", await ErrorOf(response));
        }

        var status = await client.GetFromJsonAsync<JsonElement>("v1/auth/status");
        Assert.False(status.GetProperty("registered").GetBoolean());

        // Registered, but the request carries no token, or a made-up one.
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, deviceId);
        client.DefaultRequestHeaders.Remove(SessionAuthority.HeaderName);
        foreach (var response in await RemoteRequests(client))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("session_required", await ErrorOf(response));
        }

        TestPasskey.UseToken(client, "made-up-token");
        Assert.Equal("session_expired", await ErrorOf(await Command(client, "ping")));
        Assert.Contains("refused: session_required", RefusedText());
        Assert.Contains("refused: session_expired", RefusedText());

        // A token is this phone's only: another paired phone can't use it.
        var token = await passkey.UnlockAsync(client, deviceId);
        var (other, _, _) = await PairNewPhone("Other");
        using var __ = other;
        using var otherPasskey = new TestPasskey();
        await otherPasskey.RegisterAsync(other, (await other.GetFromJsonAsync<StatusResponse>("v1/status"))!.DeviceId);
        TestPasskey.UseToken(other, token);
        Assert.Equal("session_expired", await ErrorOf(await Command(other, "ping")));
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
    }

    [Fact]
    public async Task Sessions_expire_when_idle_and_when_too_old()
    {
        var (client, _, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, deviceId);
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);

        // Used every few minutes: stays good.
        for (var i = 0; i < 3; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(9));
            Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
        }

        // Idle longer than 10 minutes: gone; unlocking again works.
        _time.Advance(SessionAuthority.IdleTimeout);
        var expired = await Command(client, "ping");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal("session_expired", await ErrorOf(expired));
        await passkey.UnlockAsync(client, deviceId);
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);

        // Kept busy past the 12-hour limit: gone anyway.
        for (var elapsed = TimeSpan.Zero; elapsed < SessionAuthority.MaxLifetime; elapsed += TimeSpan.FromMinutes(9))
        {
            _time.Advance(TimeSpan.FromMinutes(9));
            await Command(client, "ping");
        }

        Assert.Equal("session_expired", await ErrorOf(await Command(client, "ping")));
    }

    [Fact]
    public async Task Unlock_needs_the_registered_passkey_and_a_fresh_challenge()
    {
        var (client, _, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, deviceId);

        // A second registration (a stolen phone trying to swap the key) is refused.
        using var thief = new TestPasskey();
        var challenge = await TestPasskey.Challenge(client);
        var again = await client.PostAsJsonAsync("v1/auth/register",
            new { publicKey = thief.PublicKey, challenge, signature = thief.Sign("register", deviceId, challenge) });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("passkey_already_registered", await ErrorOf(again));

        // Signed with another key: refused.
        challenge = await TestPasskey.Challenge(client);
        var wrongKey = await client.PostAsJsonAsync("v1/auth/unlock", new { challenge, signature = thief.Sign("unlock", deviceId, challenge) });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        Assert.Equal("bad_signature", await ErrorOf(wrongKey));

        // The cancelled or failed fingerprint: the phone sends nothing, or garbage.
        challenge = await TestPasskey.Challenge(client);
        Assert.Equal("bad_signature", await ErrorOf(await client.PostAsJsonAsync("v1/auth/unlock", new { challenge, signature = "" })));

        // A challenge works once, and not after two minutes.
        challenge = await TestPasskey.Challenge(client);
        var signature = passkey.Sign("unlock", deviceId, challenge);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("v1/auth/unlock", new { challenge, signature })).StatusCode);
        Assert.Equal("invalid_challenge", await ErrorOf(await client.PostAsJsonAsync("v1/auth/unlock", new { challenge, signature })));

        challenge = await TestPasskey.Challenge(client);
        _time.Advance(SessionAuthority.ChallengeLifetime);
        Assert.Equal("invalid_challenge", await ErrorOf(await client.PostAsJsonAsync("v1/auth/unlock",
            new { challenge, signature = passkey.Sign("unlock", deviceId, challenge) })));

        // A registration signature can't be replayed as an unlock.
        challenge = await TestPasskey.Challenge(client);
        Assert.Equal("bad_signature", await ErrorOf(await client.PostAsJsonAsync("v1/auth/unlock",
            new { challenge, signature = passkey.Sign("register", deviceId, challenge) })));

        var log = File.ReadAllText(_log.FilePath);
        Assert.Contains("auth.unlock | refused: bad_signature", log);
        Assert.Contains("auth.register | refused: passkey_already_registered", log);
    }

    [Fact]
    public async Task Only_the_pc_resets_a_passkey_and_the_phone_then_registers_a_new_one()
    {
        var (client, _, deviceId) = await PairNewPhone();
        using var _ = client;
        using var oldKey = new TestPasskey();
        await oldKey.RegisterAsync(client, deviceId);

        using var live = await OpenLive(client);
        Assert.True(_server.Sessions.ResetPasskey(deviceId));
        _remote.State.CloseDevice(deviceId, "passkey_reset");

        Assert.Equal("passkey_not_registered", await ErrorOf(await Command(client, "ping")));
        Assert.Contains("passkey_reset", await ReadUntil(live, "event: bye"));
        Assert.Null(_devices.FindById(deviceId)!.PasskeyPublicKey);

        using var newKey = new TestPasskey();
        await newKey.RegisterAsync(client, deviceId);
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
        Assert.Equal(newKey.PublicKey, _devices.FindById(deviceId)!.PasskeyPublicKey);
    }

    [Fact]
    public async Task Locking_the_app_ends_the_session_and_its_live_connection()
    {
        var (client, _, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, deviceId);
        using var live = await OpenLive(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("v1/auth/lock", null)).StatusCode);

        Assert.Contains("\"reason\":\"locked\"", await ReadUntil(live, "event: bye"));
        Assert.Equal("session_expired", await ErrorOf(await Command(client, "ping")));
        Assert.Contains("auth.lock | 1 session ended", File.ReadAllText(_log.FilePath));
    }

    [Fact]
    public async Task Risky_actions_ask_for_a_fresh_unlock()
    {
        var (client, _, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, deviceId);

        // Just unlocked: fine.
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "power.action", new { action = "shutdown", confirm = true })).StatusCode);

        // Three minutes later (session still good): shutting down asks again; harmless things don't.
        _time.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
        var risky = await Command(client, "power.action", new { action = "shutdown", confirm = true });
        Assert.Equal(HttpStatusCode.Forbidden, risky.StatusCode);
        var body = await risky.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("fresh_unlock_required", body.GetProperty("error").GetString());
        Assert.Equal("shut down the PC", body.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await OpenTouchpadRaw(client)).StatusCode);
        Assert.Contains("refused: fresh_unlock_required", RefusedText());

        await passkey.UnlockAsync(client, deviceId);
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "power.action", new { action = "restart", confirm = true })).StatusCode);

        // The PC's setting off: no second unlock.
        _time.Advance(TimeSpan.FromMinutes(3));
        _riskyNeedsPasskey = false;
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "power.action", new { action = "shutdown", confirm = true })).StatusCode);
    }

    [Fact]
    public async Task Sunshine_pairing_needs_a_session_too()
    {
        var (client, _, _) = await PairNewPhone();
        using var _ = client;
        var pin = await client.PostAsJsonAsync("v1/sunshine/pair", new SunshinePairRequest("1234"));
        Assert.Equal(HttpStatusCode.Unauthorized, pin.StatusCode);
        Assert.Empty(_sunshine.SubmittedPins);
    }

    [Fact]
    public async Task Touchpad_clicks_drags_and_lets_go_when_the_connection_drops()
    {
        var (client, cert, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        var token = await passkey.RegisterAsync(client, deviceId);

        using (var socket = await OpenTouchpad(cert, token))
        {
            var hello = await Receive(socket, "hello");
            Assert.Equal(1920, hello.GetProperty("screen").GetProperty("w").GetInt32());
            Assert.Equal("ok", (await Receive(socket, "status")).GetProperty("state").GetString());

            await SendJson(socket, new { t = "click", b = "right" });
            await SendJson(socket, new { t = "button", b = "left", down = true });
            await SendJson(socket, new { t = "move", dx = 30, dy = 0 });
            await SendJson(socket, new { t = "ping", i = 1 });
            Assert.Equal(1, (await Receive(socket, "pong")).GetProperty("i").GetInt32());
            Assert.Contains(PointerButton.Left, _pc.HeldButtons);
            Assert.Contains("right up", _pc.Events);

            // The connection drops mid-drag (Wi-Fi gone, app killed): no goodbye.
            socket.Abort();
        }

        await WaitUntil(() => _pc.HeldButtons.Count == 0 && _remote.Touchpad!.OpenSessions == 0);
        Assert.Equal(0, _gate.Open);
        var log = File.ReadAllText(_log.FilePath);
        Assert.Contains("input.touchpad | opened", log);
        Assert.Contains("let go of left button", log);
        Assert.Contains("input.click right | ok", log);
    }

    [Fact]
    public async Task Touchpad_closes_when_the_session_ends()
    {
        var (client, cert, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        var token = await passkey.RegisterAsync(client, deviceId);
        using var socket = await OpenTouchpad(cert, token);
        await Receive(socket, "status");
        await SendJson(socket, new { t = "button", b = "left", down = true });
        await SendJson(socket, new { t = "ping", i = 1 });
        await Receive(socket, "pong");

        await client.PostAsync("v1/auth/lock", null);

        Assert.Equal("session_expired", (await Receive(socket, "bye")).GetProperty("reason").GetString());
        await WaitUntil(() => _pc.HeldButtons.Count == 0);
    }

    [Fact]
    public async Task An_open_touchpad_covers_the_clipboard_and_window_list_and_nothing_else()
    {
        using var desktop = new PocketPC.Core.Remote.Desktop.DesktopController(
            _remote, new SimulatedDesktop(), () => null, _dir.Paths.Launcher, _dir.Paths.PointerSize);
        var (client, cert, deviceId) = await PairNewPhone();
        using var _ = client;
        using var passkey = new TestPasskey();
        var token = await passkey.RegisterAsync(client, deviceId);
        using (var socket = await OpenTouchpad(cert, token))
        {
            await Receive(socket, "status");
            for (var i = 0; i < 2; i++)
            {
                _time.Advance(TimeSpan.FromMinutes(4)); // the unlock is no longer fresh, the session still good
                Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.OK, (await Command(client, "windows.list")).StatusCode);
            Assert.Equal("fresh_unlock_required", await ErrorOf(await Command(client, "power.action", new { action = "shutdown" })));

            // Another phone's open touchpad doesn't count for this one.
            var (other, _, otherId) = await PairNewPhone("Other");
            using var __ = other;
            using var otherPasskey = new TestPasskey();
            await otherPasskey.RegisterAsync(other, otherId);
            _time.Advance(TimeSpan.FromMinutes(4));
            Assert.Equal("fresh_unlock_required", await ErrorOf(await Command(other, "windows.list")));
            socket.Abort();
        }

        await WaitUntil(() => _remote.Touchpad!.OpenSessions == 0);
        Assert.Equal("fresh_unlock_required", await ErrorOf(await Command(client, "windows.list")));
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "clipboard.set", new { text = "x" })).StatusCode);
    }

    // ---- Helpers ----

    private sealed class FakeGate : ITouchpadGate
    {
        public int Open;

        public string? Blocked { get; set; }

        public string? TouchpadBlocked() => Blocked;

        public IDisposable BeginTouchpad()
        {
            Interlocked.Increment(ref Open);
            return new Lease(this);
        }

        private sealed class Lease(FakeGate gate) : IDisposable
        {
            public void Dispose() => Interlocked.Decrement(ref gate.Open);
        }
    }

    private async Task<(HttpClient Client, X509Certificate2 Cert, string DeviceId)> PairNewPhone(string name = "Pixel")
    {
        var cert = TestCertificates.CreateClient(name);
        var client = TestCertificates.PhoneClient(_server.BoundPort, _server.ServerFingerprint, cert);
        var session = _pairing.Open();
        var proof = PairingProof.ForClient(session.Code, Fingerprint.Of(cert), _server.ServerFingerprint);
        var response = await client.PostAsJsonAsync("v1/pair", new PairRequest(name, "Model X", proof));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (client, cert, (await response.ReadJson<PairResponse>()).DeviceId);
    }

    private static Task<HttpResponseMessage> Command(HttpClient client, string action, object? args = null) =>
        client.PostAsJsonAsync("v1/remote/command", new { action, args });

    private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();

    private static async Task<HttpResponseMessage[]> RemoteRequests(HttpClient client) =>
    [
        await client.GetAsync("v1/remote/state"),
        await Command(client, "ping"),
        await client.GetAsync("v1/remote/live", HttpCompletionOption.ResponseHeadersRead),
        await client.GetAsync("v1/remote/input"),
        await client.PostAsJsonAsync("v1/sunshine/pair", new SunshinePairRequest("1234")),
    ];

    private static async Task<Stream> OpenLive(HttpClient client)
    {
        var response = await client.GetAsync("v1/remote/live", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStreamAsync();
    }

    private static async Task<string> ReadUntil(Stream stream, string marker)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var text = new StringBuilder();
        var buffer = new byte[4096];
        while (!text.ToString().Contains(marker, StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, timeout.Token);
            if (read == 0)
            {
                break;
            }

            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }

        // The rest of the event (its data line).
        try
        {
            using var more = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var read = await stream.ReadAsync(buffer, more.Token);
            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (OperationCanceledException)
        {
        }

        return text.ToString();
    }

    private Task<HttpResponseMessage> OpenTouchpadRaw(HttpClient client) => client.GetAsync("v1/remote/input");

    private async Task<ClientWebSocket> OpenTouchpad(X509Certificate2 cert, string token)
    {
        var socket = new ClientWebSocket();
        socket.Options.ClientCertificates = new X509CertificateCollection { cert };
        socket.Options.RemoteCertificateValidationCallback = (_, c, _, _) =>
            c is not null && Fingerprint.Matches(Fingerprint.Of(c.GetRawCertData()), _server.ServerFingerprint);
        socket.Options.SetRequestHeader(SessionAuthority.HeaderName, token);
        socket.Options.Proxy = null;
        await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{_server.BoundPort}/v1/remote/input"), CancellationToken.None);
        return socket;
    }

    private static Task SendJson(ClientWebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonElement> Receive(ClientWebSocket socket, string type)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new InvalidOperationException($"closed before '{type}' arrived");
            }

            var message = JsonDocument.Parse(buffer.AsMemory(0, result.Count)).RootElement.Clone();
            if (message.GetProperty("t").GetString() == type)
            {
                return message;
            }
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(50);
        }
    }
}
