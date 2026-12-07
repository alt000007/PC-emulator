using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Input;

/// <summary>Says whether the control that has the keyboard focus on the PC takes typed text.</summary>
public interface ITextFocusProbe
{
    /// <summary>
    /// True when a text box (a text field, a search box, a browser's address bar, an editable document) has the keyboard
    /// focus; false otherwise, and when it can't be told. Games that draw their own text boxes read as false.
    /// </summary>
    bool FocusIsEditable();
}

/// <summary>
/// While a phone streams, tells it whether a text box has the keyboard focus on the PC (live section
/// <see cref="Section"/>: <c>{"editable": true}</c>), so the phone can open its keyboard by itself.
/// It looks <see cref="Interval"/> apart, and only while a stream's safety link is open. Only that yes/no leaves the PC:
/// never which window or field it is, or what's in it.
/// </summary>
public sealed class TextFocusWatcher : IDisposable
{
    /// <summary>The live section's name.</summary>
    public const string Section = "textFocus";

    /// <summary>How often the focus is looked at while a phone streams.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(300);

    private readonly RemoteStateHub _state;
    private readonly ITextFocusProbe _probe;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private ITimer? _timer;
    private int _busy;
    private bool _failureLogged;
    private bool _disposed;

    public TextFocusWatcher(RemoteStateHub state, ITextFocusProbe probe, ILogger? logger = null, TimeProvider? time = null)
    {
        _state = state;
        _probe = probe;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _state.Publish(Section, new { editable = false });
        _state.ListenersChanged += OnListenersChanged;
        OnListenersChanged(this, EventArgs.Empty);
    }

    /// <summary>Whether the focus is being watched now (a phone streams).</summary>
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

    /// <summary>Looks at the focus once and publishes the answer (the timer calls this; tests call it directly).</summary>
    public void Check()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return; // the last look is still waiting for a busy program: don't pile up
        }

        try
        {
            bool editable;
            try
            {
                editable = _probe.FocusIsEditable();
            }
            catch (Exception e)
            {
                if (!_failureLogged)
                {
                    _failureLogged = true;
                    _logger.LogInformation("Couldn't tell whether a text box has the focus ({Error}); the phone opens its keyboard by hand", e.Message);
                }

                editable = false;
            }

            lock (_lock)
            {
                if (_disposed || _timer is null)
                {
                    return; // the stream ended meanwhile: stay at "no text box"
                }
            }

            _state.Publish(Section, new { editable });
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
    }

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        var streaming = _state.StreamingCount > 0;
        bool stopped;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            stopped = false;
            if (streaming && _timer is null)
            {
                _timer = _time.CreateTimer(_ => Check(), null, TimeSpan.Zero, Interval);
            }
            else if (!streaming && _timer is not null)
            {
                _timer.Dispose();
                _timer = null;
                stopped = true;
            }
        }

        if (stopped)
        {
            _state.Publish(Section, new { editable = false });
        }
    }
}
