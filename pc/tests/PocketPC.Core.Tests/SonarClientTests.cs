using System.Net;
using System.Text;
using System.Text.Json;
using PocketPC.Core.Remote.Sound;

namespace PocketPC.Core.Tests;

/// <summary>Sonar's unofficial web API, answered by a fake server that follows the community-documented routes.</summary>
public sealed class SonarClientTests : IDisposable
{
    private const string GgAddress = "127.0.0.1:6327";
    private const string SonarWeb = "http://127.0.0.1:61234/";

    private const string Streamer = """
        {
          "masters": { "stream": { "monitoring": { "volume": 0.8, "muted": false }, "streaming": { "volume": 1.0, "muted": false } } },
          "devices": {
            "game": { "stream": { "monitoring": { "volume": 0.5, "muted": false }, "streaming": { "volume": 0.7, "muted": true } } },
            "chatRender": { "stream": { "monitoring": { "volume": 0.9, "muted": true }, "streaming": { "volume": 0.2, "muted": false } } }
          }
        }
        """;

    private const string Classic = """
        {
          "masters": { "classic": { "volume": 0.9, "muted": false } },
          "devices": { "media": { "classic": { "volume": 0.3, "muted": true } }, "aux": { "classic": { "muted": false } } }
        }
        """;

    private const string Devices = """
        [
          { "id": "sonar-own-id-1", "friendlyName": "Audio digitale (S/PDIF)", "dataFlow": "render" },
          { "id": "{0.0.0.00000000}.{aaaa}", "friendlyName": "4 - MAG 242F (AMD High Definition Audio Device)", "dataFlow": "render" },
          { "id": "mic-1", "friendlyName": "Audio digitale (S/PDIF)", "dataFlow": "capture" }
        ]
        """;

    private readonly TempDir _dir = new();
    private readonly FakeSonarServer _server = new();
    private readonly string _coreProps;

    public SonarClientTests()
    {
        _coreProps = Path.Combine(_dir.Path, "coreProps.json");
        File.WriteAllText(_coreProps, $$"""{ "address": "127.0.0.1:6326", "ggEncryptedAddress": "{{GgAddress}}" }""");
        _server.Routes[$"GET https://{GgAddress}/subApps"] = $$"""{ "subApps": { "sonar": { "isRunning": true, "metadata": { "webServerAddress": "{{SonarWeb.TrimEnd('/')}}" } } } }""";
        _server.Routes[$"GET {SonarWeb}mode/"] = "\"stream\"";
        _server.Routes[$"GET {SonarWeb}volumeSettings/streamer"] = Streamer;
        _server.Routes[$"GET {SonarWeb}streamRedirections"] = """[{ "streamRedirectionId": "streaming", "deviceId": "x" }, { "streamRedirectionId": "monitoring", "deviceId": "{0.0.0.00000000}.{aaaa}" }]""";
        _server.Routes[$"GET {SonarWeb}audioDevices"] = Devices;
    }

    public void Dispose() => _dir.Dispose();

    private SonarClient Client() => new([_coreProps], handler: _server);

    [Fact]
    public async Task Reads_Streamer_mode_channels_for_you_and_for_the_stream()
    {
        using var client = Client();
        var state = await client.ReadAsync();

        Assert.NotNull(state);
        Assert.True(state.Streamer);
        var game = state.Channels.Single(c => c.Id == "game");
        Assert.Equal(0.5f, game.Volume, 3);
        Assert.Equal(0.7f, game.StreamVolume!.Value, 3);
        Assert.True(game.StreamMuted);
        Assert.Equal(["master", "game", "chatRender"], state.Channels.Select(c => c.Id));
        Assert.Equal("{0.0.0.00000000}.{aaaa}", state.OutputDeviceId);
        Assert.Equal("4 - MAG 242F (AMD High Definition Audio Device)", state.OutputDeviceName);
        Assert.Null(client.Problem);

        // Sonar's server hangs on reused connections.
        Assert.All(_server.Requests, r => Assert.True(r.ConnectionClose));
    }

    [Fact]
    public void Reads_Classic_mode_and_skips_incomplete_channels()
    {
        using var document = JsonDocument.Parse(Classic);
        var channels = SonarClient.ParseVolumes(document.RootElement, streamer: false);

        Assert.Equal(["master", "media"], channels.Select(c => c.Id));
        Assert.True(channels[1].Muted);
        Assert.Null(channels[1].StreamVolume);
    }

