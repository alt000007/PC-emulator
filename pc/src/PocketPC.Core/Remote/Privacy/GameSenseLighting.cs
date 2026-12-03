using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// SteelSeries lighting off, through GameSense: the official local API of SteelSeries GG (and SteelSeries Engine 3)
/// that games use to light up keyboards, mice and headsets.
/// <list type="bullet">
/// <item>Where: GG writes its address to <c>%ProgramData%\SteelSeries\SteelSeries Engine 3\coreProps.json</c>
/// (<c>address</c>, plain HTTP on loopback). Only loopback addresses are used.</item>
/// <item>Switching off: PocketPC registers itself as a GameSense "game" with black handlers for every kind of
/// SteelSeries device, and sends their events. GG shows that while it keeps hearing from PocketPC (within 15 s).</item>
/// <item>Handing back: PocketPC stops and removes its "game", so GG shows your own lighting again and nothing of
/// PocketPC's stays in GG.</item>
/// </list>
/// </summary>
public sealed class GameSenseLighting : ILightingApp, IDisposable
{
    /// <summary>PocketPC's name in GameSense (capitals, digits, '-' and '_' only).</summary>
    public const string Game = "POCKETPC_PRIVACY";

    /// <summary>Silence after which GG gives the lighting back by itself (its own default).</summary>
    public const int DeinitializeMs = 15_000;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Each event covers one kind of device, so one GG doesn't know (an older GG, say) doesn't stop the rest from
    /// being bound.
    /// </summary>
    private static readonly (string Event, JsonArray Handlers)[] Events =
    [
        ("KEYBOARD", [Black("rgb-per-key-zones", "all")]), // per-key keyboards: every key and LED
        ("MOUSE", [Black("mouse", "wheel"), Black("mouse", "logo"), Black("mouse", "base")]),
        ("HEADSET", [Black("headset", "earcups")]),
        // Everything with numbered zones (zoned keyboards, mice with more zones, mouse pads, speakers…): "rgb-zoned-device"
        // means "this zone on every device that has it".
        ("ZONES", new JsonArray([.. ZoneNames().Select(zone => (JsonNode)Black("rgb-zoned-device", zone))])),
    ];

    private readonly IReadOnlyList<string> _corePropsPaths;
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly HashSet<string> _bindFailuresLogged = new(StringComparer.Ordinal);

    /// <summary>The address PocketPC's game is registered at (GG moves to a new port each time it starts).</summary>
    private string? _registeredAt;
    private List<string> _boundEvents = [];

