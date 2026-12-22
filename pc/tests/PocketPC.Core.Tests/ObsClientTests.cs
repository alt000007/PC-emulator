using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PocketPC.Core.Remote.Status;

namespace PocketPC.Core.Tests;

/// <summary>
/// Checks the OBS client against a fake obs-websocket 5 server on 127.0.0.1 that follows the protocol
/// (Hello → Identify → Identified, requests, output events, close code 4009 for a wrong password).
/// </summary>
public sealed class ObsClientTests : IAsyncLifetime
{
    private const string Password = "hunter2-obs";
    private const string Salt = "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=";
    private const string Challenge = "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY=";

    private readonly Channel<JsonNode> _received = Channel.CreateUnbounded<JsonNode>();
    private readonly TempDir _dir = new();
    private WebApplication _app = null!;
    private int _port;

    /// <summary>What the fake OBS does once a client is identified (send events, close…).</summary>
    private Func<WebSocket, Task> _afterIdentified = _ => Task.CompletedTask;

    private bool _serverAsksPassword = true;
    private bool _streaming = true;
    private bool _recording;
    private int _connections;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Run(async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            Interlocked.Increment(ref _connections);
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync("obswebsocket.json");
            try
            {
                await SessionAsync(socket);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
            {
                // the client went away
            }
        });
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _port = new Uri(address).Port;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _dir.Dispose();
    }

    private ObsClient Client(ObsSettings? settings) => new(() => settings);

    private ObsSettings Settings(string? password = Password) => new(true, _port, password);

    private async Task SessionAsync(WebSocket socket)
    {
        var hello = new JsonObject { ["obsWebSocketVersion"] = "5.5.4", ["rpcVersion"] = 1 };
        if (_serverAsksPassword)
        {
            hello["authentication"] = new JsonObject { ["challenge"] = Challenge, ["salt"] = Salt };
        }

        await SendAsync(socket, new JsonObject { ["op"] = 0, ["d"] = hello });

        var identify = await ReceiveAsync(socket);
        if (identify is null)
        {
            return; // the client gave up (no password)
        }

        _received.Writer.TryWrite(identify);
        if (_serverAsksPassword && identify["d"]?["authentication"]?.GetValue<string>() != Expected(Password))
        {
            await socket.CloseOutputAsync((WebSocketCloseStatus)4009, "Authentication failed.", CancellationToken.None);
            await ReceiveAsync(socket);
            return;
        }

        await SendAsync(socket, new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["negotiatedRpcVersion"] = 1 } });
        for (var i = 0; i < 2; i++)
        {
            var request = await ReceiveAsync(socket) ?? throw new IOException("client left");
            _received.Writer.TryWrite(request);
            var id = request["d"]!["requestId"]!.GetValue<string>();
            var type = request["d"]!["requestType"]!.GetValue<string>();
            var active = type == "GetStreamStatus" ? _streaming : _recording;
            await SendAsync(socket, new JsonObject
            {
                ["op"] = 7,
                ["d"] = new JsonObject
                {
                    ["requestType"] = type,
                    ["requestId"] = id,
                    ["requestStatus"] = new JsonObject { ["result"] = true, ["code"] = 100 },
                    ["responseData"] = new JsonObject { ["outputActive"] = active, ["outputTimecode"] = "00:00:00.000" },
                },
            });
        }

        // The test's script (events, quitting) runs while the connection is read until the client closes it.
        _ = _afterIdentified(socket);
        while (await ReceiveAsync(socket) is { } message)
        {
            _received.Writer.TryWrite(message);
        }

        if (socket.State == WebSocketState.CloseReceived)
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
    }

    /// <summary>The challenge answer, computed as the obs-websocket protocol document describes it.</summary>
    private static string Expected(string password)
    {
        using var sha = SHA256.Create();
        var base64Secret = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(password + Salt)));
        return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(base64Secret + Challenge)));
    }

    private static JsonObject Event(string type, bool active) => new()
    {
        ["op"] = 5,
        ["d"] = new JsonObject
        {
            ["eventType"] = type,
            ["eventIntent"] = 64,
            ["eventData"] = new JsonObject { ["outputActive"] = active, ["outputState"] = active ? "OBS_WEBSOCKET_OUTPUT_STARTED" : "OBS_WEBSOCKET_OUTPUT_STOPPED" },
        },
    };

    private static Task SendAsync(WebSocket socket, JsonNode message) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonNode?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[16384];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return JsonNode.Parse(message.ToArray());
            }
        }
    }

    private static async Task WaitFor(ObsClient client, Func<ObsState, bool> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition(client.Current))
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("OBS state never matched; last: " + client.Current);
    }

    [Fact]
    public async Task Connects_with_the_password_and_follows_output_events()
    {
        var events = Channel.CreateUnbounded<JsonObject>();
        _afterIdentified = async socket =>
        {
            await foreach (var e in events.Reader.ReadAllAsync())
            {
                await SendAsync(socket, e);
            }
        };

        using var client = Client(Settings());
        var changes = 0;
        client.Changed += (_, _) => Interlocked.Increment(ref changes);
        Assert.Equal(ObsState.Stopped, client.Current);

        client.Start();
        client.Start(); // idempotent
        await WaitFor(client, s => s is { State: "connected", Streaming: true, Recording: false });

        var identify = await _received.Reader.ReadAsync();
        Assert.Equal(1, identify["op"]!.GetValue<int>());
        Assert.Equal(1, identify["d"]!["rpcVersion"]!.GetValue<int>());
        Assert.Equal(64, identify["d"]!["eventSubscriptions"]!.GetValue<int>()); // outputs only
        Assert.Equal(Expected(Password), identify["d"]!["authentication"]!.GetValue<string>());
        Assert.Equal("GetStreamStatus", (await _received.Reader.ReadAsync())["d"]!["requestType"]!.GetValue<string>());
        Assert.Equal("GetRecordStatus", (await _received.Reader.ReadAsync())["d"]!["requestType"]!.GetValue<string>());

        await events.Writer.WriteAsync(Event("RecordStateChanged", true));
        await WaitFor(client, s => s is { Streaming: true, Recording: true });
        await events.Writer.WriteAsync(Event("SceneTransitionStarted", true)); // not an output: ignored
        await events.Writer.WriteAsync(Event("StreamStateChanged", false));
        await WaitFor(client, s => s is { State: "connected", Streaming: false, Recording: true });
        Assert.True(changes >= 3);

        client.Stop();
        Assert.Equal(ObsState.Stopped, client.Current);
        Assert.Equal(1, _connections);
        events.Writer.Complete();
    }

    [Fact]
    public async Task Without_a_password_request_it_still_connects()
    {
        _serverAsksPassword = false;
        _streaming = false;
        _recording = true;
        using var client = Client(Settings(password: null));

        client.Start();

        await WaitFor(client, s => s is { State: "connected", Streaming: false, Recording: true });
        var identify = await _received.Reader.ReadAsync();
        Assert.Null(identify["d"]!["authentication"]);
    }

    [Fact]
    public async Task A_wrong_password_reads_auth_failed()
    {
        using var client = Client(Settings(password: "not-it"));

        client.Start();

        await WaitFor(client, s => s.State == "auth_failed");
        Assert.False(client.Current.Streaming);
        client.Stop();
        Assert.Equal("stopped", client.Current.State);
    }

    [Fact]
    public async Task OBS_asking_for_a_password_that_isnt_saved_reads_no_password()
    {
        using var client = Client(Settings(password: null));

        client.Start();

        await WaitFor(client, s => s.State == "no_password");
    }

    [Fact]
    public async Task WebSocket_server_off_reads_disabled_and_nothing_connects()
    {
        using var client = Client(new ObsSettings(false, _port, Password));

        client.Start();

        await WaitFor(client, s => s.State == "disabled");
        await Task.Delay(50);
        Assert.Equal(0, _connections);
    }

    [Fact]
    public async Task OBS_not_installed_or_not_running_reads_not_running()
    {
        using (var notInstalled = Client(null))
        {
            notInstalled.Start();
            await WaitFor(notInstalled, s => s.State == "not_running");
        }

        // A port nothing listens on.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var notRunning = Client(new ObsSettings(true, closedPort, Password));
        notRunning.Start();
        await WaitFor(notRunning, s => s.State == "not_running");
    }

    [Fact]
    public async Task OBS_quitting_reads_not_running()
    {
        _afterIdentified = socket => socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "OBS is shutting down", CancellationToken.None);
        using var client = Client(Settings());

        client.Start();

        await WaitFor(client, s => s.State == "not_running" && _connections == 1);
        Assert.False(client.Current.Streaming);
    }

    [Fact]
    public void Reads_OBS_settings_from_user_ini_then_global_ini()
    {
        var obs = _dir.Path;
        Assert.Null(ObsClient.ReadSettings(obs));

        // OBS 33 (user.ini), as OBS writes it: a UTF-8 BOM, other sections around it.
        File.WriteAllText(Path.Combine(obs, "user.ini"), """
            [General]
            Pre31Migrated=true

            [OBSWebSocket]
            FirstLoad=false
            ServerEnabled=true
            ServerPort=4455
            AlertsEnabled=false
            AuthRequired=true
            ServerPassword=Xy7kQ2mNpL0aBcDe

            [Video]
            Renderer=Direct3D 11
            """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(Path.Combine(obs, "global.ini"), "[OBSWebSocket]\nServerEnabled=true\nServerPort=1111\n");
        Assert.Equal(new ObsSettings(true, 4455, "Xy7kQ2mNpL0aBcDe", "user.ini"), ObsClient.ReadSettings(obs));

        // Without the section in user.ini (OBS before 31): global.ini.
        File.WriteAllText(Path.Combine(obs, "user.ini"), "[General]\nPre31Migrated=false\n");
        File.WriteAllText(Path.Combine(obs, "global.ini"), "[OBSWebSocket]\r\nServerEnabled=true\r\nServerPort=4466\r\nAuthRequired=false\r\nServerPassword=unused\r\n");
        Assert.Equal(new ObsSettings(true, 4466, null, "global.ini"), ObsClient.ReadSettings(obs));

        // obs-websocket's defaults for keys it hasn't written: server off, port 4455, password required.
        File.WriteAllText(Path.Combine(obs, "global.ini"), "[OBSWebSocket]\nFirstLoad=false\n");
        Assert.Equal(new ObsSettings(false, 4455, null, "global.ini"), ObsClient.ReadSettings(obs));

        File.WriteAllText(Path.Combine(obs, "global.ini"), "[OBSWebSocket]\nServerEnabled=true\nServerPort=99999\nServerPassword=a=b\n");
        Assert.Equal(new ObsSettings(true, 4455, "a=b", "global.ini"), ObsClient.ReadSettings(obs));
    }

    [Fact]
    public void Reads_the_older_obs_websocket_config_json()
    {
        var obs = _dir.Path;
        var folder = Path.Combine(obs, "plugin_config", "obs-websocket");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "config.json");
        File.WriteAllText(Path.Combine(obs, "global.ini"), "[General]\nMaxLogs=10\n"); // no WebSocket section

        File.WriteAllText(path, """
            {"alerts_enabled":false,"auth_required":true,"first_load":false,"server_enabled":true,"server_password":"abc123","server_port":4466}
            """);
        Assert.Equal(new ObsSettings(true, 4466, "abc123", "config.json"), ObsClient.ReadSettings(obs));

        File.WriteAllText(path, """{"auth_required":false,"server_enabled":true,"server_password":"abc123","server_port":4455}""");
        Assert.Equal(new ObsSettings(true, 4455, null, "config.json"), ObsClient.ReadSettings(obs));

        File.WriteAllText(path, """{"server_enabled":false,"server_password":""}""");
        Assert.Equal(new ObsSettings(false, 4455, null, "config.json"), ObsClient.ReadSettings(obs));

        File.WriteAllText(path, """{"server_port":99999,"server_password":"x"}""");
        Assert.Equal(new ObsSettings(true, 4455, "x", "config.json"), ObsClient.ReadSettings(obs));

        File.WriteAllText(path, "{ broken");
        Assert.Null(ObsClient.ReadSettings(obs));

        File.WriteAllText(path, "[1, 2]");
        Assert.Null(ObsClient.ReadSettings(obs));
    }

    [Fact]
    public void Authentication_string_follows_the_protocol()
    {
        Assert.Equal(Expected(Password), ObsClient.AuthenticationString(Password, Salt, Challenge));
        Assert.NotEqual(Expected(Password), ObsClient.AuthenticationString("other", Salt, Challenge));
    }
}
