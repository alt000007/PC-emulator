using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using PocketPC.Core.Devices;
using PocketPC.Core.Pairing;
using PocketPC.Core.Remote;
using PocketPC.Core.Security;
using PocketPC.Core.Server;
using PocketPC.Core.Sunshine;
using PocketPC.TestHost;

namespace PocketPC.Core.Tests;

/// <summary>The Remote tab's API (/v1/remote/*) through the real server, over mutual TLS.</summary>
public sealed class RemoteServerTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly SimulatedSunshine _sunshine = new();
    private readonly PairingWindow _pairing = new();
    private X509Certificate2 _serverCert = null!;
    private DeviceStore _devices = null!;
    private DeviceRevoker _revoker = null!;
    private CommandLog _log = null!;
    private RemoteControl _remote = null!;
    private CompanionServer _server = null!;
    private bool _serverDisposed;

    public async Task InitializeAsync()
    {
        _serverCert = ServerCertificate.LoadOrCreate(_dir.Paths.ServerCertificate, new EphemeralSecretProtector(), "TEST-PC");
        _devices = new DeviceStore(_dir.Paths.Devices);
        _revoker = new DeviceRevoker(_devices, _sunshine);
        _log = new CommandLog(_dir.Paths.CommandLog);
        _remote = new RemoteControl(_devices, _log);
        _remote.Commands.Register("test.echo", call => Task.FromResult(RemoteReply.Ok(new { value = call.GetInt("value", 0, 100) })));
        _remote.Commands.Register("test.crash", _ => throw new InvalidOperationException("boom"));
        _server = new CompanionServer(
            new CompanionServerOptions
            {
                Certificate = _serverCert,
                PcId = "pc-1",
                PcName = () => "Test PC",
                Port = 0,
                Sunshine = () => new SunshineInfo(true, 47989, "sunshine-fp"),
                LiveHeartbeat = TimeSpan.FromMilliseconds(300),
            },
            _devices,
            _pairing,
            new SunshinePairing(_sunshine, _devices, waitForRequest: TimeSpan.FromSeconds(1)),
            _revoker,
            _remote);
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (!_serverDisposed)
        {
            await _server.DisposeAsync();
        }

        _remote.Dispose();
        _serverCert.Dispose();
        _dir.Dispose();
    }

    private HttpClient Phone(X509Certificate2? cert) => TestCertificates.PhoneClient(_server.BoundPort, _server.ServerFingerprint, cert);

    private async Task<(HttpClient Client, string DeviceId)> PairNewPhone(string name = "Pixel")
    {
        var cert = TestCertificates.CreateClient(name);
        var client = Phone(cert);
        var session = _pairing.Open();
        var proof = PairingProof.ForClient(session.Code, Fingerprint.Of(cert), _server.ServerFingerprint);
        var response = await client.PostAsJsonAsync("v1/pair", new PairRequest(name, "Model X", proof));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var deviceId = (await response.ReadJson<PairResponse>()).DeviceId;

        // Pairing + passkey + session: every Remote request carries the session token from here on.
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, deviceId);
        return (client, deviceId);
    }

    private static Task<HttpResponseMessage> Command(HttpClient client, string action, object? args = null) =>
        client.PostAsJsonAsync("v1/remote/command", new { action, args });

    private static async Task<string?> ErrorOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();

    private string LogText() => File.Exists(_log.FilePath) ? File.ReadAllText(_log.FilePath) : "";

    /// <summary>refused.log: requests turned away before reaching a command (kept out of the command log).</summary>
    private string RefusedText()
    {
        _remote.RefusedLog.Flush();
        return File.Exists(_remote.RefusedLog.FilePath) ? File.ReadAllText(_remote.RefusedLog.FilePath) : "";
    }

    [Fact]
    public async Task Unpaired_phone_is_refused_everywhere_and_logged()
    {
        using var client = Phone(TestCertificates.CreateClient());

        var state = await client.GetAsync("v1/remote/state");
        var command = await Command(client, "ping");
        var live = await client.GetAsync("v1/remote/live", HttpCompletionOption.ResponseHeadersRead);

        foreach (var response in new[] { state, command, live })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("not_paired", await ErrorOf(response));
        }

        Assert.Equal(0, _remote.State.ListenerCount);

        // Logged in refused.log, never in the command log: the first refusal in full, the next two (same address and
        // reason, within 10 s) as a count, so an unpaired flood can't push real commands out of commands.log.
        var refused = RefusedText();
        Assert.Contains("unpaired phone", refused);
        Assert.Contains("GET /v1/remote/state | refused: not_paired", refused);
        Assert.Contains("+2 more refused within 10 s", refused);
        Assert.DoesNotContain("not_paired", LogText());
    }

    [Fact]
    public async Task State_has_every_published_section()
    {
        var (client, _) = await PairNewPhone();
        using var _ = client;
        _remote.State.Publish("display", new { monitors = new[] { new { name = "MAG 242F", brightness = 70 } } });

        var state = await client.GetFromJsonAsync<JsonElement>("v1/remote/state");

        Assert.Equal(RemoteStateHub.ApiVersion, state.GetProperty("remoteApi").GetInt32());
        var monitor = state.GetProperty("sections").GetProperty("display").GetProperty("monitors")[0];
        Assert.Equal("MAG 242F", monitor.GetProperty("name").GetString());
        Assert.Equal(70, monitor.GetProperty("brightness").GetInt32());
    }

    [Fact]
    public async Task Commands_run_and_every_one_is_logged()
    {
        var (client, deviceId) = await PairNewPhone("Redmi");
        using var _ = client;

        var ping = await Command(client, "ping");
        Assert.Equal(HttpStatusCode.OK, ping.StatusCode);
        var body = await ping.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.True(body.GetProperty("result").GetProperty("pong").GetBoolean());

        var echo = await Command(client, "test.echo", new { value = 42 });
        Assert.Equal(42, (await echo.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result").GetProperty("value").GetInt32());

        // The passkey registration after pairing is in the log too.
        var lines = File.ReadAllLines(_log.FilePath);
        Assert.Equal(3, lines.Length);
        Assert.Contains($"Redmi [{deviceId[..8]}] | 127.0.0.1 | auth.register | passkey registered", lines[0]);
        Assert.Contains($"Redmi [{deviceId[..8]}] | 127.0.0.1 | ping | ok |", lines[1]);
        Assert.Contains("test.echo {\"value\":42} | ok |", lines[2]);
        Assert.EndsWith(" ms", lines[2]);
    }

    [Fact]
    public async Task Bad_commands_are_refused_with_clear_errors_and_logged()
    {
        var (client, _) = await PairNewPhone();
        using var _ = client;

        var unknown = await Command(client, "display.selfDestruct");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("unknown_action", await ErrorOf(unknown));

        var badName = await Command(client, "Not An Action");
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
        Assert.Equal("invalid_action", await ErrorOf(badName));

        var badArgs = await (await Command(client, "test.echo", new { value = 500 })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_args", badArgs.GetProperty("error").GetString());
        Assert.Equal("value", badArgs.GetProperty("detail").GetString());

        var notObject = await client.PostAsJsonAsync("v1/remote/command", new { action = "ping", args = new[] { 1, 2 } });
        Assert.Equal("invalid_args", await ErrorOf(notObject));

        var crash = await Command(client, "test.crash");
        Assert.Equal(HttpStatusCode.InternalServerError, crash.StatusCode);
        Assert.Equal("internal_error", await ErrorOf(crash));

        var log = LogText();
        Assert.Contains("display.selfDestruct | unknown_action", log);
        Assert.Contains("(invalid action name: Not An Action) | invalid_action", log);
        Assert.Contains("test.echo {\"value\":500} | invalid_args", log);
        Assert.Contains("test.crash | internal_error", log);
        Assert.DoesNotContain("boom", log); // exception details go to companion.log, not to the phone or the audit log
    }

    [Fact]
    public async Task Live_connection_sends_snapshot_then_only_changes()
    {
        var (client, _) = await PairNewPhone();
        using var _ = client;
        _remote.State.Publish("sound", new { volume = 30 });

        using var live = await SseReader.OpenAsync(client, "v1/remote/live");
        var snapshot = await live.NextAsync();
        Assert.Equal("snapshot", snapshot!.Value.Name);
        Assert.Equal(30, snapshot.Value.Data.GetProperty("sections").GetProperty("sound").GetProperty("volume").GetInt32());
        Assert.Equal(1, _remote.State.ListenerCount);

        _remote.State.Publish("sound", new { volume = 30 }); // unchanged: nothing is sent
        _remote.State.Publish("sound", new { volume = 55 });

        var change = await live.NextAsync();
        Assert.Equal("state", change!.Value.Name);
        Assert.Equal("sound", change.Value.Data.GetProperty("section").GetString());
        Assert.Equal(55, change.Value.Data.GetProperty("value").GetProperty("volume").GetInt32());

        _remote.State.Publish("sound", null);
        var removed = await live.NextAsync();
        Assert.Equal(JsonValueKind.Null, removed!.Value.Data.GetProperty("value").ValueKind);

        Assert.Contains("remote.live | opened", LogText());
    }

    [Fact]
    public async Task Idle_live_connection_gets_keepalive_lines()
    {
        var (client, _) = await PairNewPhone();
        using var _ = client;
        using var live = await SseReader.OpenAsync(client, "v1/remote/live");
        await live.NextAsync(); // snapshot

        await live.WaitForHeartbeatsAsync(2, TimeSpan.FromSeconds(5));
        Assert.True(live.HeartbeatsSeen >= 2);
    }

    [Fact]
    public async Task Revoking_closes_the_live_connection_and_blocks_the_next_request()
    {
        var (client, deviceId) = await PairNewPhone();
        using var _ = client;
        using var live = await SseReader.OpenAsync(client, "v1/remote/live");
        await live.NextAsync(); // snapshot

        await _revoker.RevokeAsync(deviceId);

        var bye = await live.NextAsync();
        Assert.Equal("bye", bye!.Value.Name);
        Assert.Equal("revoked", bye.Value.Data.GetProperty("reason").GetString());
        Assert.Null(await live.NextAsync()); // stream ended
        await WaitUntil(() => _remote.State.ListenerCount == 0);

        var after = await Command(client, "ping");
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        Assert.Equal("not_paired", await ErrorOf(after));
        Assert.Contains("remote.live | closed: revoked", LogText());
    }

    [Fact]
    public async Task Switching_remote_off_blocks_only_the_remote_tab()
    {
        var (client, deviceId) = await PairNewPhone();
        using var _ = client;
        using var live = await SseReader.OpenAsync(client, "v1/remote/live");
        await live.NextAsync();

        _devices.Update(deviceId, d => d with { RemoteAllowed = false });

        var bye = await live.NextAsync();
        Assert.Equal("remote_not_allowed", bye!.Value.Data.GetProperty("reason").GetString());

        var command = await Command(client, "ping");
        Assert.Equal(HttpStatusCode.Forbidden, command.StatusCode);
        Assert.Equal("remote_not_allowed", await ErrorOf(command));
        var state = await client.GetAsync("v1/remote/state");
        Assert.Equal("remote_not_allowed", await ErrorOf(state));

        // Still paired: streaming and the rest of the API keep working.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("v1/status")).StatusCode);
        Assert.Contains("POST /v1/remote/command | refused: remote_not_allowed", RefusedText());

        _devices.Update(deviceId, d => d with { RemoteAllowed = true });
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
    }

    [Fact]
    public async Task Shutting_down_ends_live_connections_quickly()
    {
        var (client, _) = await PairNewPhone();
        using var _ = client;
        using var live = await SseReader.OpenAsync(client, "v1/remote/live");
        await live.NextAsync();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await _server.DisposeAsync();
        _serverDisposed = true;

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"shutdown took {stopwatch.Elapsed}");
        var bye = await live.NextAsync();
        Assert.Equal("shutting_down", bye!.Value.Data.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Listener_count_follows_open_remote_tabs()
    {
        var (client, _) = await PairNewPhone();
        using var _ = client;
        var changes = 0;
        _remote.State.ListenersChanged += (_, _) => Interlocked.Increment(ref changes);

        var live = await SseReader.OpenAsync(client, "v1/remote/live");
        await live.NextAsync();
        Assert.Equal(1, _remote.State.ListenerCount);

        live.Dispose(); // phone closes the tab
        await WaitUntil(() => _remote.State.ListenerCount == 0);
        Assert.Equal(2, changes);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }
}

/// <summary>Minimal Server-Sent Events reader, like the phone's.</summary>
internal sealed class SseReader : IDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;

    private SseReader(HttpResponseMessage response, StreamReader reader)
    {
        _response = response;
        _reader = reader;
    }

    public int HeartbeatsSeen { get; private set; }

    public static async Task<SseReader> OpenAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        return new SseReader(response, reader);
    }

    /// <summary>The next event, or null when the server ended the stream.</summary>
    public async Task<(string Name, JsonElement Data)?> NextAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        string name = "message";
        var data = new List<string>();
        while (true)
        {
            string? line;
            try
            {
                line = await _reader.ReadLineAsync(cts.Token);
            }
            catch (IOException)
            {
                return null;
            }
            catch (HttpRequestException)
            {
                return null;
            }

            if (line is null)
            {
                return null;
            }

            if (line.Length == 0)
            {
                if (data.Count > 0)
                {
                    return (name, JsonDocument.Parse(string.Join("\n", data)).RootElement.Clone());
                }

                name = "message";
                continue;
            }

            if (line.StartsWith(':'))
            {
                HeartbeatsSeen++;
            }
            else if (line.StartsWith("event: "))
            {
                name = line["event: ".Length..];
            }
            else if (line.StartsWith("data: "))
            {
                data.Add(line["data: ".Length..]);
            }
        }
    }

    public async Task WaitForHeartbeatsAsync(int count, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (HeartbeatsSeen < count)
        {
            var line = await _reader.ReadLineAsync(cts.Token);
            Assert.NotNull(line);
            if (line.StartsWith(':'))
            {
                HeartbeatsSeen++;
            }
            else
            {
                Assert.Equal("", line); // nothing but keep-alives while idle
            }
        }
    }

    public void Dispose()
    {
        _reader.Dispose();
        _response.Dispose();
    }
}