    public GameSenseLighting(IReadOnlyList<string>? corePropsPaths = null, ILogger? logger = null, HttpMessageHandler? handler = null)
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        _corePropsPaths = corePropsPaths ??
        [
            Path.Combine(programData, "SteelSeries", "SteelSeries Engine 3", "coreProps.json"),
            Path.Combine(programData, "SteelSeries", "GG", "coreProps.json"),
        ];
        _logger = logger ?? NullLogger.Instance;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false, ConnectTimeout = Timeout }) { Timeout = Timeout };
    }

    public string Name => "SteelSeries GG";

    /// <summary>GG (or Engine 3) is installed: its folder with coreProps.json exists.</summary>
    public bool Installed => _corePropsPaths.Any(p => Directory.Exists(Path.GetDirectoryName(p)));

    public async Task<bool> TurnOffAsync(CancellationToken cancellation)
    {
        var address = ReadAddress();
        if (address is null)
        {
            return false; // GG isn't running
        }

        List<string> events;
        lock (_lock)
        {
            events = _registeredAt == address ? _boundEvents : [];
        }

        if (events.Count == 0)
        {
            events = await RegisterAsync(address, cancellation);
            if (events.Count == 0)
            {
                return false;
            }
        }

        // value_optional: GG runs the handlers on every event, so lighting changed by something else is put back.
        var sent = 0;
        foreach (var name in events)
        {
            if (await PostAsync(address, "game_event", new { game = Game, @event = name, data = new { value = 1 } }, cancellation))
            {
                sent++;
            }
        }

        if (sent == 0)
        {
            lock (_lock)
            {
                _registeredAt = null; // GG restarted (and forgot us) or moved: register again next time
            }
        }

        return sent > 0;
    }

    public async Task ReleaseAsync(CancellationToken cancellation)
    {
        string? address;
        lock (_lock)
        {
            address = _registeredAt;
            _registeredAt = null;
            _boundEvents = [];
        }

        address ??= ReadAddress();
        if (address is null)
        {
            return; // GG isn't running: it has already given the lighting back
        }

        // Stopping hands the lighting back; removing leaves nothing of PocketPC's in GG. Either one does the job.
        await PostAsync(address, "stop_game", new { game = Game }, cancellation);
        await PostAsync(address, "remove_game", new { game = Game }, cancellation);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The handler that makes one zone of one kind of device black, whatever the event's value.</summary>
    private static JsonObject Black(string deviceType, string zone) => new()
    {
        ["device-type"] = deviceType,
        ["zone"] = zone,
        ["mode"] = "color",
        ["color"] = new JsonObject { ["red"] = 0, ["green"] = 0, ["blue"] = 0 },
    };

    /// <summary>GameSense's zone names "one" … "twenty-four".</summary>
    private static IEnumerable<string> ZoneNames()
    {
        string[] ones = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
            "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"];
        foreach (var zone in ones)
        {
            yield return zone;
        }

        for (var i = 1; i <= 4; i++)
        {
            yield return "twenty-" + ones[i - 1];
        }
    }

    /// <summary>Registers PocketPC's game and binds its events. Returns the events GG accepted.</summary>
    private async Task<List<string>> RegisterAsync(string address, CancellationToken cancellation)
    {
        var metadata = new
        {
            game = Game,
            game_display_name = "PocketPC privacy mode",
            developer = "PocketPC",
            deinitialize_timer_length_ms = DeinitializeMs,
        };
        if (!await PostAsync(address, "game_metadata", metadata, cancellation))
        {
            return [];
        }

        var bound = new List<string>();
        foreach (var (name, handlers) in Events)
        {
            var body = new JsonObject
            {
                ["game"] = Game,
                ["event"] = name,
                ["min_value"] = 0,
                ["max_value"] = 100,
                ["icon_id"] = 0,
                ["value_optional"] = true,
                ["handlers"] = handlers.DeepClone(),
            };
            if (await PostAsync(address, "bind_game_event", body, cancellation, logFailure: name))
            {
                bound.Add(name);
            }
        }

        lock (_lock)
        {
            _registeredAt = bound.Count > 0 ? address : null;
            _boundEvents = bound;
        }

        if (bound.Count > 0)
        {
            _logger.LogInformation("SteelSeries GG: PocketPC registered for lighting off ({Events})", string.Join(", ", bound));
        }

        return bound;
    }

    /// <summary>GameSense's address ("127.0.0.1:51248") from coreProps.json, or null when GG isn't running.</summary>
    private string? ReadAddress()
    {
        foreach (var path in _corePropsPaths)
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("address", out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } address
                    && Uri.TryCreate("http://" + address + "/", UriKind.Absolute, out var uri)
                    && uri.IsLoopback)
                {
                    return uri.Authority;
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(e, "Reading {Path} failed", path);
            }
        }

        return null;
    }

    private async Task<bool> PostAsync(string address, string route, object body, CancellationToken cancellation, string? logFailure = null)
    {
        try
        {
            using var content = body is JsonNode node
                ? new StringContent(node.ToJsonString(), System.Text.Encoding.UTF8, "application/json")
                : (HttpContent)JsonContent.Create(body, body.GetType());
            using var response = await _http.PostAsync(new Uri($"http://{address}/{route}"), content, cancellation);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            if (logFailure is not null && response.StatusCode == HttpStatusCode.BadRequest)
            {
                bool first;
                lock (_lock)
                {
                    first = _bindFailuresLogged.Add(logFailure);
                }

                if (first)
                {
                    _logger.LogInformation("SteelSeries GG refused the {Event} lighting: {Answer}", logFailure,
                        await response.Content.ReadAsStringAsync(cancellation));
                }
            }

            return false;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            if (cancellation.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogDebug(e, "GameSense {Route} failed", route);
            return false;
        }
    }
}
