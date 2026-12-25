using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;

namespace PocketPC.Core.Remote.Input;

/// <summary>What the PC's safety rules say about phone input right now (the <see cref="Safety.SafetyController"/>).</summary>
public interface ITouchpadGate
{
    /// <summary><c>safe_mode</c>, <c>phone_input_off</c> (switched off, or the emergency stop), <c>local_input</c>, or null.</summary>
    string? TouchpadBlocked();

    /// <summary>A touchpad connection is open: the PC watches its own mouse and keyboard until it's disposed.</summary>
    IDisposable BeginTouchpad();
}

/// <summary>What the phone should know about the PC's input setup (published in the <c>input</c> section).</summary>
public sealed record InputEnvironment
{
    /// <summary>PocketPC runs as administrator now.</summary>
    public bool Elevated { get; init; }

    /// <summary>"Run as administrator" is switched on (it takes effect at the next start).</summary>
    public bool AdminMode { get; init; }

    /// <summary>This PC can switch "Run as administrator" (Windows).</summary>
    public bool AdminModeSupported { get; init; }

    /// <summary>
    /// Why "Run as administrator" can't be switched on here (PocketPC.exe is in a folder normal programs can change),
    /// or null when it can.
    /// </summary>
    public string? AdminModeBlocked { get; init; }

    /// <summary>This PC offers the touchpad (<c>/v1/remote/input</c>).</summary>
    public bool TouchpadSupported { get; init; }

    /// <summary>The virtual gamepad driver Sunshine needs for the on-screen controller: <c>installed</c>, <c>missing</c> or <c>unknown</c>.</summary>
    public string GamepadDriver { get; init; } = "unknown";
}

