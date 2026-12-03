using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Status;

/// <summary>What the PC knows about OBS: whether PocketPC is connected to it, and whether it's live or recording.</summary>
/// <param name="State">
/// <c>connected</c>, <c>connecting</c>, <c>not_running</c> (nothing answers on its port), <c>disabled</c> (OBS's
/// WebSocket server is off), <c>no_password</c> (OBS asks for one that isn't in its settings file),
/// <c>auth_failed</c> (the password in OBS's settings was refused) or <c>stopped</c> (no phone is watching).
/// </param>
public sealed record ObsState(string State, bool Streaming, bool Recording)
{
    public static readonly ObsState Stopped = new("stopped", false, false);
}

/// <summary>OBS's WebSocket server settings, as OBS saved them.</summary>
/// <param name="Source">The file they came from (<c>user.ini</c>, <c>global.ini</c> or <c>config.json</c>).</param>
public sealed record ObsSettings(bool Enabled, int Port, string? Password, string? Source = null);

/// <summary>Live / recording state from OBS, kept up to date while a phone watches.</summary>
public interface IObs : IDisposable
{
    /// <summary>Raised (on any thread) when <see cref="Current"/> changes.</summary>
    event EventHandler? Changed;

    ObsState Current { get; }

    /// <summary>Connects and keeps connected (reconnecting when OBS starts) until <see cref="Stop"/>. Idempotent.</summary>
    void Start();

    void Stop();
}

/// <summary>
/// obs-websocket 5 (built into OBS since 28) on 127.0.0.1. Subscribes to output events only, so OBS tells PocketPC
/// when streaming or recording starts or stops: nothing is polled. The password is read from OBS's own settings
/// (see <see cref="ReadSettings"/>) each time it connects and only kept for the handshake; PocketPC never stores it
/// and never sends it to the phone.
/// Runs only between <see cref="Start"/> and <see cref="Stop"/> (while a phone has the Remote tab open).
/// </summary>
public sealed class ObsClient : IObs
{
    /// <summary>obs-websocket's event subscription bit for stream/record output events.</summary>
    private const int OutputEvents = 1 << 6;

    private const int AuthenticationFailed = 4009;

    private static readonly TimeSpan RetryNotRunning = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryRefused = TimeSpan.FromSeconds(30);

    private readonly Func<ObsSettings?> _settings;
    private readonly Func<Uri, CancellationToken, Task<WebSocket>> _connect;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private CancellationTokenSource? _run;
    private Task _loop = Task.CompletedTask;
    private ObsState _current = ObsState.Stopped;

    /// <param name="settings">Reads OBS's settings file; null when OBS isn't installed (or never saved them).</param>
    /// <param name="connect">Opens the WebSocket (tests pass their own); by default a <see cref="ClientWebSocket"/>.</param>
    public ObsClient(Func<ObsSettings?> settings, Func<Uri, CancellationToken, Task<WebSocket>>? connect = null, ILogger? logger = null)
    {
        _settings = settings;
        _connect = connect ?? ConnectDefaultAsync;
        _logger = logger ?? NullLogger.Instance;
    }

    public event EventHandler? Changed;

