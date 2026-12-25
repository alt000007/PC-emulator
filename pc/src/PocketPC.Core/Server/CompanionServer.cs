using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;
using PocketPC.Core.Pairing;
using PocketPC.Core.Remote;
using PocketPC.Core.Security;
using PocketPC.Core.Sunshine;

namespace PocketPC.Core.Server;

public sealed class CompanionServerOptions
{
    public required X509Certificate2 Certificate { get; init; }

    public required string PcId { get; init; }

    public required Func<string> PcName { get; init; }

    /// <summary>0 picks a free port (tests).</summary>
    public int Port { get; init; } = CompanionSettings.DefaultPort;

    /// <summary>Snapshot of what the phone should know about Sunshine.</summary>
    public required Func<SunshineInfo> Sunshine { get; init; }

    /// <summary>How long a live Remote connection may stay silent before a keep-alive line is sent.</summary>
    public TimeSpan LiveHeartbeat { get; init; } = LiveStream.DefaultHeartbeat;

    /// <summary>"Ask for the passkey again for risky actions" (safety.json); on when not given.</summary>
    public Func<bool>? RiskyNeedsPasskey { get; init; }

    /// <summary>Connections per address, the pool unknown devices share, how long unpaired connections stay open.</summary>
    public ConnectionLimits Connections { get; init; } = new();

    /// <summary>How long a TLS handshake may take before the connection is dropped.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// The phone-facing HTTPS API. Every connection must present a TLS client certificate;
/// only <c>/v1/hello</c> and <c>/v1/pair</c> accept certificates we don't know yet.
/// The Remote tab, the touchpad and Sunshine pairing also need a session token from a passkey unlock
/// (<c>/v1/auth/*</c>, <see cref="SessionAuthority"/>): pairing + passkey + session, on the home network and remotely.
/// </summary>
public sealed class CompanionServer : IAsyncDisposable
{
    public const int ApiVersion = 1;

    private const string DeviceItemKey = "pocketpc.device";
    private const string LeaseItemKey = "pocketpc.connection";

    private readonly CompanionServerOptions _options;
    private readonly DeviceStore _devices;
    private readonly PairingWindow _pairing;
    private readonly SunshinePairing _sunshinePairing;
    private readonly DeviceRevoker _revoker;
    private readonly RemoteControl _remote;
    private readonly SessionAuthority _sessions;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly string _serverFingerprint;
    private readonly ConnectionLimiter _connections;
    private WebApplication? _app;

    public CompanionServer(
        CompanionServerOptions options,
        DeviceStore devices,
        PairingWindow pairing,
        SunshinePairing sunshinePairing,
        DeviceRevoker revoker,
        RemoteControl remote,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? time = null,
        SessionAuthority? sessions = null)
    {
        _options = options;
        _devices = devices;
        _pairing = pairing;
        _sunshinePairing = sunshinePairing;
        _revoker = revoker;
        _remote = remote;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _log = _loggerFactory.CreateLogger<CompanionServer>();
        _time = time ?? TimeProvider.System;
        _sessions = sessions ?? new SessionAuthority(devices, _loggerFactory.CreateLogger<SessionAuthority>(), _time);
        _serverFingerprint = Fingerprint.Of(options.Certificate);
        _connections = new ConnectionLimiter(options.Connections);
    }

    /// <summary>Open connections and the limits on them.</summary>
    public ConnectionLimiter Connections => _connections;

    public string ServerFingerprint => _serverFingerprint;

    /// <summary>Passkeys and session tokens (the tray resets a phone's passkey here).</summary>
    public SessionAuthority Sessions => _sessions;

    /// <summary>The port actually bound (useful when <see cref="CompanionServerOptions.Port"/> is 0).</summary>
    public int BoundPort { get; private set; }

    public event EventHandler<PairedDevice>? DevicePaired;

    public async Task StartAsync(CancellationToken ct = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_loggerFactory);

