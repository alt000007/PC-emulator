using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Sound;

/// <summary>A Sonar channel's volume (0–1) and mute. In Streamer mode, also the stream mix's.</summary>
public sealed record SonarChannel(string Id, float Volume, bool Muted, float? StreamVolume = null, bool? StreamMuted = null);

/// <summary>What Sonar reports: its mode, the channels, and which real device you hear it on (Sonar's id and the device's name).</summary>
public sealed record SonarState(bool Streamer, IReadOnlyList<SonarChannel> Channels, string? OutputDeviceId, string? OutputDeviceName = null);

/// <summary>SteelSeries Sonar's channel mixer. Unofficial: <see cref="Problem"/> says when a route stopped working.</summary>
public interface ISonar
{
    /// <summary>"needs_update" when Sonar answered but a route of the last call is gone (a GG update changed it); else null.</summary>
    string? Problem { get; }

    /// <summary>Null when Sonar isn't running.</summary>
    Task<SonarState?> ReadAsync(CancellationToken cancellation = default);

    /// <summary><paramref name="mix"/>: null or "monitoring" (what you hear), "streaming" (what the stream hears; Streamer mode).</summary>
    Task<bool> SetVolumeAsync(string channel, string? mix, float volume, CancellationToken cancellation = default);

    Task<bool> SetMuteAsync(string channel, string? mix, bool muted, CancellationToken cancellation = default);

    /// <summary>Sends what you hear to this real device (Windows endpoint id and its name, matched against Sonar's list).</summary>
    Task<bool> SetOutputAsync(string deviceId, string deviceName, CancellationToken cancellation = default);
}

/// <summary>
/// Sonar's local web API, as reverse-engineered by the community. Every route is in this file.
/// <list type="bullet">
/// <item>Where: SteelSeries GG writes its own address to <c>%ProgramData%\SteelSeries\GG\coreProps.json</c>
/// (<c>ggEncryptedAddress</c>); GG's <c>/subApps</c> gives Sonar's address, which changes each time GG starts.</item>
/// <item>Only loopback addresses are used. GG's self-signed certificate is accepted for loopback only.</item>
/// <item>Connections are never reused: Sonar's server hangs on a kept-alive connection.</item>
/// </list>
/// </summary>
public sealed class SonarClient : ISonar, IDisposable
{
    /// <summary>Sonar's channels, in its own names. "master" is Sonar's master slider.</summary>
    public static readonly string[] Channels = ["master", "game", "chatRender", "media", "aux", "chatCapture"];

    /// <summary>Channels that play sound (chatCapture is the microphone).</summary>
    public static readonly string[] RenderChannels = ["game", "chatRender", "media", "aux"];

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    private readonly IReadOnlyList<string> _corePropsPaths;
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private Uri? _web;

