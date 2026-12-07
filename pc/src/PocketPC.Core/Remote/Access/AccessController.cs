using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Net;

namespace PocketPC.Core.Remote.Access;

/// <summary>
/// Away from home: publishes the <c>access</c> section, which tells the phone whether Tailscale on the PC is
/// connected, the PC's Tailscale address (so the phone learns it without pairing again), its key expiry, and every
/// address phones can use. Handles <c>access.check</c>.
/// <list type="bullet">
/// <item>Tailscale is asked when PocketPC starts, when a phone opens the Remote tab, on <c>access.check</c>, and when
/// the PC's network addresses change while a phone watches. Nothing is polled.</item>
/// <item>Nothing here opens anything to the internet: the companion still only answers home-network and Tailscale
/// addresses.</item>
/// <item>It also checks that nothing at home is open to the internet for this PC (<c>exposure</c>): the router is asked
/// over UPnP, on the home network only, which ports it forwards to this PC, and Sunshine's own UPnP setting is read.
/// The phone can then try the PC's ports from outside (on mobile data) at the router's internet address.</item>
/// </list>
/// </summary>
public sealed class AccessController : IDisposable
{
    public const string Section = "access";

    /// <summary>Network changes come in bursts (an adapter going up changes several addresses): wait for them to settle.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(3);

    /// <summary>The router check gives up after this long (a router that answers slowly is reported as not answering).</summary>
    public static readonly TimeSpan RouterTimeout = TimeSpan.FromSeconds(10);

    private readonly ITailscaleProbe _probe;
    private readonly IRouterProbe? _router;
    private readonly Func<bool?> _sunshineUpnp;
    private readonly Func<int> _sunshineBasePort;
    private readonly Func<IReadOnlyList<string>> _addresses;
    private readonly Func<int> _port;
    private readonly RemoteStateHub _state;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly object _publishLock = new();
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private TailscaleStatus? _status;
    private IReadOnlyList<string> _hosts = [];
    private DateTimeOffset? _checkedAt;
    private RouterReport? _routerReport;
    private bool? _sunshineUpnpValue;
    private DateTimeOffset? _routerCheckedAt;
    private ITimer? _settleTimer;
    private bool _watched;
    private bool _disposed;

    /// <param name="addresses">The PC's addresses for phones, home network first (see <see cref="Net.HostAddresses"/>).</param>
    /// <param name="port">The companion's port.</param>
    /// <param name="router">Asks the home router which ports it forwards to this PC; null: not checked.</param>
    /// <param name="sunshineUpnp">Sunshine's UPnP setting (on asks the router to open its ports), null if unknown.</param>
    /// <param name="sunshineBasePort">Sunshine's base port (47989 unless changed), for the phone's check from outside.</param>
    public AccessController(
        ITailscaleProbe probe,
        RemoteControl remote,
        Func<IReadOnlyList<string>> addresses,
        Func<int> port,
        ILogger? logger = null,
        TimeProvider? time = null,
        IRouterProbe? router = null,
        Func<bool?>? sunshineUpnp = null,
        Func<int>? sunshineBasePort = null)
    {
        _probe = probe;
        _router = router;
        _sunshineUpnp = sunshineUpnp ?? (() => null);
        _sunshineBasePort = sunshineBasePort ?? (() => Sunshine.SunshineInstallation.DefaultBasePort);
        _addresses = addresses;
        _port = port;
        _state = remote.State;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;

        remote.Commands.Register("access.check", CheckCommandAsync);
        _state.ListenersChanged += OnListenersChanged;
        _probe.Changed += OnNetworkChanged;
        _watched = _state.ListenerCount > 0;
        Publish();
    }

    /// <summary>What Tailscale said last; null until it was first asked.</summary>
    public TailscaleStatus? Current
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    /// <summary>What the router said last (null until asked, or when there's no router check).</summary>
    public RouterReport? Router
    {
        get
        {
            lock (_lock)
            {
                return _routerReport;
            }
        }
    }

    /// <summary>
    /// Asks Tailscale now (on a background thread) and publishes the result, then asks the router which ports it
    /// forwards to this PC and publishes that too. One at a time.
    /// </summary>
    public async Task RefreshAsync()
    {
        await _refreshing.WaitAsync();
        try
        {
            if (IsDisposed())
            {
                return;
            }

            var status = await Task.Run(() =>
            {
                try
                {
                    return _probe.Read();
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "Asking Tailscale failed");
                    return TailscaleStatus.Unknown;
                }
            });

            IReadOnlyList<string> hosts;
            try
            {
                hosts = _addresses() ?? [];
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Listing the PC's addresses failed");
                hosts = [];
            }

            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                if (_status?.State != status.State)
                {
                    _logger.LogInformation("Tailscale on this PC: {State}", status.State);
                }

                _status = status;
                _hosts = hosts;
                _checkedAt = _time.GetLocalNow();
            }

            Publish();