    public ObsState Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_run is not null)
            {
                return;
            }

            _run = new CancellationTokenSource();
            var token = _run.Token;
            _loop = Task.Run(() => RunAsync(token));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? run;
        Task loop;
        lock (_lock)
        {
            run = _run;
            _run = null;
            loop = _loop;
        }

        if (run is null)
        {
            return;
        }

        run.Cancel();
        try
        {
            loop.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // the loop logs its own errors
        }

        run.Dispose();
        Set(ObsState.Stopped);
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Reads obs-websocket's settings from OBS's settings folder (<c>%APPDATA%\obs-studio</c>), where OBS keeps them:
    /// the <c>[OBSWebSocket]</c> section of <c>user.ini</c> (OBS 31 and later) or <c>global.ini</c> (obs-websocket 5.3
    /// and later), else the older <c>plugin_config\obs-websocket\config.json</c>. Null when none has them (OBS isn't
    /// installed, or its WebSocket settings were never opened).
    /// </summary>
    public static ObsSettings? ReadSettings(string obsConfigDirectory) =>
        ReadIni(Path.Combine(obsConfigDirectory, "user.ini"))
        ?? ReadIni(Path.Combine(obsConfigDirectory, "global.ini"))
        ?? ReadJson(Path.Combine(obsConfigDirectory, "plugin_config", "obs-websocket", "config.json"));

    /// <summary>
    /// OBS's ini format: <c>[Section]</c> lines and <c>Key=Value</c> lines. A key that isn't there has obs-websocket's
    /// default: server off, port 4455, password required.
    /// </summary>
    private static ObsSettings? ReadIni(string path)
    {
        Dictionary<string, string> values;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var inSection = false;
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inSection = line[1..^1].Trim() == "OBSWebSocket";
                    continue;
                }

                var equals = line.IndexOf('=');
                if (inSection && equals > 0)
                {
                    values[line[..equals].Trim()] = line[(equals + 1)..].Trim();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (values.Count == 0)
        {
            return null;
        }

        var enabled = values.TryGetValue("ServerEnabled", out var e1) && e1.Equals("true", StringComparison.OrdinalIgnoreCase);
        var port = values.TryGetValue("ServerPort", out var p) && int.TryParse(p, out var number) && number is > 0 and < 65536 ? number : 4455;
        var auth = !values.TryGetValue("AuthRequired", out var a) || !a.Equals("false", StringComparison.OrdinalIgnoreCase);
        var password = auth && values.TryGetValue("ServerPassword", out var pw) && pw.Length > 0 ? pw : null;
        return new ObsSettings(enabled, port, password, Path.GetFileName(path));
    }

    private static ObsSettings? ReadJson(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var enabled = !root.TryGetProperty("server_enabled", out var e) || e.ValueKind != JsonValueKind.False;
            var port = root.TryGetProperty("server_port", out var p) && p.TryGetInt32(out var number) && number is > 0 and < 65536 ? number : 4455;
            var auth = !root.TryGetProperty("auth_required", out var a) || a.ValueKind != JsonValueKind.False;
            var password = auth && root.TryGetProperty("server_password", out var pw) && pw.ValueKind == JsonValueKind.String ? pw.GetString() : null;
            return new ObsSettings(enabled, port, string.IsNullOrEmpty(password) ? null : password, "config.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>obs-websocket's challenge answer: base64(sha256(base64(sha256(password + salt)) + challenge)).</summary>
    public static string AuthenticationString(string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    private static async Task<WebSocket> ConnectDefaultAsync(Uri uri, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("obswebsocket.json");
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await socket.ConnectAsync(uri, timeout.Token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private void Set(ObsState state)
    {
        lock (_lock)
        {
            if (_current == state)
            {
                return;
            }

            _current = state;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan retry;
            var settings = _settings();
            if (settings is null)
            {
                Set(new ObsState("not_running", false, false));
                retry = RetryRefused;
            }
            else if (!settings.Enabled)
            {
                Set(new ObsState("disabled", false, false));
                retry = RetryRefused;
            }
            else
            {
                retry = await SessionAsync(settings, ct);
            }

            try
            {
                await Task.Delay(retry, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One connection, until it drops. Returns how long to wait before the next try.</summary>
    private async Task<TimeSpan> SessionAsync(ObsSettings settings, CancellationToken ct)
    {
        WebSocket socket;
        try
        {
            Set(Current with { State = "connecting" });
            socket = await _connect(new Uri($"ws://127.0.0.1:{settings.Port}"), ct);
        }
        catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or System.Net.Http.HttpRequestException)
        {
            if (!ct.IsCancellationRequested)
            {
                Set(new ObsState("not_running", false, false));
            }

            return RetryNotRunning;
        }

        using (socket)
        {
            try
            {
                return await TalkAsync(socket, settings, ct);
            }
            catch (Exception e) when (e is WebSocketException or IOException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                _logger.LogDebug(e, "OBS connection dropped");
                if (!ct.IsCancellationRequested)
                {
                    Set(new ObsState("not_running", false, false));
                }

                return RetryNotRunning;
            }
            catch (OperationCanceledException)
            {
                try
                {
                    using var close = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "PocketPC stopped watching", close.Token);
                }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
                {
                    // gone already
                }

                return TimeSpan.Zero;
            }
        }
    }

    private async Task<TimeSpan> TalkAsync(WebSocket socket, ObsSettings settings, CancellationToken ct)
    {
        // Hello → Identify (with the challenge answer when OBS asks) → Identified.
        var hello = await ReceiveAsync(socket, ct);
        if (hello is null || hello["op"]?.GetValue<int>() != 0)
        {
            throw new InvalidOperationException("OBS didn't say hello");
        }

        var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = OutputEvents };
        if (hello["d"]?["authentication"] is JsonObject auth)
        {
            if (settings.Password is null)
            {
                Set(new ObsState("no_password", false, false));
                return RetryRefused;
            }

            identify["authentication"] = AuthenticationString(
                settings.Password, auth["salt"]!.GetValue<string>(), auth["challenge"]!.GetValue<string>());
        }

        await SendAsync(socket, new JsonObject { ["op"] = 1, ["d"] = identify }, ct);
        var identified = await ReceiveAsync(socket, ct);
        if (identified is null)
        {
            if (socket.CloseStatus == (WebSocketCloseStatus)AuthenticationFailed)
            {
                Set(new ObsState("auth_failed", false, false));
                return RetryRefused;
            }

            throw new InvalidOperationException("OBS closed the connection: " + socket.CloseStatusDescription);
        }

        // Where things stand now; from here on OBS sends events.
        await SendAsync(socket, Request("GetStreamStatus", "stream"), ct);
        await SendAsync(socket, Request("GetRecordStatus", "record"), ct);
        var streaming = false;
        var recording = false;
        Set(new ObsState("connected", false, false));
        _logger.LogInformation("Connected to OBS on port {Port}", settings.Port);

        while (true)
        {
            var message = await ReceiveAsync(socket, ct);
            if (message is null)
            {
                Set(new ObsState("not_running", false, false)); // OBS quit
                return RetryNotRunning;
            }

            var op = message["op"]?.GetValue<int>();
            var d = message["d"];
            bool? active = null;
            string? which = null;
            if (op == 7 && d?["requestStatus"]?["result"]?.GetValue<bool>() == true)
            {
                which = d["requestId"]?.GetValue<string>();
                active = d["responseData"]?["outputActive"]?.GetValue<bool>();
            }
            else if (op == 5)
            {
                which = d?["eventType"]?.GetValue<string>() switch
                {
                    "StreamStateChanged" => "stream",
                    "RecordStateChanged" => "record",
                    _ => null,
                };
                active = d?["eventData"]?["outputActive"]?.GetValue<bool>();
            }

            if (active is { } value && which is not null)
            {
                if (which == "stream")
                {
                    streaming = value;
                }
                else if (which == "record")
                {
                    recording = value;
                }

                Set(new ObsState("connected", streaming, recording));
            }
        }
    }

    private static JsonObject Request(string type, string id) =>
        new() { ["op"] = 6, ["d"] = new JsonObject { ["requestType"] = type, ["requestId"] = id } };

    private static async Task SendAsync(WebSocket socket, JsonObject message, CancellationToken ct) =>
        await socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, ct);

    /// <summary>The next text message, or null when the other side closed.</summary>
    private static async Task<JsonNode?> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > 1024 * 1024)
            {
                throw new InvalidOperationException("OBS message too large");
            }

            if (result.EndOfMessage)
            {
                return JsonNode.Parse(message.ToArray());
            }
        }
    }
}