    public SonarClient(IReadOnlyList<string>? corePropsPaths = null, ILogger? logger = null, HttpMessageHandler? handler = null)
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        _corePropsPaths = corePropsPaths ??
        [
            Path.Combine(programData, "SteelSeries", "GG", "coreProps.json"),
            Path.Combine(programData, "SteelSeries", "SteelSeries Engine 3", "coreProps.json"),
        ];
        _logger = logger ?? NullLogger.Instance;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = Timeout,
            PooledConnectionLifetime = TimeSpan.Zero,
            SslOptions = new SslClientAuthenticationOptions
            {
                // GG's HTTPS certificate is self-signed. Only loopback addresses are ever requested (checked below).
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            },
        })
        {
            Timeout = Timeout,
        };
    }

    public string? Problem { get; private set; }

    public async Task<SonarState?> ReadAsync(CancellationToken cancellation = default)
    {
        Problem = null;
        var web = await AddressAsync(cancellation);
        if (web is null)
        {
            return null;
        }

        var mode = await GetAsync(web, "mode/", cancellation);
        if (mode is null)
        {
            return null;
        }

        var streamer = mode.Value.ValueKind == JsonValueKind.String && mode.Value.GetString()!.Contains("stream", StringComparison.OrdinalIgnoreCase);
        var volumes = await GetAsync(web, streamer ? "volumeSettings/streamer" : "volumeSettings/classic", cancellation);
        var redirections = await GetAsync(web, streamer ? "streamRedirections" : "classicRedirections", cancellation);
        if (volumes is null)
        {
            return null;
        }

        var output = redirections is null ? null : ParseOutput(redirections.Value, streamer);
        var devices = output is null ? null : await GetAsync(web, "audioDevices", cancellation);
        return new SonarState(
            streamer,
            ParseVolumes(volumes.Value, streamer),
            output,
            devices is null || output is null ? null : DeviceName(devices.Value, output));
    }

    public async Task<bool> SetVolumeAsync(string channel, string? mix, float volume, CancellationToken cancellation = default)
    {
        var value = Math.Clamp(volume, 0f, 1f).ToString("0.###", CultureInfo.InvariantCulture);
        return await PutForModeAsync(channel, mix, streamer => $"{channel}/Volume/{value}", cancellation);
    }

    public async Task<bool> SetMuteAsync(string channel, string? mix, bool muted, CancellationToken cancellation = default)
    {
        var value = muted ? "true" : "false";
        return await PutForModeAsync(channel, mix, streamer => $"{channel}/{(streamer ? "isMuted" : "Mute")}/{value}", cancellation);
    }

    public async Task<bool> SetOutputAsync(string deviceId, string deviceName, CancellationToken cancellation = default)
    {
        var state = await ReadAsync(cancellation);
        var web = _web;
        if (web is null || state is null)
        {
            return false;
        }

        // Sonar's device ids are expected to be Windows' own; if not, its device list maps the name to its id.
        var devices = await GetAsync(web, "audioDevices", cancellation);
        var id = Uri.EscapeDataString(devices is null ? deviceId : MatchDevice(devices.Value, deviceId, deviceName) ?? deviceId);
        if (state.Streamer)
        {
            return await PutAsync(web, $"streamRedirections/monitoring/deviceId/{id}", cancellation);
        }

        var ok = true;
        foreach (var channel in RenderChannels)
        {
            ok &= await PutAsync(web, $"classicRedirections/{channel}/deviceId/{id}", cancellation);
        }

        return ok;
    }

    public void Dispose() => _http.Dispose();

    // ---- Parsing (public for tests) ----

    /// <summary>Reads <c>volumeSettings/classic</c> or <c>volumeSettings/streamer</c>, tolerating missing parts.</summary>
    public static IReadOnlyList<SonarChannel> ParseVolumes(JsonElement root, bool streamer)
    {
        var channels = new List<SonarChannel>();
        foreach (var id in Channels)
        {
            JsonElement node;
            if (id == "master")
            {
                if (!root.TryGetProperty("masters", out node))
                {
                    continue;
                }
            }
            else if (!root.TryGetProperty("devices", out var devices) || !devices.TryGetProperty(id, out node))
            {
                continue;
            }

            if (streamer)
            {
                if (node.TryGetProperty("stream", out var stream)
                    && stream.TryGetProperty("monitoring", out var monitoring)
                    && Level(monitoring) is { } heard)
                {
                    var sent = stream.TryGetProperty("streaming", out var streaming) ? Level(streaming) : null;
                    channels.Add(new SonarChannel(id, heard.Volume, heard.Muted, sent?.Volume, sent?.Muted));
                }
            }
            else if (node.TryGetProperty("classic", out var classic) && Level(classic) is { } level)
            {
                channels.Add(new SonarChannel(id, level.Volume, level.Muted));
            }
        }

        return channels;
    }

    /// <summary>The real device you hear: the monitoring redirection (Streamer) or the game channel's (Classic).</summary>
    public static string? ParseOutput(JsonElement root, bool streamer)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in root.EnumerateArray())
        {
            var key = streamer ? "streamRedirectionId" : "id";
            var wanted = streamer ? "monitoring" : "game";
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty(key, out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == wanted
                && item.TryGetProperty("deviceId", out var device) && device.ValueKind == JsonValueKind.String)
            {
                return device.GetString();
            }
        }

        return null;
    }

    /// <summary>The name Sonar's device list gives a device id.</summary>
    public static string? DeviceName(JsonElement devices, string deviceId)
    {
        if (devices.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in devices.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id)
                && string.Equals(id.GetString(), deviceId, StringComparison.OrdinalIgnoreCase)
                && item.TryGetProperty("friendlyName", out var name) && name.ValueKind == JsonValueKind.String)
            {
                return name.GetString();
            }
        }

        return null;
    }

    /// <summary>Sonar's id for an output: the same id if Sonar lists it, else the render device with the same name.</summary>
    public static string? MatchDevice(JsonElement devices, string deviceId, string deviceName)
    {
        if (devices.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? byName = null;
        foreach (var item in devices.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idNode) || idNode.GetString() is not { } id)
            {
                continue;
            }

            if (string.Equals(id, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }

            var render = !item.TryGetProperty("dataFlow", out var flow) || flow.GetString() is not { } f || f.Equals("render", StringComparison.OrdinalIgnoreCase);
            if (render && byName is null && item.TryGetProperty("friendlyName", out var name)
                && string.Equals(name.GetString(), deviceName, StringComparison.OrdinalIgnoreCase))
            {
                byName = id;
            }
        }

        return byName;
    }

    private static (float Volume, bool Muted)? Level(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty("volume", out var volume) || volume.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        var muted = (node.TryGetProperty("muted", out var m) || node.TryGetProperty("isMuted", out m)) && m.ValueKind == JsonValueKind.True;
        return ((float)Math.Clamp(volume.GetDouble(), 0, 1), muted);
    }

    // ---- HTTP ----

    private async Task<bool> PutForModeAsync(string channel, string? mix, Func<bool, string> route, CancellationToken cancellation)
    {
        Problem = null;
        if (!Channels.Contains(channel) || mix is not (null or "monitoring" or "streaming"))
        {
            return false;
        }

        var web = await AddressAsync(cancellation);
        var mode = web is null ? null : await GetAsync(web, "mode/", cancellation);
        if (web is null || mode is null)
        {
            return false;
        }

        var streamer = mode.Value.ValueKind == JsonValueKind.String && mode.Value.GetString()!.Contains("stream", StringComparison.OrdinalIgnoreCase);
        var path = streamer ? $"volumeSettings/streamer/{mix ?? "monitoring"}/{route(true)}" : $"volumeSettings/classic/{route(false)}";
        return await PutAsync(web, path, cancellation);
    }

    /// <summary>Sonar's address, looked up through GG when unknown (or after Sonar stopped answering).</summary>
    private async Task<Uri?> AddressAsync(CancellationToken cancellation)
    {
        if (_web is not null)
        {
            return _web;
        }

        var props = _corePropsPaths.FirstOrDefault(File.Exists);
        if (props is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(props, cancellation));
            if (!document.RootElement.TryGetProperty("ggEncryptedAddress", out var address) || address.GetString() is not { Length: > 0 } gg)
            {
                return null;
            }

            var subApps = await SendAsync(HttpMethod.Get, new Uri($"https://{gg}/subApps"), cancellation);
            if (subApps is null
                || !subApps.Value.TryGetProperty("subApps", out var apps)
                || !apps.TryGetProperty("sonar", out var sonar)
                || !sonar.TryGetProperty("metadata", out var metadata)
                || !metadata.TryGetProperty("webServerAddress", out var web)
                || web.GetString() is not { Length: > 0 } webAddress
                || !Uri.TryCreate(webAddress.TrimEnd('/') + "/", UriKind.Absolute, out var uri)
                || !uri.IsLoopback)
            {
                return null;
            }

            _web = uri;
            return uri;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException)
        {
            _logger.LogDebug(e, "Sonar lookup failed");
            return null;
        }
    }

    private Task<JsonElement?> GetAsync(Uri web, string path, CancellationToken cancellation) =>
        SendAsync(HttpMethod.Get, new Uri(web, path), cancellation);

    private async Task<bool> PutAsync(Uri web, string path, CancellationToken cancellation) =>
        await SendAsync(HttpMethod.Put, new Uri(web, path), cancellation, allowEmpty: true) is not null;

    private async Task<JsonElement?> SendAsync(HttpMethod method, Uri uri, CancellationToken cancellation, bool allowEmpty = false)
    {
        if (!uri.IsLoopback)
        {
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.ConnectionClose = true;
            if (method == HttpMethod.Put)
            {
                request.Content = new ByteArrayContent([]);
            }

            using var response = await _http.SendAsync(request, cancellation);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            {
                Problem = "needs_update";
                _logger.LogWarning("Sonar: {Method} {Path} is gone ({Status}); a GG update may have changed it", method, uri.AbsolutePath, (int)response.StatusCode);
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellation);
            if (string.IsNullOrWhiteSpace(body))
            {
                return allowEmpty ? default(JsonElement) : null;
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // "/mode/" may answer with a bare word.
                using var document = JsonDocument.Parse(JsonSerializer.Serialize(body.Trim().Trim('"')));
                return document.RootElement.Clone();
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            if (cancellation.IsCancellationRequested)
            {
                throw;
            }

            // Sonar restarted (new port) or stopped: look it up again next time.
            if (uri.Scheme == Uri.UriSchemeHttp)
            {
                _web = null;
            }

            return null;
        }
    }
}
