using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;

namespace PocketPC.Core.Remote;

/// <summary>
/// The Remote tab's live state, split into sections ("display", "privacy", "sound", "power", "status"…).
/// Feature modules <see cref="Publish"/> a section whenever it changes; phones that have the Remote tab
/// open hold a live connection (<see cref="Subscribe"/>) and get only what changed. Nothing is polled:
/// with no phone watching, publishing is just a dictionary update.
/// A phone's live connection is closed as soon as it is revoked or its Remote access is switched off.
/// </summary>
public sealed class RemoteStateHub : IDisposable
{
    /// <summary>Version of the Remote API (sections, commands, live events). Phones show "update PocketPC on the PC" when it's newer than they know.</summary>
    public const int ApiVersion = 1;

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, JsonElement> _sections = new(StringComparer.Ordinal);
    private readonly List<LiveSubscription> _subscriptions = [];
    private readonly object _lock = new();
    private readonly DeviceStore _devices;
    private readonly ILogger _logger;

    public RemoteStateHub(DeviceStore devices, ILogger? logger = null)
    {
        _devices = devices;
        _logger = logger ?? NullLogger.Instance;
        _devices.Changed += OnDevicesChanged;
    }

    /// <summary>
    /// Raised (on any thread) when a phone opens or closes the Remote tab or a stream's safety link. Status sampling
    /// runs only while <see cref="ListenerCount"/> &gt; 0; the safety rules follow <see cref="StreamingCount"/>.
    /// </summary>
    public event EventHandler? ListenersChanged;

    public int ListenerCount
    {
        get
        {
            lock (_lock)
            {
                return _subscriptions.Count;
            }
        }
    }

    /// <summary>Sets a section (any JSON-serialisable value, camelCase) and pushes it to watching phones if it changed. Null removes it.</summary>
    public void Publish(string section, object? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(section);
        JsonElement? element = value is null ? null : value is JsonElement e ? e.Clone() : JsonSerializer.SerializeToElement(value, WebJson);

        List<LiveSubscription> targets;
        lock (_lock)
        {
            if (element is { } newValue)
            {
                if (_sections.TryGetValue(section, out var old) && old.GetRawText() == newValue.GetRawText())
                {
                    return;
                }

                _sections[section] = newValue;
            }
            else if (!_sections.Remove(section))
            {
                return;
            }

            targets = [.. _subscriptions];
        }

        foreach (var subscription in targets)
        {
            subscription.Enqueue(section, element);
        }
    }

    public IReadOnlyDictionary<string, JsonElement> Snapshot()
    {
        lock (_lock)
        {
            return new Dictionary<string, JsonElement>(_sections, StringComparer.Ordinal);
        }
    }

    /// <summary>Live connections of phones that are streaming the PC right now (their stream's safety link).</summary>
    public int StreamingCount
    {
        get
        {
            lock (_lock)
            {
                return _subscriptions.Count(s => s.Options.Streaming);
            }
        }
    }

    /// <summary>Streaming phones that show their on-screen controller.</summary>
    public int OverlayCount
    {
        get
        {
            lock (_lock)
            {
                return _subscriptions.Count(s => s.Options.Streaming && s.Options.Overlay);
            }
        }
    }

    /// <summary>Streaming phones that stream in SDR and asked for Windows HDR to be off meanwhile.</summary>
    public int CleanSdrCount
    {
        get
        {
            lock (_lock)
            {
                return _subscriptions.Count(s => s.Options.Streaming && s.Options.CleanSdr);
            }
        }
    }

    /// <summary>
    /// Starts a live connection for a phone. Take the snapshot after subscribing, so no change is missed.
    /// Dispose the subscription when the connection ends. <paramref name="options"/> says whether the phone is
    /// streaming (and showing its on-screen controller); the safety rules follow it.
    /// </summary>
    public LiveSubscription Subscribe(PairedDevice device, LiveOptions options = default)
    {
        var subscription = new LiveSubscription(this, device.Id, options);
        lock (_lock)
        {
            _subscriptions.Add(subscription);
        }

        RaiseListenersChanged();

        // The phone may have been revoked between authentication and now.
        if (!IsStillAllowed(device.Id, out var reason))
        {
            subscription.Close(reason);
        }

        return subscription;
    }

    /// <summary>Ends one phone's live connections (it locked, or its passkey was reset).</summary>
    public int CloseDevice(string deviceId, string reason)
    {
        var closed = 0;
        foreach (var subscription in Current().Where(s => s.DeviceId == deviceId))
        {
            subscription.Close(reason);
            closed++;
        }

        return closed;
    }