        // This server is embedded in an app (tray app, test host); it must not grab Ctrl+C/SIGTERM.
        builder.Services.AddSingleton<IHostLifetime, EmbeddedHostLifetime>();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 64 * 1024;
            kestrel.Limits.MaxConcurrentConnections = _connections.Limits.Total;
            kestrel.ListenAnyIP(_options.Port, listen =>
            {
                // Runs on the raw TCP connection, before TLS: public addresses never get a handshake, and no address
                // (and no group of unknown devices) can hold more connections than ConnectionLimits allows.
                listen.Use(next => async connection =>
                {
                    var remote = (connection.RemoteEndPoint as IPEndPoint)?.Address;
                    if (!NetworkPolicy.IsAllowed(remote))
                    {
                        _log.LogWarning("Dropped connection from non-private address {Address}", remote);
                        connection.Abort();
                        return;
                    }

                    var address = NetworkPolicy.ToComparableString(remote!);
                    using var lease = _connections.TryAcquire(address, out var refusal);
                    if (lease is null)
                    {
                        _remote.Commands.LogRefused("connection", address, "new connection", refusal!);
                        connection.Abort();
                        return;
                    }

                    connection.Items[LeaseItemKey] = lease;
                    await next(connection);
                });

                listen.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificate = _options.Certificate,
                    SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                    HandshakeTimeout = _options.HandshakeTimeout,

                    // Phones use self-signed certificates; we authorise them by fingerprint per request.
                    ClientCertificateValidation = (_, _, _) => true,
                });

