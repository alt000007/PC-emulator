namespace PocketPC.Core.Remote.Input;

/// <summary>
/// Key and button releases Windows may have dropped. While an administrator window or a security screen (UAC) is in
/// front, Windows throws away input from a normal program, a release included: Ctrl would stay down for Windows after
/// the phone let go of it. Such releases are kept here and sent again once input gets through.
/// </summary>
public sealed class PendingReleases : IDisposable
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);

    private readonly IInputInjector _injector;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly HashSet<ushort> _keys = [];
    private readonly HashSet<PointerButton> _buttons = [];
    private ITimer? _timer;
    private bool _disposed;

    public PendingReleases(IInputInjector injector, TimeProvider? time = null)
    {
        _injector = injector;
        _time = time ?? TimeProvider.System;
    }

    public bool Any
    {
        get
        {
            lock (_lock)
            {
                return _keys.Count + _buttons.Count > 0;
            }
        }
    }

    /// <summary>Lets go of a key; remembered for later when Windows may not have taken it.</summary>
    public bool Release(ushort key)
    {
        var sent = _injector.Key(key, false);
        if (sent && !Blocked())
        {
            return true;
        }

        lock (_lock)
        {
            _keys.Add(key);
            Arm();
        }

        return sent;
    }

    /// <summary>Lets go of a mouse button; remembered for later when Windows may not have taken it.</summary>
    public bool Release(PointerButton button)
    {
        var sent = _injector.Button(button, false);
        if (sent && !Blocked())
        {
            return true;
        }

        lock (_lock)
        {
            _buttons.Add(button);
            Arm();
        }

        return sent;
    }

    /// <summary>The phone holds this key again: its own release follows, so the old one is no longer due.</summary>
    public void Forget(ushort key)
    {
        lock (_lock)
        {
            _keys.Remove(key);
        }
    }

    /// <inheritdoc cref="Forget(ushort)"/>
    public void Forget(PointerButton button)
    {
        lock (_lock)
        {
            _buttons.Remove(button);
        }
    }

    /// <summary>Sends what is due if input gets through now (the timer calls this; tests call it directly).</summary>
    public void Retry()
    {
        if (!Any || Blocked())
        {
            return;
        }

        lock (_lock)
        {
            _buttons.RemoveWhere(b => _injector.Button(b, false));
            _keys.RemoveWhere(k => _injector.Key(k, false));
            if (_keys.Count + _buttons.Count == 0)
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    public void Dispose()
    {
        Retry();
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Arm()
    {
        if (!_disposed)
        {
            _timer ??= _time.CreateTimer(_ => Retry(), null, RetryInterval, RetryInterval);
        }
    }

    private bool Blocked()
    {
        try
        {
            return _injector.Probe().BlockedReason is not null;
        }
        catch (Exception)
        {
            return false; // can't tell: don't hold releases back
        }
    }
}
