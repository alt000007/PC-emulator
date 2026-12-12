using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using PocketPC.Core.Devices;

namespace PocketPC.Core.Remote;

/// <summary>
/// Writes a phone's live connection as Server-Sent Events (<c>text/event-stream</c>) over the same
/// mutual-TLS connection as every other request:
/// <list type="bullet">
/// <item><c>event: snapshot</c> first, with every section: <c>{"remoteApi":1,"sections":{…}}</c></item>
/// <item><c>event: state</c> for each change: <c>{"section":"sound","value":{…}}</c> (value null = section gone)</item>
/// <item><c>event: bye</c> just before the PC ends it: <c>{"reason":"revoked"|"remote_not_allowed"|"shutting_down"|"session_expired"|"locked"}</c></item>
/// <item>a <c>: ping</c> comment line when nothing happened for a while, so both sides notice a dead connection.</item>
/// </list>
/// While a phone streams, its stream opens one too, with <c>?stream=1&amp;overlay=0|1</c>: the safety rules (local
/// input wins, letting go of held input when it's gone) follow these connections.
/// </summary>
public static class LiveStream
{
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(20);

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <param name="sessionValid">Checked at every keep-alive: the phone's session token is still good (an open live
    /// connection keeps it alive). When it isn't (locked, reset, too old), the PC ends the connection with
    /// <c>session_expired</c>.</param>
    public static async Task RunAsync(
        HttpContext http, RemoteControl remote, PairedDevice device, string? address, TimeSpan heartbeat, Func<bool>? sessionValid = null)
    {
        // "?stream=1&overlay=1&sdr=1": a phone's stream holds this connection open while it streams (its safety
        // link), so the PC knows a phone is controlling it, whether its on-screen controller is shown, and whether it
        // streams in SDR and wants Windows HDR off meanwhile (so the picture isn't washed out).
        var query = http.Request.Query;
        var streaming = query["stream"] == "1";
        var options = new LiveOptions(streaming, streaming && query["overlay"] == "1", streaming && query["sdr"] == "1");
        using var subscription = remote.State.Subscribe(device, options);
        var snapshot = remote.State.Snapshot();
        var aborted = http.RequestAborted;

        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var kind = !options.Streaming ? "remote.live"
            : "remote.live (streaming" + (options.Overlay ? ", on-screen controller" : "") + (options.CleanSdr ? ", SDR" : "") + ")";
        remote.Commands.LogEvent(device, address, kind, "opened");
        var outcome = "closed by phone";
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(aborted, subscription.Closed);
            await WriteEventAsync(response, "snapshot", new { remoteApi = RemoteStateHub.ApiVersion, sections = snapshot }, stop.Token);

            while (true)
            {
                var changed = await subscription.WaitAsync(heartbeat, aborted);
                if (sessionValid is not null && !sessionValid())
                {
                    subscription.Close("session_expired");
                    break;
                }

                if (!changed)
                {
                    await WriteRawAsync(response, ": ping\n\n", stop.Token);
                    continue;
                }

                foreach (var (section, value) in subscription.TakePending())
                {
                    await WriteEventAsync(response, "state", new { section, value }, stop.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Phone went away, or the PC closed the connection (revoked, Remote switched off, shutting down).
        }
        catch (IOException)
        {
            // Connection dropped mid-write.
        }

        if (subscription.CloseReason is { } reason)
        {
            outcome = "closed: " + reason;
            if (!aborted.IsCancellationRequested)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await WriteEventAsync(response, "bye", new { reason }, timeout.Token);
                }
                catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // Best effort: the phone also learns it on its next request (403).
                }
            }
        }

        remote.Commands.LogEvent(device, address, kind, outcome);
    }

    /// <summary>One SSE event. JSON never contains raw newlines, so it fits on a single <c>data:</c> line.</summary>
    public static Task WriteEventAsync(HttpResponse response, string name, object data, CancellationToken ct) =>
        WriteRawAsync(response, $"event: {name}\ndata: {JsonSerializer.Serialize(data, WebJson)}\n\n", ct);

    private static async Task WriteRawAsync(HttpResponse response, string text, CancellationToken ct)
    {
        await response.Body.WriteAsync(Encoding.UTF8.GetBytes(text), ct);
        await response.Body.FlushAsync(ct);
    }
}
