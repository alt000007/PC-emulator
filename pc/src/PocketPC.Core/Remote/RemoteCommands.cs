using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;

namespace PocketPC.Core.Remote;

/// <summary>A Remote command as a handler sees it. <see cref="Args"/> is always a JSON object.</summary>
public sealed record RemoteCall(PairedDevice Device, string? Address, string Action, JsonElement Args, CancellationToken Cancellation)
{
    public bool Has(string name) =>
        Args.TryGetProperty(name, out var value) && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;

    public int GetInt(string name, int min, int max)
    {
        if (Args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number) && number >= min && number <= max)
        {
            return number;
        }

        throw new RemoteArgumentException(name);
    }

    public int? GetOptionalInt(string name, int min, int max) => Has(name) ? GetInt(name, min, max) : null;

    public bool GetBool(string name)
    {
        if (Args.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        throw new RemoteArgumentException(name);
    }

    public string GetString(string name, int maxLength = 200)
    {
        if (Args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text && text.Length <= maxLength)
        {
            return text;
        }

        throw new RemoteArgumentException(name);
    }

    public string? GetOptionalString(string name, int maxLength = 200) => Has(name) ? GetString(name, maxLength) : null;
}

/// <summary>What a command answers. Build with <see cref="Ok"/> or <see cref="Fail"/>.</summary>
public sealed class RemoteReply
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private RemoteReply(int status, string? error, string? detail, JsonElement? result)
    {
        Status = status;
        Error = error;
        Detail = detail;
        Result = result;
    }

    /// <summary>HTTP status sent to the phone.</summary>
    public int Status { get; }

    /// <summary>Stable error code (null on success), e.g. <c>no_ddc</c>, <c>invalid_args</c>.</summary>
    public string? Error { get; }

    /// <summary>Extra detail for the phone (which argument, which monitor…). Shown, never secret.</summary>
    public string? Detail { get; }

    public JsonElement? Result { get; }

    /// <summary>Added to the command log's result column after "ok" (e.g. what a preset skipped). Never sent.</summary>
    public string? LogNote { get; private init; }

    public bool IsOk => Error is null;

    /// <param name="result">Anything JSON-serialisable (camelCase), or null.</param>
    public static RemoteReply Ok(object? result = null) =>
        new(200, null, null, result is null ? null : result is JsonElement element ? element : JsonSerializer.SerializeToElement(result, WebJson));

    public static RemoteReply Fail(string error, int status = 400, string? detail = null) => new(status, error, detail, null);

    public RemoteReply WithLogNote(string? note) => new(Status, Error, Detail, Result) { LogNote = note };
}

public delegate Task<RemoteReply> RemoteHandler(RemoteCall call);

/// <summary>Thrown by the <see cref="RemoteCall"/> getters; answered as <c>400 invalid_args</c> naming the argument.</summary>
public sealed class RemoteArgumentException(string argument) : Exception($"Missing or invalid argument '{argument}'")
{
    public string Argument { get; } = argument;
}

/// <summary>
/// Runs Remote commands sent by phones. Feature modules (display, sound, power…) register their
/// actions here; the router validates the name, rate-limits each phone, runs the handler and writes
/// one line per command to the <see cref="CommandLog"/>, whatever the outcome.
/// </summary>
public sealed partial class RemoteCommandRouter
{
    /// <summary>Burst a phone may send at once (sliders send a few per second while dragged).</summary>
    public const int BurstLimit = 40;

    /// <summary>Sustained commands per second per phone.</summary>
    public const double RefillPerSecond = 20;

