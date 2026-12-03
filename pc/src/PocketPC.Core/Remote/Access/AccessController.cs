using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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
/// </list>
/// </summary>
public sealed class AccessController : IDisposable
{
    public const string Section = "access";

    /// <summary>Network changes come in bursts (an adapter going up changes several addresses): wait for them to settle.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(3);

    private readonly ITailscaleProbe _probe;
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
    private ITimer? _settleTimer;
    private bool _watched;
    private bool _disposed;

    /// <param name="addresses">The PC's addresses for phones, home network first (see <see cref="Net.HostAddresses"/>).</param>
    /// <param name="port">The companion's port.</param>
    public AccessController(
        ITailscaleProbe probe,
        RemoteControl remote,
        Func<IReadOnlyList<string>> addresses,
        Func<int> port,
        ILogger? logger = null,
        TimeProvider? time = null)
    {
        _probe = probe;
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

    /// <summary>Asks Tailscale now (on a background thread) and publishes the result. One at a time.</summary>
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
        }
        finally
        {
            _refreshing.Release();
        }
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
                };
            }

            _state.Publish(Section, section);
        }
    }
}