                // After the handshake: a paired phone's connection leaves the shared pool; any other connection is
                // closed after ConnectionLimits.UnpairedLifetime unless it has paired by then.
                listen.Use(next => connection =>
                {
                    var lease = connection.Items.TryGetValue(LeaseItemKey, out var item) ? item as ConnectionLimiter.Lease : null;
                    var certificate = connection.Features.Get<ITlsConnectionFeature>()?.ClientCertificate;
                    var fingerprint = certificate is null ? null : Fingerprint.Of(certificate);
                    if (fingerprint is not null && _devices.FindByFingerprint(fingerprint) is not null)
                    {
                        lease?.MarkPaired();
                    }
                    else
                    {
                        _ = CloseIfStillUnpairedAsync(connection, fingerprint, lease);
                    }

                    return next(connection);
                });
            });
        });

        // Phones that were seen before this start keep their reserved places from their last address.
        foreach (var known in _devices.All)
        {
            _connections.RememberPairedAddress(known.LastAddress, known.LastSeenAt);
        }

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        MapEndpoints(app);
        await app.StartAsync(ct);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
            .Addresses.First();
        BoundPort = new Uri(address.Replace("[::]", "localhost").Replace("0.0.0.0", "localhost")).Port;
        _app = app;
        _log.LogInformation("Companion API listening on port {Port}", BoundPort);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            // Live Remote connections never end on their own; close them so shutdown doesn't wait for them.
            _remote.State.CloseAll("shutting_down");
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
    }

    private void MapEndpoints(WebApplication app)
    {
        app.MapGet("/v1/hello", () =>
            Results.Ok(new HelloResponse(ApiVersion, _options.PcId, _options.PcName(), _pairing.Current is not null)));

        app.MapPost("/v1/pair", (PairRequest request, HttpContext http) => Pair(request, http));

        var device = app.MapGroup("/v1").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var paired = Authenticate(http);
            if (paired is null)
            {
                if (http.Request.Path.StartsWithSegments("/v1/remote"))
                {
                    _remote.Commands.LogRefused("unpaired phone", RemoteAddress(http), DescribeRequest(http), "not_paired");
                }

                return Results.Json(new ErrorResponse("not_paired"), statusCode: StatusCodes.Status403Forbidden);
            }

            http.Items[DeviceItemKey] = paired;
            return await next(context);
        });

        device.MapGet("/status", (HttpContext http) =>
        {
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            return Results.Ok(new StatusResponse(_options.PcId, _options.PcName(), d.Id, d.Name, _options.Sunshine()));
        });

        device.MapPost("/sunshine/pair", async (SunshinePairRequest request, HttpContext http) =>
        {
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            if (RequireSession(http, d) is { } refused)
            {
                return refused;
            }

            var address = RemoteAddress(http);
            if (address is null)
            {
                return Results.Json(new SunshinePairResponse(false, "no_address"), statusCode: StatusCodes.Status400BadRequest);
            }

            var result = await _sunshinePairing.PairAsync(d, address, request.Pin ?? "", http.RequestAborted);
            return Results.Json(
                new SunshinePairResponse(result.Paired, result.Error),
                statusCode: result.Paired ? StatusCodes.Status200OK : StatusCodes.Status502BadGateway);
        });

        // "Forget this PC" on the phone also removes the phone from the PC.
        device.MapPost("/unpair", async (HttpContext http) =>
        {
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            await _revoker.RevokeAsync(d.Id, http.RequestAborted);
            return Results.NoContent();
        });

        MapAuthEndpoints(device);
        MapRemoteEndpoints(device);
    }

    /// <summary>The passkey lock (docs/REMOTE-API.md, "Passkey and sessions").</summary>
    private void MapAuthEndpoints(RouteGroupBuilder device)
    {
        var auth = device.MapGroup("/auth");

        auth.MapGet("/status", (HttpContext http) =>
        {
            var d = Device(http);
            var check = _sessions.Check(d, SessionToken(http));
            return Results.Ok(new AuthStatusResponse(
                _devices.FindById(d.Id)?.PasskeyPublicKey is not null,
                check == SessionCheck.Ok,
                _options.RiskyNeedsPasskey?.Invoke() ?? true,
                (int)SessionAuthority.IdleTimeout.TotalSeconds));
        });

        auth.MapPost("/challenge", (HttpContext http) =>
            Results.Ok(new ChallengeResponse(_sessions.NewChallenge(Device(http)), (int)SessionAuthority.ChallengeLifetime.TotalSeconds)));

        auth.MapPost("/register", (PasskeyRequest request, HttpContext http) =>
        {
            var d = Device(http);
            var (grant, error) = _sessions.Register(d, request.PublicKey, request.Challenge, request.Signature);
            _remote.Commands.LogEvent(d, RemoteAddress(http), "auth.register", error is null ? "passkey registered" : "refused: " + error);
            return grant is not null
                ? Results.Ok(Session(grant))
                : Results.Json(new ErrorResponse(error!), statusCode: error == "passkey_already_registered" ? StatusCodes.Status409Conflict : StatusCodes.Status401Unauthorized);
        });

        auth.MapPost("/unlock", (PasskeyRequest request, HttpContext http) =>
        {
            var d = Device(http);
            var (grant, error) = _sessions.Unlock(d, request.Challenge, request.Signature);
            _remote.Commands.LogEvent(d, RemoteAddress(http), "auth.unlock", error is null ? "unlocked" : "refused: " + error);
            return grant is not null
                ? Results.Ok(Session(grant))
                : Results.Json(new ErrorResponse(error!), statusCode: error == "passkey_not_registered" ? StatusCodes.Status409Conflict : StatusCodes.Status401Unauthorized);
        });

        // The app locked (background too long, or the person locked it): the PC forgets its sessions and ends its connections.
        auth.MapPost("/lock", (HttpContext http) =>
        {
            var d = Device(http);
            var ended = _sessions.Lock(d.Id);
            _remote.State.CloseDevice(d.Id, "locked");
            _remote.Commands.LogEvent(d, RemoteAddress(http), "auth.lock", ended == 1 ? "1 session ended" : $"{ended} sessions ended");
            return Results.NoContent();
        });
    }

    private static SessionResponse Session(SessionGrant grant) =>
        new(grant.Token, grant.ExpiresAt, (int)grant.IdleTimeout.TotalSeconds);

    private static PairedDevice Device(HttpContext http) => (PairedDevice)http.Items[DeviceItemKey]!;

    private static string? SessionToken(HttpContext http) =>
        http.Request.Headers[SessionAuthority.HeaderName] is { Count: > 0 } values ? values[0] : null;

    /// <summary>Null when the request carries a good session token; otherwise the 401 to answer (and it's logged).</summary>
    private IResult? RequireSession(HttpContext http, PairedDevice device)
    {
        var error = _sessions.Check(device, SessionToken(http)) switch
        {
            SessionCheck.Ok => null,
            SessionCheck.NotRegistered => "passkey_not_registered",
            SessionCheck.Missing => "session_required",
            _ => "session_expired",
        };

        if (error is null)
        {
            return null;
        }

        _remote.Commands.LogRefused(device.LogLabel, RemoteAddress(http), DescribeRequest(http), error);
        return Results.Json(new ErrorResponse(error), statusCode: StatusCodes.Status401Unauthorized);
    }

    /// <summary>Null when the action isn't risky, the setting is off, or the phone unlocked recently; otherwise the 403.</summary>
    private IResult? RequireFreshUnlock(HttpContext http, PairedDevice device, string? risk)
    {
        if (risk is null || !(_options.RiskyNeedsPasskey?.Invoke() ?? true) || _sessions.IsFresh(device, SessionToken(http)))
        {
            return null;
        }

        _remote.Commands.LogRefused(device.LogLabel, RemoteAddress(http), DescribeRequest(http) + " (" + risk + ")", "fresh_unlock_required");
        return Results.Json(new RemoteErrorResponse("fresh_unlock_required", risk), statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>The Remote tab (docs/REMOTE-API.md). Needs a paired phone whose "Allow Remote control" is on.</summary>
    private void MapRemoteEndpoints(RouteGroupBuilder device)
    {
        var remote = device.MapGroup("/remote").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            if (!d.RemoteAllowed)
            {
                _remote.Commands.LogRefused(d.LogLabel, RemoteAddress(http), DescribeRequest(http), "remote_not_allowed");
                return Results.Json(new ErrorResponse("remote_not_allowed"), statusCode: StatusCodes.Status403Forbidden);
            }

            return RequireSession(http, d) ?? await next(context);
        });

        remote.MapGet("/state", () =>
            Results.Ok(new RemoteStateResponse(RemoteStateHub.ApiVersion, _remote.State.Snapshot())));

        remote.MapPost("/command", async (RemoteCommandRequest request, HttpContext http) =>
        {
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            var covered = RiskyActions.CoveredByTouchpad(request.Action) && _remote.Touchpad?.IsOpenFor(d.Id) == true;
            if (!covered && RequireFreshUnlock(http, d, RiskyActions.Describe(request.Action, request.Args)) is { } refused)
            {
                return refused;
            }

            var reply = await _remote.Commands.ExecuteAsync(d, RemoteAddress(http), request.Action, request.Args, http.RequestAborted);
            return reply.IsOk
                ? Results.Ok(new RemoteCommandResponse(true, reply.Result))
                : Results.Json(new RemoteErrorResponse(reply.Error!, reply.Detail), statusCode: reply.Status);
        });

        remote.MapGet("/live", async (HttpContext http) =>
        {
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            var token = SessionToken(http);
            await LiveStream.RunAsync(http, _remote, d, RemoteAddress(http), _options.LiveHeartbeat,
                () => _sessions.Check(d, token) == SessionCheck.Ok);
            return Results.Empty;
        });

        // The touchpad: a WebSocket of mouse and keyboard events (docs/REMOTE-API.md, "Touchpad").
        remote.MapGet("/input", async (HttpContext http) =>
        {
            var d = (PairedDevice)http.Items[DeviceItemKey]!;
            if (_remote.Touchpad is not { } touchpad)
            {
                return Results.Json(new ErrorResponse("not_supported"), statusCode: StatusCodes.Status501NotImplemented);
            }

            if (RequireFreshUnlock(http, d, RiskyActions.Touchpad) is { } refused)
            {
                return refused;
            }

            var token = SessionToken(http);
            await touchpad.RunAsync(http, d, RemoteAddress(http), () => _sessions.Check(d, token) == SessionCheck.Ok);
            return Results.Empty;
        });
    }

    private IResult Pair(PairRequest request, HttpContext http)
    {
        var clientCertificate = http.Connection.ClientCertificate;
        if (clientCertificate is null)
        {
            return Results.Json(new ErrorResponse("client_certificate_required"), statusCode: StatusCodes.Status400BadRequest);
        }

        var name = CleanName(request.DeviceName);
        if (name is null)
        {
            return Results.Json(new ErrorResponse("invalid_device_name"), statusCode: StatusCodes.Status400BadRequest);
        }

        var clientFingerprint = Fingerprint.Of(clientCertificate);
        var outcome = _pairing.TryAccept(clientFingerprint, _serverFingerprint, request.Proof, out var serverProof);
        _log.LogInformation("Pairing attempt from {Address} ({Name}): {Outcome}", RemoteAddress(http), name, outcome);

        switch (outcome)
        {
            case PairingAttemptResult.Accepted:
                var device = new PairedDevice
                {
                    Id = DeviceStore.NewDeviceId(),
                    Name = name,
                    Model = CleanName(request.DeviceModel),
                    CertificateFingerprint = clientFingerprint,
                    PairedAt = _time.GetUtcNow(),
                    LastSeenAt = _time.GetUtcNow(),
                    LastAddress = RemoteAddress(http),
                };
                _devices.Add(device);
                DevicePaired?.Invoke(this, device);
                return Results.Ok(new PairResponse(device.Id, _options.PcId, _options.PcName(), serverProof!, _options.Sunshine()));
            case PairingAttemptResult.WrongCode:
                return Results.Json(new ErrorResponse("wrong_code"), statusCode: StatusCodes.Status401Unauthorized);
            case PairingAttemptResult.LockedOut:
                return Results.Json(new ErrorResponse("too_many_attempts"), statusCode: StatusCodes.Status429TooManyRequests);
            case PairingAttemptResult.Expired:
                return Results.Json(new ErrorResponse("pairing_expired"), statusCode: StatusCodes.Status410Gone);
            default:
                return Results.Json(new ErrorResponse("pairing_closed"), statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>Closes an unpaired connection after its lifetime, unless its certificate was paired meanwhile.</summary>
    private async Task CloseIfStillUnpairedAsync(ConnectionContext connection, string? fingerprint, ConnectionLimiter.Lease? lease)
    {
        try
        {
            await Task.Delay(_connections.Limits.UnpairedLifetime, connection.ConnectionClosed);
        }
        catch (OperationCanceledException)
        {
            return; // closed already
        }

        if (fingerprint is not null && _devices.FindByFingerprint(fingerprint) is not null)
        {
            lease?.MarkPaired();
            return;
        }

        connection.Abort(new ConnectionAbortedException("unpaired connection lifetime over"));
    }

    private PairedDevice? Authenticate(HttpContext http)
    {
        var certificate = http.Connection.ClientCertificate;
        if (certificate is null)
        {
            return null;
        }

        var device = _devices.FindByFingerprint(Fingerprint.Of(certificate));
        if (device is not null)
        {
            var address = RemoteAddress(http);
            _devices.Touch(device.Id, address, _time.GetUtcNow());
            _connections.RememberPairedAddress(address);
            (http.Features.Get<IConnectionItemsFeature>()?.Items.TryGetValue(LeaseItemKey, out var lease) == true
                ? lease as ConnectionLimiter.Lease : null)?.MarkPaired();
        }

        return device;
    }

    private static string? RemoteAddress(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } ip ? NetworkPolicy.ToComparableString(ip) : null;

    /// <summary>"GET /v1/remote/live" for the command log (which strips control characters and caps the length).</summary>
    private static string DescribeRequest(HttpContext http) => $"{http.Request.Method} {http.Request.Path}";

    private static string? CleanName(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        var cleaned = new string(raw.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }
}

/// <summary>Host lifetime that leaves process signals to the embedding application.</summary>
internal sealed class EmbeddedHostLifetime : IHostLifetime
{
    public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