            if (_router is not null)
            {
                await CheckRouterAsync(hosts);
            }
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private async Task CheckRouterAsync(IReadOnlyList<string> hosts)
    {
        var home = hosts.Where(h => !(System.Net.IPAddress.TryParse(h, out var ip) && HostAddresses.IsTailnet(ip))).ToList();
        RouterReport report;
        using var timeout = new CancellationTokenSource(RouterTimeout);
        try
        {
            report = await _router!.CheckAsync(home, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            report = new RouterReport("error", null, [], 0, "the router didn't answer in time");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Asking the router about forwarded ports failed");
            report = new RouterReport("error", null, [], 0, e.Message);
        }

        bool? sunshineUpnp;
        try
        {
            sunshineUpnp = _sunshineUpnp();
        }
        catch (Exception)
        {
            sunshineUpnp = null;
        }

        var verdict = Exposure.Verdict(report, sunshineUpnp);
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            if (verdict == "open" && Exposure.Verdict(_routerReport, _sunshineUpnpValue) != "open")
            {
                _logger.LogWarning(
                    "The router forwards ports from the internet to this PC: {Mappings}{Sunshine}",
                    string.Join(", ", report.ToThisPc.Select(m => $"{m.Protocol} {m.ExternalPort} → {m.InternalPort} ({m.Description})")),
                    sunshineUpnp == true ? "; Sunshine's UPnP setting is on" : "");
            }

            _routerReport = report;
            _sunshineUpnpValue = sunshineUpnp;
            _routerCheckedAt = _time.GetLocalNow();
        }

        Publish();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _settleTimer?.Dispose();
            _settleTimer = null;
        }

        _state.ListenersChanged -= OnListenersChanged;
        _probe.Changed -= OnNetworkChanged;
    }

    private bool IsDisposed()
    {
        lock (_lock)
        {
            return _disposed;
        }
    }

    private async Task<RemoteReply> CheckCommandAsync(RemoteCall call)
    {
        await RefreshAsync();
        var state = Current?.State ?? "unknown";
        return RemoteReply.Ok(new { tailscale = state }).WithLogNote("Tailscale " + state);
    }

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        bool first;
        lock (_lock)
        {
            var watched = _state.ListenerCount > 0;
            first = watched && !_watched;
            _watched = watched;
        }

        if (first)
        {
            RefreshInBackground(); // a phone opened the Remote tab: give it a fresh answer
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        lock (_lock)
        {
            // Nobody watching: the next phone that opens the Remote tab triggers a fresh check anyway.
            if (_disposed || !_watched)
            {
                return;
            }

            _settleTimer?.Dispose();
            _settleTimer = _time.CreateTimer(_ => OnSettled(), null, SettleDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnSettled()
    {
        lock (_lock)
        {
            _settleTimer?.Dispose();
            _settleTimer = null;
        }

        RefreshInBackground();
    }

    private void RefreshInBackground() => _ = RefreshAsync().ContinueWith(
        t => _logger.LogWarning(t.Exception, "Tailscale check failed"),
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted,
        TaskScheduler.Default);

    /// <summary>Called with <see cref="_lock"/> held.</summary>
    private object ExposureSection(int port)
    {
        var r = _routerReport;
        int sunshineBase;
        try
        {
            sunshineBase = _sunshineBasePort();
        }
        catch (Exception)
        {
            sunshineBase = Sunshine.SunshineInstallation.DefaultBasePort;
        }

        return new
        {
            verdict = r is null ? "checking" : Exposure.Verdict(r, _sunshineUpnpValue),
            router = r?.Router,
            routerError = r?.Error,
            publicAddress = r?.PublicAddress,
            sharedPublicAddress = Exposure.IsSharedPublicAddress(r?.PublicAddress),
            mappings = (r?.ToThisPc ?? []).Select(m => new
            {
                protocol = m.Protocol,
                externalPort = m.ExternalPort,
                internalPort = m.InternalPort,
                description = m.Description,
                enabled = m.Enabled,
            }).ToList(),
            otherMappings = r?.OtherMappings ?? 0,
            sunshineUpnp = _sunshineUpnpValue,
            // TCP ports the phone tries from outside: PocketPC's, then Sunshine's.
            checkPorts = new[] { port }.Where(p => p > 0).Concat(Exposure.SunshineTcpPorts(sunshineBase)).ToList(),
            checkedAt = _routerCheckedAt,
        };
    }

    private void Publish()
    {
        lock (_publishLock)
        {
            object section;
            lock (_lock)
            {
                var s = _status;
                int port;
                try
                {
                    port = _port();
                }
                catch (Exception)
                {
                    port = 0;
                }

                int? days = s?.KeyExpiry is { } expiry ? (int)Math.Floor((expiry - _time.GetUtcNow()).TotalDays) : null;
                section = new
                {
                    tailscale = s?.State,
                    address = s?.Address,
                    name = s?.Name,
                    keyExpiry = s?.KeyExpiry,
                    keyExpiryDays = days,
                    addresses = _hosts,
                    port,
                    checkedAt = _checkedAt,
                    exposure = _router is null ? null : ExposureSection(port),
                };
            }

            _state.Publish(Section, section);
        }
    }
}
