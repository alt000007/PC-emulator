using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// Which app Logitech G HUB gives the lights to. G HUB keeps a stack of the apps using its lighting SDK
/// ("integrations") and shows only the top one's lighting: an app further down gets "OK" for every command and is
/// ignored. Measured on this project's test PC (G HUB 2026, December): Opera GX's "GX Lights" connected first and
/// stayed on top while PocketPC sent "off", also with PocketPC's window in the foreground, so nothing changed.
/// <list type="bullet">
/// <item>G HUB's own window reads that stack from G HUB's agent, a WebSocket on <c>127.0.0.1:9010</c> that speaks
/// JSON. PocketPC asks it one read-only question, <c>GET /api/v1/integrations/active/top</c>, and never sends
/// anything else there.</item>
/// <item>The answer is an integration id; G HUB's record of it
/// (<c>%LOCALAPPDATA%\LGHUB\integrations_config\&lt;id&gt;\config.json</c>) gives its name and program, so PocketPC
/// can say "Opera GX has the lights" and recognise itself.</item>
/// <item>If the agent can't be asked (an older or newer G HUB without this question, or no answer within the time
/// limit), nothing is assumed: the result stays "sent, not confirmed" and says it couldn't ask.</item>
/// </list>
/// </summary>
public static partial class GHubLighting
{
    /// <summary>G HUB's agent, as its own window reaches it.</summary>
    public static readonly Uri AgentAddress = new("ws://127.0.0.1:9010");

    /// <summary>The one question asked: the integration on top of G HUB's lighting stack.</summary>
    public const string TopPath = "/api/v1/integrations/active/top";

    /// <summary>The agent's answer: whether it answered, the integration on top (null: none), and what went wrong.</summary>
    public sealed record TopAnswer(bool Answered, string? Integration, string? Problem)
    {
        public static TopAnswer NotAsked(string problem) => new(false, null, problem);
    }

    /// <summary>G HUB's record of one integration: its name for people and the program it belongs to.</summary>
    public sealed record IntegrationInfo(string Name, string? ApplicationPath);

    /// <summary>
    /// Asks G HUB's agent which integration has the lights. Never throws (except when <paramref name="cancellation"/>
    /// is cancelled); gives up after <paramref name="timeout"/>.
    /// </summary>
    public static async Task<TopAnswer> AskTopAsync(Uri agent, TimeSpan timeout, CancellationToken cancellation = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);
        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("json");
        socket.Options.SetRequestHeader("Origin", "file://");
        var id = "pocketpc-" + Guid.NewGuid().ToString("N");
        try
        {
            await socket.ConnectAsync(agent, limit.Token).ConfigureAwait(false);
            var request = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
            {
                ["msgId"] = id,
                ["verb"] = "GET",
                ["path"] = TopPath,
            });
            await socket.SendAsync(request, WebSocketMessageType.Text, true, limit.Token).ConfigureAwait(false);

            // The agent greets first and may push other messages: read until the answer to this question.
            var buffer = new byte[64 * 1024];
            for (var messages = 0; messages < 50; messages++)
            {
                var text = new StringBuilder();
                ValueWebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(buffer.AsMemory(), limit.Token).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        return TopAnswer.NotAsked("G HUB closed the connection without answering");
                    }

                    text.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));
                    if (text.Length > 1024 * 1024)
                    {
                        return TopAnswer.NotAsked("G HUB's answer was too long");
                    }
                }
                while (!received.EndOfMessage);

                if (ReadTop(text.ToString(), id) is { } answer)
                {
                    await CloseQuietlyAsync(socket).ConfigureAwait(false);
                    return answer;
                }
            }

            return TopAnswer.NotAsked("G HUB didn't answer the question");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return TopAnswer.NotAsked($"G HUB didn't answer within {timeout.TotalSeconds:0.#} s");
        }
        catch (Exception e) when (e is WebSocketException or IOException or System.Net.Http.HttpRequestException or InvalidOperationException)
        {
            return TopAnswer.NotAsked("G HUB's agent couldn't be reached: " + e.Message);
        }
    }

    /// <summary>
    /// The answer to question <paramref name="id"/> in one message from the agent, or null when the message is about
    /// something else. Never throws on unexpected content.
    /// </summary>
    public static TopAnswer? ReadTop(string message, string id)
    {
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "msgId") != id)
            {
                return null;
            }

            var code = root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object ? Text(result, "code") : null;
            if (code != "SUCCESS")
            {
                var what = result.ValueKind == JsonValueKind.Object ? Text(result, "what") : null;
                return new TopAnswer(true, null, $"G HUB answered {code ?? "without a result"}{(string.IsNullOrWhiteSpace(what) ? "" : ": " + what)}");
            }

            var top = root.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object
                ? Text(payload, "integrationGuid")
                : null;
            return new TopAnswer(true, string.IsNullOrWhiteSpace(top) ? null : top, null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads G HUB's record of an integration (its <c>config.json</c>); null when it isn't one.</summary>
    public static IntegrationInfo? ReadIntegration(string configJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var path = root.TryGetProperty("targetApplication", out var target) && target.ValueKind == JsonValueKind.Object
                ? Text(target, "applicationPath")
                : null;
            path = string.IsNullOrWhiteSpace(path) ? null : path;
            return new IntegrationInfo(DisplayName(Text(root, "name"), path), path);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the integration belongs to this program (G HUB records the full path of the program that connected).</summary>
    public static bool IsProgram(IntegrationInfo integration, string? processPath) =>
        integration.ApplicationPath is { } path && processPath is not null
        && string.Equals(Normalize(path), Normalize(processPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>What privacy mode reports when G HUB gives the lights to another app: the app by name and the one step that frees them.</summary>
    public static LightingResult HeldBy(IntegrationInfo holder)
    {
        var name = holder.Name;
        var reason = $"G HUB gives the Logitech lights to {name}, which also uses them, and ignores PocketPC's command while {name} has them (checked with G HUB).";
        var fix = IsOperaGx(holder)
            ? "In Opera GX open Settings > GX Lights (opera://settings/gx_lights_settings) and turn off Logitech, or close Opera GX. While privacy mode is on, PocketPC checks again every few seconds."
            : $"Turn off {name}'s lighting control of Logitech devices, or close {name}. While privacy mode is on, PocketPC checks again every few seconds.";
        return LightingResult.NeedsSetup(reason, fix);
    }

    /// <summary>A name for people: G HUB's own built-in names look like <c>APPLET_OBS_NAME</c>; else the program's name.</summary>
    internal static string DisplayName(string? name, string? path)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var applet = AppletName().Match(name.Trim());
            return applet.Success ? applet.Groups[1].Value.Replace('_', ' ') : name.Trim();
        }

        var file = path is null ? null : Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);
        return string.IsNullOrWhiteSpace(file) ? "another app" : file;
    }

    private static bool IsOperaGx(IntegrationInfo holder) =>
        holder.Name.Contains("Opera GX", StringComparison.OrdinalIgnoreCase)
        || (holder.ApplicationPath?.Contains("Opera GX", StringComparison.OrdinalIgnoreCase) ?? false);

    private static string Normalize(string path) => path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task CloseQuietlyAsync(ClientWebSocket socket)
    {
        try
        {
            using var close = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, close.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            // The answer is in; how the connection ends doesn't matter.
        }
    }

    [GeneratedRegex("^APPLET_(.+)_NAME$")]
    private static partial Regex AppletName();
}
