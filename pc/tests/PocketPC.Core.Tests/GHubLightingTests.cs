using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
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
/// Asking Logitech G HUB which app has the lights, against a fake G HUB agent (a WebSocket on 127.0.0.1) that
/// answers like the real one did on the test PC: a greeting first, other messages it pushes, then the answer.
/// </summary>
public sealed class GHubLightingTests : IAsyncLifetime
{
    /// <summary>The real answer on the test PC while Opera GX had the lights (G HUB, December 2026).</summary>
    private const string OperaOnTop = """
        {
         "msgId": "MSGID",
         "verb": "GET",
         "path": "/api/v1/integrations/active/top",
         "origin": "backend",
         "result": { "code": "SUCCESS", "what": "" },
         "payload": {
          "@type": "type.googleapis.com/logi.protocol.integrations.InstanceInfo",
          "instanceGuid": "7b8fa44b-424c-4b9d-815c-635d48fa03ee",
          "sdkType": "LIGHTING",
          "integrationGuid": "ef3d2043f67434f6"
         }
        }
        """;

    /// <summary>G HUB's record of Opera GX on the test PC (shortened; the fields PocketPC reads are as they were).</summary>
    private const string OperaRecord = """
        {
         "targetApplication": { "applicationPath": "C:\\Users\\me\\AppData\\Local\\Programs\\Opera GX\\opera.exe", "isCustom": false },
         "supportedApplicationIds": [ "420fd454-0c36-499d-bde4-146823b16147" ],
         "name": "Opera GX",
         "guid": "ef3d2043f67434f6",
         "enabled": true,
         "ledSdk": { "enabled": true, "instantiatedOnce": false, "configOptions": [] }
        }
        """;

    private readonly ConcurrentQueue<(string Verb, string Path)> _asked = new();
    private WebApplication _app = null!;
    private Uri _agent = null!;
    private string? _subProtocol;

