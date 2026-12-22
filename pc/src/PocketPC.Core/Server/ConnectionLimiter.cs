namespace PocketPC.Core.Server;

/// <summary>Limits for <see cref="ConnectionLimiter"/>. The defaults suit a home PC with a few phones.</summary>
public sealed record ConnectionLimits
{
    /// <summary>Open connections one address may hold. A phone uses 2 to 5 (live view, touchpad, commands).</summary>
    public int PerAddress { get; init; } = 8;

    /// <summary>Open connections one address may hold once a paired phone has used it.</summary>
    public int PerPairedAddress { get; init; } = 16;

    /// <summary>Open connections, over all addresses no paired phone has used, that aren't known to be a paired phone.</summary>
    public int Unknown { get; init; } = 32;

    /// <summary>Open connections in all. Paired phones always have <c>Total - Unknown</c> of them to themselves.</summary>
    public int Total { get; init; } = 128;

    /// <summary>
    /// How long a connection without a paired phone's certificate may stay open. Unpaired devices only need
    /// <c>/v1/hello</c> and <c>/v1/pair</c>, which take milliseconds; a connection that pairs in the meantime stays.
    /// </summary>
    public TimeSpan UnpairedLifetime { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long an address counts as a paired phone's after it last proved it.</summary>
    public TimeSpan PairedAddressMemory { get; init; } = TimeSpan.FromDays(1);
}

/// <summary>
/// Connection limits for the phone API, so an unpaired device can't use the server up: at most
/// <see cref="ConnectionLimits.PerAddress"/> open connections per address, and all connections not yet known to be a
/// paired phone share <see cref="ConnectionLimits.Unknown"/>. Paired phones keep the rest: an address a paired phone
/// used recently isn't counted in the shared pool, and a connection whose certificate turns out to be a paired
/// phone's leaves it. Unpaired connections are closed after <see cref="ConnectionLimits.UnpairedLifetime"/> (the
/// server does that; see <see cref="Lease.MarkPaired"/>). Thread-safe.
/// </summary>
public sealed class ConnectionLimiter
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _perAddress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _pairedAddresses = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private int _unknown;
    private int _total;

    public ConnectionLimiter(ConnectionLimits? limits = null, TimeProvider? time = null)
    {
        Limits = limits ?? new ConnectionLimits();
        _time = time ?? TimeProvider.System;
    }

    public ConnectionLimits Limits { get; }

    /// <summary>Open connections in all (tests and diagnostics).</summary>
    public int Open
    {
        get
        {
            lock (_lock)
            {
                return _total;
            }
        }
    }

    /// <summary>Open connections counted in the shared pool for unknown devices.</summary>
    public int OpenUnknown
    {
        get
        {
            lock (_lock)
            {
                return _unknown;
            }
        }
    }

    /// <summary>A paired phone proved itself from this address (an authenticated request, or its last address at start).</summary>
    public void RememberPairedAddress(string? address, DateTimeOffset? when = null)
    {
        if (address is null)
        {
            return;
        }

        lock (_lock)
        {
            _pairedAddresses[address] = when ?? _time.GetUtcNow();
            if (_pairedAddresses.Count > 1024)
            {
                foreach (var old in _pairedAddresses.OrderBy(a => a.Value).Take(_pairedAddresses.Count - 512).Select(a => a.Key).ToList())
                {
                    _pairedAddresses.Remove(old);
                }
            }
        }
    }

    public bool IsPairedAddress(string? address)
    {
        lock (_lock)
        {
            return IsPairedAddressLocked(address);
        }
    }

    /// <summary>
    /// A new connection from <paramref name="address"/> (before TLS). Null when a limit is reached: close it at once.
    /// Dispose the lease when the connection ends.
    /// </summary>
    public Lease? TryAcquire(string? address, out string? refusal)
    {
        var key = address ?? "-";
        lock (_lock)
        {
            var paired = IsPairedAddressLocked(address);
            _perAddress.TryGetValue(key, out var fromAddress);
            if (fromAddress >= (paired ? Limits.PerPairedAddress : Limits.PerAddress))
            {
                refusal = "too_many_connections_from_address";
                return null;
            }

            if (!paired && _unknown >= Limits.Unknown)
            {
                refusal = "too_many_unknown_connections";
                return null;
            }

            if (_total >= Limits.Total)
            {
                refusal = "too_many_connections";
                return null;
            }

            _perAddress[key] = fromAddress + 1;
            _total++;
            if (!paired)
            {
                _unknown++;
            }

            refusal = null;
            return new Lease(this, key, countedAsUnknown: !paired);
        }
    }

    private bool IsPairedAddressLocked(string? address) =>
        address is not null && _pairedAddresses.TryGetValue(address, out var seen) && _time.GetUtcNow() - seen <= Limits.PairedAddressMemory;

    private void Release(Lease lease)
    {
        lock (_lock)
        {
            if (_perAddress.TryGetValue(lease.Address, out var n))
            {
                if (n <= 1)
                {
                    _perAddress.Remove(lease.Address);
                }
                else
                {
                    _perAddress[lease.Address] = n - 1;
                }
            }

            _total--;
            if (lease.CountedAsUnknown)
            {
                _unknown--;
            }
        }
    }

    /// <summary>One open connection's place. Disposing it (when the connection ends) frees the place; idempotent.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly ConnectionLimiter _owner;
        private int _disposed;
        private int _paired;

        internal Lease(ConnectionLimiter owner, string address, bool countedAsUnknown)
        {
            _owner = owner;
            Address = address;
            CountedAsUnknown = countedAsUnknown;
        }

        public string Address { get; }

        /// <summary>Whether this connection still takes a place in the shared pool for unknown devices.</summary>
        public bool CountedAsUnknown { get; private set; }

        public bool IsPaired => Volatile.Read(ref _paired) == 1;

        /// <summary>The connection presented a paired phone's certificate: it leaves the shared pool and stays open.</summary>
        public void MarkPaired()
        {
            if (Interlocked.Exchange(ref _paired, 1) == 1 || Volatile.Read(ref _disposed) == 1)
            {
                return;
            }

            _owner.RememberPairedAddress(Address == "-" ? null : Address);
            lock (_owner._lock)
            {
                // Release reads CountedAsUnknown under the same lock, so the pool is decremented exactly once.
                if (CountedAsUnknown && Volatile.Read(ref _disposed) == 0)
                {
                    CountedAsUnknown = false;
                    _owner._unknown--;
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Release(this);
            }
        }
    }
}