    [Fact]
    public async Task Writes_go_to_the_routes_of_the_current_mode()
    {
        using var client = Client();
        Assert.True(await client.SetVolumeAsync("game", "streaming", 0.25f));
        Assert.True(await client.SetMuteAsync("chatRender", null, true));
        Assert.Contains($"PUT {SonarWeb}volumeSettings/streamer/streaming/game/Volume/0.25", _server.Log);
        Assert.Contains($"PUT {SonarWeb}volumeSettings/streamer/monitoring/chatRender/isMuted/true", _server.Log);

        _server.Routes[$"GET {SonarWeb}mode/"] = "classic";
        Assert.True(await client.SetVolumeAsync("media", null, 0.5f));
        Assert.True(await client.SetMuteAsync("media", null, false));
        Assert.Contains($"PUT {SonarWeb}volumeSettings/classic/media/Volume/0.5", _server.Log);
        Assert.Contains($"PUT {SonarWeb}volumeSettings/classic/media/Mute/false", _server.Log);

        Assert.False(await client.SetVolumeAsync("nope", null, 0.5f));
        Assert.False(await client.SetVolumeAsync("game", "elsewhere", 0.5f));
    }

    [Fact]
    public async Task Output_switch_uses_Sonars_id_for_the_device()
    {
        using var client = Client();

        // Windows' id isn't in Sonar's list: matched by name (render devices only).
        Assert.True(await client.SetOutputAsync("{0.0.0.00000000}.{spdif}", "Audio digitale (S/PDIF)"));
        Assert.Contains($"PUT {SonarWeb}streamRedirections/monitoring/deviceId/sonar-own-id-1", _server.Log);

        // Classic mode: every channel that plays sound moves.
        _server.Routes[$"GET {SonarWeb}mode/"] = "\"classic\"";
        _server.Routes[$"GET {SonarWeb}volumeSettings/classic"] = Classic;
        _server.Routes[$"GET {SonarWeb}classicRedirections"] = """[{ "id": "game", "deviceId": "x" }]""";
        Assert.True(await client.SetOutputAsync("{0.0.0.00000000}.{aaaa}", "whatever"));
        foreach (var channel in SonarClient.RenderChannels)
        {
            Assert.Contains($"PUT {SonarWeb}classicRedirections/{channel}/deviceId/%7B0.0.0.00000000%7D.%7Baaaa%7D", _server.Log);
        }
    }

    [Fact]
    public async Task A_route_that_disappeared_means_Sonar_needs_an_update()
    {
        _server.Routes.Remove($"GET {SonarWeb}volumeSettings/streamer");
        using var client = Client();

        Assert.Null(await client.ReadAsync());
        Assert.Equal("needs_update", client.Problem);
    }

    [Fact]
    public async Task Without_GG_or_with_a_non_local_address_nothing_is_sent()
    {
        using (var none = new SonarClient([Path.Combine(_dir.Path, "missing.json")], handler: _server))
        {
            Assert.Null(await none.ReadAsync());
            Assert.Null(none.Problem);
        }

        _server.Routes[$"GET https://{GgAddress}/subApps"] = """{ "subApps": { "sonar": { "metadata": { "webServerAddress": "http://203.0.113.5:61234" } } } }""";
        using var client = Client();
        Assert.Null(await client.ReadAsync());
        Assert.DoesNotContain(_server.Log, l => l.Contains("203.0.113.5"));
    }

    [Fact]
    public async Task Sonar_restarting_on_a_new_port_is_found_again()
    {
        using var client = Client();
        Assert.NotNull(await client.ReadAsync());

        _server.Down.Add("127.0.0.1:61234");
        Assert.Null(await client.ReadAsync());

        const string moved = "http://127.0.0.1:61300/";
        _server.Routes[$"GET https://{GgAddress}/subApps"] = $$"""{ "subApps": { "sonar": { "metadata": { "webServerAddress": "{{moved}}" } } } }""";
        foreach (var route in _server.Routes.Keys.Where(k => k.Contains(SonarWeb)).ToList())
        {
            _server.Routes[route.Replace(SonarWeb, moved)] = _server.Routes[route];
        }

        Assert.NotNull(await client.ReadAsync());
    }

    private sealed class FakeSonarServer : HttpMessageHandler
    {
        public Dictionary<string, string> Routes { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Down { get; } = [];

        public List<string> Log { get; } = [];

        public List<(string Line, bool ConnectionClose)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var line = $"{request.Method} {request.RequestUri!.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped)}";
            Log.Add(line);
            Requests.Add((line, request.Headers.ConnectionClose == true));
            if (Down.Contains(request.RequestUri.Authority))
            {
                throw new HttpRequestException("connection refused");
            }

            if (request.Method == HttpMethod.Put)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            return Task.FromResult(Routes.TryGetValue(line, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