    /// <summary>How the fake agent answers: the reply template (MSGID is replaced), or null to never answer.</summary>
    private string? _reply = OperaOnTop;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Run(HandleAsync);
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _agent = new Uri("ws://" + new Uri(address).Authority);
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task HandleAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            return;
        }

        _subProtocol = ctx.WebSockets.WebSocketRequestedProtocols.FirstOrDefault();
        using var socket = await ctx.WebSockets.AcceptWebSocketAsync("json");
        await Send(socket, """{ "msgId": "", "verb": "OPTIONS", "path": "/", "origin": "backend" }""");
        var buffer = new byte[16 * 1024];
        while (socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult received;
            try
            {
                received = await socket.ReceiveAsync(buffer, ctx.RequestAborted);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
                return;
            }

            if (received.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count));
            var id = doc.RootElement.GetProperty("msgId").GetString()!;
            _asked.Enqueue((doc.RootElement.GetProperty("verb").GetString()!, doc.RootElement.GetProperty("path").GetString()!));
            if (_reply is null)
            {
                continue; // a G HUB that never answers
            }

            // The real agent pushes other messages too; the answer is the one with our msgId.
            await Send(socket, """{ "msgId": "", "verb": "BROADCAST", "path": "/devices/state/changed", "origin": "backend" }""");
            await Send(socket, _reply.Replace("MSGID", id, StringComparison.Ordinal));
        }
    }

    private static Task Send(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    [Fact]
    public async Task G_HUB_is_asked_one_read_only_question_and_its_answer_names_the_app_on_top()
    {
        var answer = await GHubLighting.AskTopAsync(_agent, TimeSpan.FromSeconds(5));

        Assert.True(answer.Answered);
        Assert.Equal("ef3d2043f67434f6", answer.Integration);
        Assert.Null(answer.Problem);
        Assert.Equal([("GET", GHubLighting.TopPath)], _asked.ToList()); // nothing else is ever sent to G HUB
        Assert.Equal("json", _subProtocol);
    }

    [Fact]
    public async Task An_error_from_G_HUB_is_reported_and_not_read_as_an_app()
    {
        _reply = """{ "msgId": "MSGID", "verb": "GET", "path": "/api/v1/integrations/active/top", "origin": "backend", "result": { "code": "NO_SUCH_PATH", "what": "message path not found." } }""";

        var answer = await GHubLighting.AskTopAsync(_agent, TimeSpan.FromSeconds(5));

        Assert.True(answer.Answered);
        Assert.Null(answer.Integration);
        Assert.Contains("NO_SUCH_PATH", answer.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_app_on_top_is_none_not_an_error()
    {
        _reply = """{ "msgId": "MSGID", "verb": "GET", "path": "/api/v1/integrations/active/top", "origin": "backend", "result": { "code": "SUCCESS", "what": "" }, "payload": { "@type": "type.googleapis.com/logi.protocol.integrations.InstanceInfo" } }""";

        var answer = await GHubLighting.AskTopAsync(_agent, TimeSpan.FromSeconds(5));

        Assert.True(answer.Answered);
        Assert.Null(answer.Integration);
        Assert.Null(answer.Problem);
    }

    [Fact]
    public async Task A_G_HUB_that_never_answers_is_given_up_on_in_time()
    {
        _reply = null;
        var watch = Stopwatch.StartNew();

        var answer = await GHubLighting.AskTopAsync(_agent, TimeSpan.FromMilliseconds(300));

        Assert.False(answer.Answered);
        Assert.Null(answer.Integration);
        Assert.Contains("didn't answer", answer.Problem, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task No_G_HUB_listening_is_reported_not_assumed()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // nothing listens there now

        var answer = await GHubLighting.AskTopAsync(new Uri($"ws://127.0.0.1:{port}"), TimeSpan.FromSeconds(5));

        Assert.False(answer.Answered);
        Assert.Null(answer.Integration);
        Assert.NotNull(answer.Problem);
    }

    [Fact]
    public void Only_the_answer_to_our_question_counts_and_odd_messages_are_ignored()
    {
        Assert.Null(GHubLighting.ReadTop(OperaOnTop.Replace("MSGID", "someone-else", StringComparison.Ordinal), "ours"));
        Assert.Null(GHubLighting.ReadTop("not json", "ours"));
        Assert.Null(GHubLighting.ReadTop("[1,2]", "ours"));
        Assert.Equal("ef3d2043f67434f6", GHubLighting.ReadTop(OperaOnTop.Replace("MSGID", "ours", StringComparison.Ordinal), "ours")!.Integration);
    }

    [Fact]
    public void Opera_GX_holding_the_lights_is_needs_setup_naming_it_with_the_step_that_frees_them()
    {
        var opera = GHubLighting.ReadIntegration(OperaRecord)!;
        Assert.Equal("Opera GX", opera.Name);
        Assert.Equal(@"C:\Users\me\AppData\Local\Programs\Opera GX\opera.exe", opera.ApplicationPath);

        var result = GHubLighting.HeldBy(opera);
        Assert.Equal(LightingState.NeedsSetup, result.State);
        Assert.False(result.Sent);
        Assert.Contains("Opera GX", result.Reason, StringComparison.Ordinal);
        Assert.Contains("checked with G HUB", result.Reason, StringComparison.Ordinal);
        Assert.Contains("opera://settings/gx_lights_settings", result.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void Other_apps_are_named_readably_with_a_general_step()
    {
        Assert.Equal("OBS", GHubLighting.ReadIntegration("""{ "name": "APPLET_OBS_NAME", "targetApplication": { "applicationPath": "" } }""")!.Name);
        Assert.Equal("GTA5_Enhanced", GHubLighting.ReadIntegration("""{ "name": "", "targetApplication": { "applicationPath": "D:\\Grand Theft Auto V Enhanced\\GTA5_Enhanced.exe" } }""")!.Name);
        Assert.Equal("another app", GHubLighting.ReadIntegration("""{ }""")!.Name);
        Assert.Null(GHubLighting.ReadIntegration("not json"));

        var result = GHubLighting.HeldBy(new GHubLighting.IntegrationInfo("FortniteClient-Win64-Shipping.exe", @"D:\Fortnite\FortniteClient-Win64-Shipping.exe"));
        Assert.Equal(LightingState.NeedsSetup, result.State);
        Assert.Contains("FortniteClient-Win64-Shipping.exe", result.Fix, StringComparison.Ordinal);
        Assert.DoesNotContain("Opera", result.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void PocketPC_recognises_its_own_record_and_not_another_copy()
    {
        var debug = new GHubLighting.IntegrationInfo("PocketPC", @"C:\Work\pc\bin\Debug\PocketPC.exe");
        Assert.True(GHubLighting.IsProgram(debug, @"c:\work\PC\bin\Debug\PocketPC.exe"));
        Assert.True(GHubLighting.IsProgram(debug, "C:/Work/pc/bin/Debug/PocketPC.exe"));
        Assert.False(GHubLighting.IsProgram(debug, @"C:\Users\me\AppData\Local\Programs\PocketPC\PocketPC.exe"));
        Assert.False(GHubLighting.IsProgram(debug, null));
        Assert.False(GHubLighting.IsProgram(new GHubLighting.IntegrationInfo("PocketPC", null), @"C:\Work\pc\bin\Debug\PocketPC.exe"));
    }
}