    /// <summary>Ends every live connection (companion shutting down).</summary>
    public void CloseAll(string reason)
    {
        foreach (var subscription in Current())
        {
            subscription.Close(reason);
        }
    }

    public void Dispose()
    {
        _devices.Changed -= OnDevicesChanged;
        CloseAll("shutting_down");
    }

    internal void Remove(LiveSubscription subscription)
    {
        bool removed;
        lock (_lock)
        {
            removed = _subscriptions.Remove(subscription);
        }

        if (removed)
        {
            RaiseListenersChanged();
        }
    }

    private List<LiveSubscription> Current()
    {
        lock (_lock)
        {
            return [.. _subscriptions];
        }
    }

    private bool IsStillAllowed(string deviceId, out string reason)
    {
        var device = _devices.FindById(deviceId);
        if (device is null)
        {
            reason = "revoked";
            return false;
        }

        if (!device.RemoteAllowed)
        {
            reason = "remote_not_allowed";
            return false;
        }

        reason = "";
        return true;
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        foreach (var subscription in Current())
        {
            if (!IsStillAllowed(subscription.DeviceId, out var reason))
            {
                _logger.LogInformation("Closing live Remote connection of {Device}: {Reason}", subscription.DeviceId, reason);
                subscription.Close(reason);
            }
        }
    }

    private void RaiseListenersChanged()
    {
        try
        {
            ListenersChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ListenersChanged handler failed");
        }
    }
}

/// <summary>What a live connection is for: the Remote tab (default), or a stream's safety link.</summary>
/// <param name="Streaming">The phone is streaming the PC (mouse, keyboard and controllers go through Sunshine).</param>
/// <param name="Overlay">It shows its on-screen controller.</param>
/// <param name="CleanSdr">
/// It streams in SDR and asks for Windows HDR to be switched off meanwhile, so the picture isn't washed out
/// (an HDR desktop sent as SDR looks grey and flat). PocketPC switches HDR back on when the stream ends.
/// </param>
public readonly record struct LiveOptions(bool Streaming, bool Overlay, bool CleanSdr = false);

/// <summary>
/// One phone's live connection. Changes are coalesced per section: if a slider moves ten times while the
/// connection is busy, the phone gets only the latest value.
/// </summary>
public sealed class LiveSubscription : IDisposable
{
    private readonly RemoteStateHub _hub;
    private readonly Channel<bool> _doorbell = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _closed = new();
    private readonly object _lock = new();
    private Dictionary<string, JsonElement?> _pending = new(StringComparer.Ordinal);
    private int _disposed;

    internal LiveSubscription(RemoteStateHub hub, string deviceId, LiveOptions options)
    {
        _hub = hub;
        DeviceId = deviceId;
        Options = options;
    }

    public string DeviceId { get; }

    public LiveOptions Options { get; }

    /// <summary>Cancelled when the PC ends this connection; <see cref="CloseReason"/> says why.</summary>
    public CancellationToken Closed => _closed.Token;

    /// <summary><c>revoked</c>, <c>remote_not_allowed</c> or <c>shutting_down</c>; null while open.</summary>
    public string? CloseReason { get; private set; }

    /// <summary>Waits until something changed (true) or <paramref name="timeout"/> passed (false). Throws when closed or cancelled.</summary>
    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
        linked.CancelAfter(timeout);
        try
        {
            await _doorbell.Reader.WaitToReadAsync(linked.Token);
            _doorbell.Reader.TryRead(out _);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_closed.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Changed sections since the last call (value null = section removed).</summary>
    public IReadOnlyList<KeyValuePair<string, JsonElement?>> TakePending()
    {
        Dictionary<string, JsonElement?> taken;
        lock (_lock)
        {
            taken = _pending;
            _pending = new(StringComparer.Ordinal);
        }

        return [.. taken];
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _hub.Remove(this);
            _closed.Dispose();
        }
    }

    internal void Enqueue(string section, JsonElement? value)
    {
        lock (_lock)
        {
            _pending[section] = value;
        }

        _doorbell.Writer.TryWrite(true);
    }

    internal void Close(string reason)
    {
        lock (_lock)
        {
            if (CloseReason is not null || _disposed != 0)
            {
                return;
            }

            CloseReason = reason;
        }

        try
        {
            _closed.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Disposed concurrently: the connection is already gone.
        }
    }
}
