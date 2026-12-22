using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Core.Tests;

/// <summary>
/// SteelSeries lighting off against a fake GameSense server on 127.0.0.1 that checks names and bodies the way the
/// SDK documents (capital game and event names, non-empty handlers, 400 for an unknown game).
/// </summary>
public sealed class GameSenseTests : IAsyncLifetime
{
    private readonly ConcurrentQueue<(string Route, JsonNode Body)> _requests = new();
    private readonly TempDir _dir = new();
    private readonly HashSet<string> _games = [];
    private readonly HashSet<string> _refusedEvents = [];
    private WebApplication _app = null!;
    private string _address = "";
    private string _engine3Props = "";
    private GameSenseLighting _lighting = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.Run(HandleAsync);
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _address = new Uri(address).Authority;

        _engine3Props = Path.Combine(_dir.Path, "SteelSeries Engine 3", "coreProps.json");
        _lighting = new GameSenseLighting([_engine3Props, Path.Combine(_dir.Path, "GG", "coreProps.json")], retryDelay: TimeSpan.FromMilliseconds(5));
    }

    public async Task DisposeAsync()
    {
        _lighting.Dispose();
        await _app.DisposeAsync();
        _dir.Dispose();
    }

    private void WriteProps(string address)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_engine3Props)!);
        File.WriteAllText(_engine3Props, $$"""{"address":"{{address}}","encryptedAddress":"127.0.0.1:1"}""");
    }

    private List<string> Routes() => _requests.Select(r => r.Route).ToList();

    private async Task HandleAsync(HttpContext ctx)
    {
        var body = await JsonNode.ParseAsync(ctx.Request.Body) ?? new JsonObject();
        var route = ctx.Request.Path.Value!.TrimStart('/');
        _requests.Enqueue((route, body));
        var game = body["game"]?.GetValue<string>() ?? "";
        var name = body["event"]?.GetValue<string>();
        bool ok;
        lock (_games)
        {
            ok = route switch
            {
                "game_metadata" => game.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '-' or '_') && _games.Add(game) | true,
                "bind_game_event" => _games.Contains(game) && body["handlers"] is JsonArray { Count: > 0 } && !_refusedEvents.Contains(name!),
                "game_event" => _games.Contains(game) && body["data"]?["value"] is not null,
                "stop_game" => _games.Contains(game),
                "remove_game" => _games.Remove(game),
                _ => false,
            };
        }

        ctx.Response.StatusCode = ok ? 200 : 400;
        await ctx.Response.WriteAsync(ok ? "{}" : """{"error":"bad request"}""");
    }

    [Fact]
    public async Task Registers_once_with_black_handlers_then_only_sends_events()
    {
        Assert.False(_lighting.Installed);
        WriteProps(_address);
        Assert.True(_lighting.Installed);

        var result = await _lighting.TurnOffAsync(CancellationToken.None);
        Assert.True(result.Sent);
        Assert.Equal(LightingState.SentNotConfirmed, result.State); // GameSense can't read the lights back

        var routes = Routes();
        Assert.Equal("game_metadata", routes[0]);
        Assert.Equal(4, routes.Count(r => r == "bind_game_event"));
        Assert.Equal(4, routes.Count(r => r == "game_event"));

        var metadata = _requests.First().Body;
        Assert.Equal(GameSenseLighting.Game, metadata["game"]!.GetValue<string>());
        Assert.Equal(GameSenseLighting.DeinitializeMs, metadata["deinitialize_timer_length_ms"]!.GetValue<int>());

        // Every handler is a solid black colour, applied on every event (value_optional).
        var binds = _requests.Where(r => r.Route == "bind_game_event").Select(r => r.Body).ToList();
        Assert.All(binds, b => Assert.True(b["value_optional"]!.GetValue<bool>()));
        var handlers = binds.SelectMany(b => b["handlers"]!.AsArray()).ToList();
        Assert.All(handlers, h =>
        {
            Assert.Equal("color", h!["mode"]!.GetValue<string>());
            Assert.Equal(0, h["color"]!["red"]!.GetValue<int>() + h["color"]!["green"]!.GetValue<int>() + h["color"]!["blue"]!.GetValue<int>());
            Assert.Null(h["rate"]); // solid, no flashing
        });
        Assert.Contains(handlers, h => h!["device-type"]!.GetValue<string>() == "rgb-per-key-zones" && h["zone"]!.GetValue<string>() == "all");
        Assert.Contains(handlers, h => h!["device-type"]!.GetValue<string>() == "rgb-zoned-device" && h["zone"]!.GetValue<string>() == "twenty-four");
        Assert.Contains(handlers, h => h!["device-type"]!.GetValue<string>() == "headset");

        // The keep-alive only sends events.
        _requests.Clear();
        Assert.True((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);
        Assert.Equal(["game_event", "game_event", "game_event", "game_event"], Routes());
    }

    [Fact]
    public async Task Release_stops_and_removes_PocketPC_from_GG()
    {
        WriteProps(_address);
        await _lighting.TurnOffAsync(CancellationToken.None);
        _requests.Clear();

        await _lighting.ReleaseAsync(CancellationToken.None);
        Assert.Equal(["stop_game", "remove_game"], Routes());
        lock (_games)
        {
            Assert.Empty(_games); // nothing of PocketPC's stays in GG
        }

        // The next privacy session registers again.
        _requests.Clear();
        Assert.True((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);
        Assert.Equal("game_metadata", Routes()[0]);
    }

    [Fact]
    public async Task GG_not_running_or_restarted()
    {
        // Installed but not running: no coreProps.json. Nothing is sent, and it says what to do.
        Directory.CreateDirectory(Path.GetDirectoryName(_engine3Props)!);
        Assert.True(_lighting.Installed);
        Assert.Equal(LightingState.NeedsSetup, _lighting.Check()!.State);
        var notRunning = await _lighting.TurnOffAsync(CancellationToken.None);
        Assert.Equal(LightingState.NeedsSetup, notRunning.State);
        Assert.Equal("Start SteelSeries GG.", notRunning.Fix);
        Assert.Empty(_requests);

        // An old coreProps.json pointing at a port nobody listens on: tried three times, then a failure with the fix.
        WriteProps("127.0.0.1:1");
        Assert.Null(_lighting.Check());
        var noAnswer = await _lighting.TurnOffAsync(CancellationToken.None);
        Assert.Equal(LightingState.Failed, noAnswer.State);
        Assert.False(noAnswer.Sent);
        Assert.NotNull(noAnswer.Fix);

        WriteProps(_address);
        Assert.True((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);

        // GG restarted on the same port and forgot PocketPC: the events fail, so it registers again after a short
        // wait, within the same round.
        lock (_games)
        {
            _games.Clear();
        }

        _requests.Clear();
        Assert.True((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);
        var routes = Routes();
        Assert.Equal("game_event", routes[0]); // refused
        Assert.Contains("game_metadata", routes); // registered again
        Assert.Equal("game_event", routes[^1]); // and switched off
    }

    [Fact]
    public void Without_a_SteelSeries_device_GG_is_not_offered()
    {
        WriteProps(_address);
        using var noDevice = new GameSenseLighting([_engine3Props], deviceConnected: () => false);
        Assert.Equal(LightingState.Unavailable, noDevice.Check()!.State);

        using var unknown = new GameSenseLighting([_engine3Props], deviceConnected: () => null); // couldn't tell: offered
        Assert.Null(unknown.Check());

        using var connected = new GameSenseLighting([_engine3Props], deviceConnected: () => true);
        Assert.Null(connected.Check());
    }

    [Fact]
    public async Task A_kind_of_device_GG_refuses_does_not_stop_the_rest()
    {
        WriteProps(_address);
        _refusedEvents.Add("ZONES"); // an older GG without "rgb-zoned-device"

        Assert.True((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);
        var events = _requests.Where(r => r.Route == "game_event").Select(r => r.Body["event"]!.GetValue<string>()).ToList();
        Assert.Equal(["KEYBOARD", "MOUSE", "HEADSET"], events);
    }

    [Fact]
    public async Task Only_loopback_addresses_are_used()
    {
        WriteProps("192.168.1.50:51248");
        Assert.False((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);

        File.WriteAllText(_engine3Props, "not json");
        Assert.False((await _lighting.TurnOffAsync(CancellationToken.None)).Sent);
        Assert.Empty(_requests);
    }
}
