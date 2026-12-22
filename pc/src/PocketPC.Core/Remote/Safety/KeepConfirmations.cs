using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Safety;

/// <summary>A change waiting for "Keep these settings?"; it's undone by itself when nobody keeps it in time.</summary>
public sealed record PendingConfirmation(string Id, string What, string By, DateTimeOffset ExpiresAt, int Seconds);

/// <summary>
/// "Keep these settings?", like Windows does after changing the screen resolution: a riskier setting (one that affects
/// input, the screens or power) takes effect at once, and is undone after <see cref="Window"/> unless it's kept. If the
/// change cut the phone or the person off, nobody answers, and it goes back by itself.
/// </summary>
public sealed class KeepConfirmations : IDisposable
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, Entry> _pending = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly TimeSpan _window;
    private bool _disposed;

    public KeepConfirmations(TimeProvider? time = null, ILogger? logger = null, TimeSpan? window = null)
    {
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        _window = window ?? Window;
    }

    /// <summary>Raised (on any thread) when a confirmation starts, is kept, or is undone.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised (on any thread) after a change went back because nobody kept it: (what, by).</summary>
    public event EventHandler<PendingConfirmation>? Reverted;

    public IReadOnlyList<PendingConfirmation> Pending
    {
        get
        {
            lock (_lock)
            {
                return _pending.Values.Select(e => e.Info).OrderBy(p => p.ExpiresAt).ToList();
            }
        }
    }

    /// <summary>
    /// Starts the countdown for a change that has already been made. <paramref name="revert"/> undoes it; it runs at
    /// most once, on a timer thread or the caller of <see cref="Revert"/>.
    /// </summary>
    public PendingConfirmation Begin(string what, string by, Action revert)
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var info = new PendingConfirmation(id, what, by, _time.GetUtcNow() + _window, (int)Math.Ceiling(_window.TotalSeconds));
        var entry = new Entry(info, revert);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pending[id] = entry;
            entry.Timer = _time.CreateTimer(_ => Expire(id), null, _window, Timeout.InfiniteTimeSpan);
        }

        _logger.LogInformation("Keep these settings? {What} (by {By}); undone in {Seconds} s unless kept", what, by, info.Seconds);
        RaiseChanged();
        return info;
    }

    /// <summary>Keeps the change. False when it's no longer waiting (already kept, or already undone).</summary>
    public bool Keep(string id)
    {
        if (Take(id) is not { } entry)
        {
            return false;
        }

        _logger.LogInformation("Kept: {What}", entry.Info.What);
        RaiseChanged();
        return true;
    }

    /// <summary>Undoes the change now. False when it's no longer waiting.</summary>
    public bool Revert(string id)
    {
        if (Take(id) is not { } entry)
        {
            return false;
        }

        Run(entry, "undone");
        return true;
    }

    /// <summary>Undoes everything still waiting (emergency stop, reset).</summary>
    public int RevertAll()
    {
        List<Entry> all;
        lock (_lock)
        {
            all = [.. _pending.Values];
            _pending.Clear();
            foreach (var entry in all)
            {
                entry.Timer?.Dispose();
            }
        }

        foreach (var entry in all)
        {
            Run(entry, "undone");
        }

        return all.Count;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var entry in _pending.Values)
            {
                entry.Timer?.Dispose();
            }

            _pending.Clear();
        }
    }

    private void Expire(string id)
    {
        if (Take(id) is { } entry)
        {
            Run(entry, "not kept in time; undone");
        }
    }

    private Entry? Take(string id)
    {
        lock (_lock)
        {
            if (!_pending.Remove(id, out var entry))
            {
                return null;
            }

            entry.Timer?.Dispose();
            return entry;
        }
    }

    private void Run(Entry entry, string how)
    {
        try
        {
            entry.Revert();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Undoing {What} failed", entry.Info.What);
        }

        _logger.LogInformation("{What}: {How}", entry.Info.What, how);
        RaiseChanged();
        try
        {
            Reverted?.Invoke(this, entry.Info);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Reverted handler failed");
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Changed handler failed");
        }
    }

    private sealed class Entry(PendingConfirmation info, Action revert)
    {
        public PendingConfirmation Info { get; } = info;

        public Action Revert { get; } = revert;

        public ITimer? Timer { get; set; }
    }
}