    private static readonly TimeSpan RateLimitLogQuiet = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions LocalJson = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, RemoteHandler> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<RemoteCall, string>> _logArgs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly CommandLog _log;
    private readonly RefusedRequestLog _refused;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    /// <param name="refused">Where <see cref="LogRefused"/> writes; by default <c>refused.log</c> next to <paramref name="log"/>.</param>
    public RemoteCommandRouter(CommandLog log, ILogger? logger = null, TimeProvider? time = null, RefusedRequestLog? refused = null)
    {
        _log = log;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _refused = refused ?? new RefusedRequestLog(
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(log.FilePath))!, RefusedRequestLog.FileName), _time);
    }

    public IReadOnlyCollection<string> Actions
    {
        get
        {
            lock (_lock)
            {
                return _handlers.Keys.Order(StringComparer.Ordinal).ToList();
            }
        }
    }

    /// <summary>Action names look like <c>display.setBrightness</c>: dotted lowerCamel words.</summary>
    public static bool IsValidActionName(string? action) => action is { Length: > 0 and <= 64 } && ActionName().IsMatch(action);

    /// <param name="logArgs">
    /// What the command log shows instead of the arguments, for commands that carry something private (clipboard text).
    /// </param>
    public void Register(string action, RemoteHandler handler, Func<RemoteCall, string>? logArgs = null)
    {
        if (!IsValidActionName(action))
        {
            throw new ArgumentException($"Invalid action name '{action}'", nameof(action));
        }

        lock (_lock)
        {
            if (!_handlers.TryAdd(action, handler))
            {
                throw new InvalidOperationException($"Action '{action}' is already registered");
            }

            if (logArgs is not null)
            {
                _logArgs[action] = logArgs;
            }
        }
    }

    public async Task<RemoteReply> ExecuteAsync(PairedDevice device, string? address, string? action, JsonElement? args, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        var argsText = DescribeArgs(device, address, action, args, ct);
        var logAction = IsValidActionName(action) ? action! : $"(invalid action name: {action ?? "none"})";

        RemoteReply reply;
        if (!TryTakeToken(device.Id, out var logThisRefusal))
        {
            reply = RemoteReply.Fail("rate_limited", StatusCodes.Status429TooManyRequests);
            if (!logThisRefusal)
            {
                return reply;
            }

            logAction += " (more refusals in the next 10 s are not logged)";
        }
        else if (!IsValidActionName(action))
        {
            reply = RemoteReply.Fail("invalid_action");
        }
        else if (args is { } given && given.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined))
        {
            reply = RemoteReply.Fail("invalid_args", detail: "args must be an object");
        }
        else if (!TryGetHandler(action!, out var handler))
        {
            reply = RemoteReply.Fail("unknown_action", StatusCodes.Status404NotFound);
        }
        else
        {
            var callArgs = args is { ValueKind: JsonValueKind.Object } obj ? obj : EmptyObject();
            try
            {
                reply = await handler(new RemoteCall(device, address, action!, callArgs, ct));
            }
            catch (RemoteArgumentException e)
            {
                reply = RemoteReply.Fail("invalid_args", detail: e.Argument);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Write(device.LogLabel, address, logAction, argsText, "cancelled (phone disconnected)", started);
                throw;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Remote command {Action} from {Device} failed", action, device.LogLabel);
                reply = RemoteReply.Fail("internal_error", StatusCodes.Status500InternalServerError);
            }
        }

        Write(device.LogLabel, address, logAction, argsText, reply.Error ?? (reply.LogNote is { } note ? "ok: " + note : "ok"), started);
        return reply;
    }

    /// <summary>
    /// Runs a registered command on the PC's own behalf (a preset or a schedule), as <paramref name="actingAs"/>: the
    /// name handlers show ("started by"). No rate limit and no log line of its own: the caller logs the whole.
    /// </summary>
    public async Task<RemoteReply> RunLocalAsync(PairedDevice actingAs, string action, object args, CancellationToken ct = default)
    {
        if (!TryGetHandler(action, out var handler))
        {
            return RemoteReply.Fail("unknown_action", StatusCodes.Status404NotFound);
        }

        try
        {
            return await handler(new RemoteCall(actingAs, null, action, JsonSerializer.SerializeToElement(args, LocalJson), ct));
        }
        catch (RemoteArgumentException e)
        {
            return RemoteReply.Fail("invalid_args", detail: e.Argument);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogError(e, "{Action} for {Who} failed", action, actingAs.Name);
            return RemoteReply.Fail("internal_error", StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Logs a request that never reached a handler (unpaired phone, no session, Remote switched off for the phone) to
    /// <c>refused.log</c>, not the command log: limited per address, so a flood can't push real commands out.
    /// </summary>
    public void LogRefused(string device, string? address, string what, string reason) =>
        _refused.Write(device, address, what, reason);

    /// <summary>Logs something that isn't a command but belongs in the audit trail (live view opened/closed).</summary>
    public void LogEvent(PairedDevice device, string? address, string what, string result) =>
        _log.Write(new CommandLogEntry(_time.GetLocalNow(), device.LogLabel, address, what, null, result));

    /// <summary>Logs an action taken on the PC itself (tray menu, hotkey, automatic), e.g. source "tray".</summary>
    public void LogLocal(string source, string what, string result) =>
        _log.Write(new CommandLogEntry(_time.GetLocalNow(), $"PC ({source})", null, what, null, result));

    /// <summary>The arguments for the log; a private command's own short description instead (never its arguments, even if they are wrong).</summary>
    private string? DescribeArgs(PairedDevice device, string? address, string? action, JsonElement? args, CancellationToken ct)
    {
        Func<RemoteCall, string>? describe;
        lock (_lock)
        {
            _logArgs.TryGetValue(action ?? "", out describe);
        }

        if (describe is null)
        {
            return args is { ValueKind: not JsonValueKind.Undefined } a ? a.GetRawText() : null;
        }

        try
        {
            return describe(new RemoteCall(device, address, action!, args is { ValueKind: JsonValueKind.Object } o ? o : EmptyObject(), ct));
        }
        catch (Exception)
        {
            return "(not shown)";
        }
    }

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private void Write(string device, string? address, string action, string? args, string result, long started) =>
        _log.Write(new CommandLogEntry(_time.GetLocalNow(), device, address, action, args, result, _time.GetElapsedTime(started)));

    private bool TryGetHandler(string action, out RemoteHandler handler)
    {
        lock (_lock)
        {
            return _handlers.TryGetValue(action, out handler!);
        }
    }

    /// <summary>Token bucket per phone. <paramref name="logRefusal"/> is false while refusals are being coalesced.</summary>
    private bool TryTakeToken(string deviceId, out bool logRefusal)
    {
        var now = _time.GetTimestamp();
        lock (_lock)
        {
            if (!_buckets.TryGetValue(deviceId, out var bucket))
            {
                bucket = new Bucket { Tokens = BurstLimit, LastRefill = now };
                _buckets[deviceId] = bucket;
            }

            var elapsed = _time.GetElapsedTime(bucket.LastRefill, now).TotalSeconds;
            bucket.Tokens = Math.Min(BurstLimit, bucket.Tokens + (elapsed * RefillPerSecond));
            bucket.LastRefill = now;

            if (bucket.Tokens >= 1)
            {
                bucket.Tokens -= 1;
                logRefusal = false;
                return true;
            }

            logRefusal = bucket.LastRefusalLogged is not { } last || _time.GetElapsedTime(last, now) >= RateLimitLogQuiet;
            if (logRefusal)
            {
                bucket.LastRefusalLogged = now;
            }

            return false;
        }
    }

    [GeneratedRegex("^[a-z][a-zA-Z0-9]*(\\.[a-z][a-zA-Z0-9]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ActionName();

    private sealed class Bucket
    {
        public double Tokens { get; set; }

        public long LastRefill { get; set; }

        public long? LastRefusalLogged { get; set; }
    }
}
