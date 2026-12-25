using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Input;

/// <summary>The program in front on the PC: its process name (like "robloxplayerbeta") and a friendly name ("Roblox").</summary>
public sealed record ForegroundApp(string App, string Name)
{
    /// <summary>Longest process or friendly name sent to the phone.</summary>
    public const int MaxLength = 64;

    /// <summary>
    /// A process name as the phone keys it (lower case, no ".exe", no folder) and a friendly name (the program's own
    /// description, else the process name). Null when there is no usable process name.
    /// </summary>
    public static ForegroundApp? From(string? processName, string? friendlyName)
    {
        var app = (processName ?? "").Trim();
        var slash = Math.Max(app.LastIndexOf('\\'), app.LastIndexOf('/'));
        if (slash >= 0)
        {
            app = app[(slash + 1)..];
        }

        if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            app = app[..^4];
        }

        app = Clean(app).ToLowerInvariant();
        if (app.Length == 0)
        {
            return null;
        }

        var name = Clean(friendlyName ?? "");
        return new ForegroundApp(app, name.Length > 0 ? name : app);
    }

    private static string Clean(string text)
    {
        var chars = text.Where(c => !char.IsControl(c)).ToArray();
        var clean = new string(chars).Trim();
        return clean.Length > MaxLength ? clean[..MaxLength] : clean;
    }
}

/// <summary>Says which program is in front on the PC.</summary>
public interface IForegroundAppProbe
{
    /// <summary>The program whose window is in front, or null when it can't be told (or nothing is in front).</summary>
    ForegroundApp? Current();
}

/// <summary>
/// While a phone streams, tells it which program is in front on the PC (live section <see cref="Section"/>:
/// <c>{"app": "robloxplayerbeta", "name": "Roblox"}</c>), so the phone's game controls can come back by themselves
/// for a game they were used with. Only the program's process name and its own description leave the PC: never a
/// window title, a document name or anything inside the program. Nothing is looked at, and the section is gone, while
/// no phone streams.
/// <para>
/// A program has to stay in front for <see cref="SettleChecks"/> looks in a row before it's reported (a quick Alt+Tab
/// through windows doesn't flip the phone's controls), and the Start menu, the search box, the touch keyboard and
/// PocketPC itself never count as "in front": the game behind them still is.
/// </para>
/// </summary>
public sealed class ForegroundAppWatcher : IDisposable
{
    /// <summary>The live section's name.</summary>
    public const string Section = "foregroundApp";

    /// <summary>How often the program in front is looked at while a phone streams.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(700);

    /// <summary>Looks in a row a new program has to be in front for before it's reported.</summary>
    public const int SettleChecks = 2;

    /// <summary>Windows' own pop-ups over a game, and PocketPC: the program behind them stays the one in front.</summary>
    public static readonly IReadOnlySet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "pocketpc", "pocketpc.companion", "searchhost", "searchapp", "searchui", "startmenuexperiencehost",
        "shellexperiencehost", "textinputhost", "lockapp", "applicationframehost", "taskmgr",
    };

    private readonly RemoteStateHub _state;
    private readonly IForegroundAppProbe _probe;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private ITimer? _timer;
    private int _busy;
    private bool _failureLogged;
    private bool _disposed;
    private ForegroundApp? _reported;
    private ForegroundApp? _candidate;
    private int _candidateChecks;
    private int _watchers;
    private bool _streaming;

    public ForegroundAppWatcher(RemoteStateHub state, IForegroundAppProbe probe, ILogger? logger = null, TimeProvider? time = null)
    {
        _state = state;
        _probe = probe;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _state.Publish(Section, null);
        _state.ListenersChanged += OnListenersChanged;
        OnListenersChanged(this, EventArgs.Empty);
    }

    /// <summary>The program in front as last settled, or null while nothing is watched.</summary>
    public ForegroundApp? Current
    {
        get
        {
            lock (_lock)
            {
                return _reported;
            }
        }
    }

    /// <summary>
    /// Watches until disposed (a phone opened the touchpad, which gets <see cref="Current"/> over its own connection).
    /// The live section still only exists while a phone streams.
    /// </summary>
    public IDisposable BeginWatch()
    {
        lock (_lock)
        {
            _watchers++;
        }

        OnListenersChanged(this, EventArgs.Empty);
        return new Watch(this);
    }

    /// <summary>Whether the program in front is being watched now (a phone streams or has the touchpad open).</summary>
    public bool Watching
    {
        get
        {
            lock (_lock)
            {
                return _timer is not null;
            }
        }
    }

    /// <summary>Looks once and publishes a settled change (the timer calls this; tests call it directly).</summary>
    public void Check()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return; // the last look is still running: don't pile up
        }

        try
        {
            ForegroundApp? now;
            try
            {
                now = _probe.Current();
            }
            catch (Exception e)
            {
                if (!_failureLogged)
                {
                    _failureLogged = true;
                    _logger.LogInformation("Couldn't tell which program is in front ({Error}); the phone keeps its controls as they are", e.Message);
                }

                now = null;
            }

            if (now is null || Ignored.Contains(now.App))
            {
                return; // nothing to say: the phone keeps what it has
            }

            ForegroundApp? publish = null;
            lock (_lock)
            {
                if (_disposed || _timer is null)
                {
                    return; // the stream ended meanwhile
                }

                if (now == _reported)
                {
                    _candidate = null;
                    _candidateChecks = 0;
                    return;
                }

                if (now == _candidate)
                {
                    _candidateChecks++;
                }
                else
                {
                    _candidate = now;
                    _candidateChecks = 1;
                }

                if (_candidateChecks >= SettleChecks || _reported is null)
                {
                    _reported = now;
                    _candidate = null;
                    _candidateChecks = 0;
                    publish = _streaming ? now : null;
                }
            }

            if (publish is not null)
            {
                _logger.LogDebug("Program in front: {App}", publish.App);
                _state.Publish(Section, new { app = publish.App, name = publish.Name });
            }
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        _state.ListenersChanged -= OnListenersChanged;
        _state.Publish(Section, null);
    }

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        var streaming = _state.StreamingCount > 0;
        bool stopped;
        ForegroundApp? known = null;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            stopped = _streaming && !streaming;
            if (streaming && !_streaming)
            {
                known = _reported; // already watching for a touchpad: the stream is told at once
            }

            _streaming = streaming;
            var wanted = streaming || _watchers > 0;
            if (wanted && _timer is null)
            {
                _reported = null;
                _candidate = null;
                _candidateChecks = 0;
                _timer = _time.CreateTimer(_ => Check(), null, TimeSpan.Zero, Interval);
            }
            else if (!wanted && _timer is not null)
            {
                _timer.Dispose();
                _timer = null;
                _reported = null;
            }
        }

        if (stopped)
        {
            _state.Publish(Section, null); // nothing about programs leaves the PC without a stream
        }
        else if (known is not null)
        {
            _state.Publish(Section, new { app = known.App, name = known.Name });
        }
    }

    private void EndWatch()
    {
        lock (_lock)
        {
            _watchers = Math.Max(0, _watchers - 1);
        }

        OnListenersChanged(this, EventArgs.Empty);
    }

    private sealed class Watch(ForegroundAppWatcher owner) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                owner.EndWatch();
            }
        }
    }
}