/// <summary>
/// The touchpad's WebSocket at <c>/v1/remote/input</c>: the phone sends mouse and keyboard events, the PC sends back
/// whether they reach the PC. One <see cref="TouchpadSession"/> per connection.
/// </summary>
public sealed class TouchpadService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>No message (not even a ping) for this long: the phone is gone, close the connection.</summary>
    public static readonly TimeSpan DeadAfter = TimeSpan.FromSeconds(10);

    public const int MaxMessageBytes = 16 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RemoteCommandRouter _commands;
    private readonly IInputInjector _injector;
    private readonly ITouchpadGate? _gate;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly PendingReleases _releases;
    private readonly Dictionary<string, int> _openByDevice = new(StringComparer.Ordinal);
    private int _open;

    public TouchpadService(RemoteControl remote, IInputInjector injector, ITouchpadGate? gate, ILoggerFactory? loggerFactory = null, TimeProvider? time = null)
    {
        _commands = remote.Commands;
        _injector = injector;
        _gate = gate;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<TouchpadService>();
        _time = time ?? TimeProvider.System;
        _releases = new PendingReleases(injector, _time);
    }

    /// <summary>Raised (on any thread) when a phone opened or closed the touchpad.</summary>
    public event EventHandler? OpenChanged;

    /// <summary>
    /// Says which program is in front, for the phone's per-program shortcuts. Only while a touchpad is open, and only the
    /// program's name, like during a stream.
    /// </summary>
    public ForegroundAppWatcher? ForegroundApp { get; set; }

    /// <summary>Whether this phone has the touchpad open: it confirmed the passkey for full control of the PC.</summary>
    public bool IsOpenFor(string deviceId)
    {
        lock (_openByDevice)
        {
            return _openByDevice.ContainsKey(deviceId);
        }
    }

    public int OpenSessions => Volatile.Read(ref _open);

    public IInputInjector Injector => _injector;

    /// <param name="sessionValid">The phone's session token is still good (checked every second; the open touchpad keeps it
    /// alive). When it isn't (the app locked, the passkey was reset), the PC lets go of everything and closes.</param>
    public async Task RunAsync(HttpContext http, PairedDevice device, string? address, Func<bool>? sessionValid = null)
    {
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsJsonAsync(new { error = "websocket_required" });
            return;
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        using var watching = _gate?.BeginTouchpad();
        using var foreground = ForegroundApp?.BeginWatch();
        Interlocked.Increment(ref _open);
        CountOpen(device.Id, 1);
        var session = new TouchpadSession(
            _injector,
            () => _gate?.TouchpadBlocked(),
            (what, result) => _commands.LogEvent(device, address, what, result),
            _loggerFactory.CreateLogger<TouchpadSession>(),
            _time,
            _releases);
        ForegroundApp? sentApp = null;
        var sessionLock = new object();
        var sendLock = new SemaphoreSlim(1, 1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var lastMessage = _time.GetTimestamp();
        _commands.LogEvent(device, address, "input.touchpad", "opened");
        _logger.LogInformation("Touchpad opened by {Device}", device.LogLabel);
        var why = "phone closed it";

        async Task Send(IReadOnlyList<object> messages)
        {
            if (messages.Count == 0)
            {
                return;
            }

            await sendLock.WaitAsync(stop.Token);
            try
            {
                foreach (var message in messages)
                {
                    if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
                    {
                        return; // closing (the PC said goodbye): nothing more goes out
                    }

                    var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
                    await socket.SendAsync(bytes, WebSocketMessageType.Text, true, stop.Token);
                }
            }
            finally
            {
                sendLock.Release();
            }
        }

        T Locked<T>(Func<T> work)
        {
            lock (sessionLock)
            {
                return work();
            }
        }

        var poller = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(PollInterval, _time);
            var ticks = 0;
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                if (_time.GetElapsedTime(Volatile.Read(ref lastMessage)) >= DeadAfter)
                {
                    why = "phone went quiet";
                    await stop.CancelAsync();
                    return;
                }

                if (++ticks % 10 == 0 && sessionValid is not null && !sessionValid())
                {
                    why = "session_expired";
                    Locked(() => session.ReleaseAll("session ended (app locked or passkey reset)"));
                    await Send([new { t = "bye", reason = "session_expired" }]);
                    // Close politely so the "bye" arrives before the connection ends (cancelling the read would abort
                    // the connection, and an abort can overtake the "bye"). The phone answers the close and the read
                    // loop ends; one that doesn't answer is cut off shortly after.
                    await sendLock.WaitAsync(stop.Token);
                    try
                    {
                        using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "session_expired", closing.Token);
                    }
                    catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
                    {
                    }
                    finally
                    {
                        sendLock.Release();
                    }

                    stop.CancelAfter(TimeSpan.FromSeconds(2));
                    return;
                }

                await Send(Locked(session.Poll));
                if (ForegroundApp?.Current is { } app && app != sentApp)
                {
                    sentApp = app;
                    await Send([new { t = "app", app = app.App, name = app.Name }]);
                }
            }
        });

        try
        {
            await Send(Locked(session.Start));
            var buffer = new byte[4096];
            using var assembled = new MemoryStream();
            while (!stop.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer, stop.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                assembled.Write(buffer, 0, result.Count);
                if (assembled.Length > MaxMessageBytes)
                {
                    why = "message too large";
                    break;
                }

                if (!result.EndOfMessage)
                {
                    continue;
                }

                var text = Encoding.UTF8.GetString(assembled.GetBuffer(), 0, (int)assembled.Length);
                assembled.SetLength(0);
                Volatile.Write(ref lastMessage, _time.GetTimestamp());
                if (result.MessageType == WebSocketMessageType.Text)
                {
                    await Send(Locked(() => session.Handle(text)));
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (http.RequestAborted.IsCancellationRequested)
            {
                why = "connection lost";
            }
        }
        catch (WebSocketException)
        {
            if (why != "session_expired")
            {
                why = "connection lost";
            }
        }
        finally
        {
            await stop.CancelAsync();
            try
            {
                await poller;
            }
            catch (OperationCanceledException)
            {
            }

            // Whatever happened, nothing this phone pressed stays pressed.
            lock (sessionLock)
            {
                session.ReleaseAll("touchpad closed (" + why + ")");
            }

            Interlocked.Decrement(ref _open);
            CountOpen(device.Id, -1);
            _commands.LogEvent(device, address, "input.touchpad", "closed (" + why + "): " + session.Summary());
            _logger.LogInformation("Touchpad closed for {Device}: {Why}", device.LogLabel, why);
            if (socket.State == WebSocketState.Open)
            {
                try
                {
                    using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, why, closing.Token);
                }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException)
                {
                }
            }
        }
    }

    private void CountOpen(string deviceId, int change)
    {
        lock (_openByDevice)
        {
            var count = _openByDevice.GetValueOrDefault(deviceId) + change;
            if (count > 0)
            {
                _openByDevice[deviceId] = count;
            }
            else
            {
                _openByDevice.Remove(deviceId);
            }
        }

        try
        {
            OpenChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Touchpad open/close handler failed");
        }
    }
}
