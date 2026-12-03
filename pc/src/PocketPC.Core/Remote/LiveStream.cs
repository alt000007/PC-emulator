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
/// <item><c>event: bye</c> just before the PC ends it: <c>{"reason":"revoked"|"remote_not_allowed"|"shutting_down"}</c></item>
/// <item>a <c>: ping</c> comment line when nothing happened for a while, so both sides notice a dead connection.</item>
/// </list>
/// </summary>
public static class LiveStream
{
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(20);

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync(HttpContext http, RemoteControl remote, PairedDevice device, string? address, TimeSpan heartbeat)
    {
        using var subscription = remote.State.Subscribe(device);
        var snapshot = remote.State.Snapshot();
        var aborted = http.RequestAborted;

        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        remote.Commands.LogEvent(device, address, "remote.live", "opened");
        var outcome = "closed by phone";
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(aborted, subscription.Closed);
            await WriteEventAsync(response, "snapshot", new { remoteApi = RemoteStateHub.ApiVersion, sections = snapshot }, stop.Token);

            while (true)
            {
                var changed = await subscription.WaitAsync(heartbeat, aborted);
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

        remote.Commands.LogEvent(device, address, "remote.live", outcome);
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
