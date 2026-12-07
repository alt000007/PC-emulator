using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Power;

/// <summary>A lock, sleep, restart or shutdown waiting for its countdown to end.</summary>
public sealed record PendingPower(PowerAction Action, DateTimeOffset At, int Seconds, string By);

/// <summary>
/// Power and system in the Remote tab: keep awake (with an optional timer), lock / sleep / restart / shut down after a
/// countdown on the PC that can be cancelled from the phone or the PC, night light and Do Not Disturb. Publishes the
/// <c>power</c> section and handles <c>power.*</c> commands.
/// <list type="bullet">
/// <item>Power actions need <c>confirm: true</c> (the phone asks first), only one can wait at a time, and the PC shows
/// the countdown with a Cancel button (<see cref="PendingChanged"/>). They're never automatic.</item>
/// <item>The one exception is <c>power.lockNow</c>, the phone's one-tap Lock: locking loses nothing (programs keep
/// running) and only protects the PC, so it acts at once. Verify, never assume: it answers OK only once Windows says the
/// session is locked.</item>
/// <item>Keep awake survives PocketPC restarts (power.json), timer included.</item>
/// </list>
/// </summary>
public sealed class PowerController : IDisposable
{
    public const string Section = "power";
    public const int DefaultCountdown = 10;
    public const int MinCountdown = 5;
    public const int MaxCountdown = 120;
    public const int MaxKeepAwakeMinutes = 24 * 60;

    /// <summary>How long <c>power.lockNow</c> waits for Windows to show the lock screen before saying it didn't.</summary>
    public static readonly TimeSpan DefaultLockConfirmWait = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan LockCheckInterval = TimeSpan.FromMilliseconds(100);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IPowerBackend _backend;
    private readonly RemoteStateHub _state;
    private readonly RemoteCommandRouter _commands;
    private readonly string _settingsPath;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _lockConfirmWait;
    private readonly object _lock = new();
    private readonly object _publishLock = new();
    private readonly Settings _settings;
    private ITimer? _keepAwakeTimer;
    private ITimer? _countdown;
    private PendingPower? _pending;
    private string? _lastError;
    private bool _disposed;

    /// <param name="restoreKeepAwake">False in safe mode or after a crash: keep-awake starts off whatever it was.</param>
    /// <param name="lockConfirmWait">How long the one-tap lock waits for Windows to confirm it (tests: zero).</param>
    public PowerController(
        IPowerBackend backend, RemoteControl remote, string settingsPath, ILogger? logger = null, TimeProvider? time = null,
        bool restoreKeepAwake = true, TimeSpan? lockConfirmWait = null)
    {
        _backend = backend;
        _state = remote.State;
        _commands = remote.Commands;
        _settingsPath = settingsPath;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _lockConfirmWait = lockConfirmWait ?? DefaultLockConfirmWait;
        _settings = Settings.Load(settingsPath);

        _commands.Register("power.keepAwake", call => Task.FromResult(KeepAwakeCommand(call)));
        _commands.Register("power.action", call => Task.FromResult(ActionCommand(call)));
        _commands.Register("power.lockNow", LockNowCommand);
        _commands.Register("power.cancel", call => Task.FromResult(Cancel(call.Device.Name) ? RemoteReply.Ok() : RemoteReply.Fail("nothing_pending", 409)));
        _commands.Register("power.nightLight", call => Task.FromResult(SettingCommand(call, night: true)));
        _commands.Register("power.doNotDisturb", call => Task.FromResult(SettingCommand(call, night: false)));
        _state.ListenersChanged += OnListenersChanged;

        // Keep awake was on when PocketPC stopped: carry on (if its timer hasn't run out meanwhile).
        lock (_lock)
        {
            if (_settings.KeepAwake && (!restoreKeepAwake || _settings.KeepAwakeUntil is { } until && until <= _time.GetUtcNow()))
            {
                if (!restoreKeepAwake)
                {
                    _logger.LogInformation("Keep awake was on when PocketPC stopped; starting with it off (safe start)");
                }

                _settings.KeepAwake = false;
                _settings.KeepAwakeUntil = null;
                Save();
            }

            if (_settings.KeepAwake)
            {
                _backend.SetKeepAwake(true);
                ArmKeepAwakeTimer();
                _logger.LogInformation("Keep awake was on when PocketPC stopped; it stays on");
            }
        }

        Publish();
    }

    /// <summary>Raised (on any thread) when a countdown starts, is cancelled or ends. The PC shows it with a Cancel button.</summary>
    public event EventHandler<PendingPower?>? PendingChanged;

    public PendingPower? Pending
    {
        get
        {
            lock (_lock)
            {
                return _pending;
            }
        }
    }

    public bool KeepAwake
    {
        get
        {
            lock (_lock)
            {
                return _settings.KeepAwake;
            }
        }
    }

    /// <summary>Keep awake on (for <paramref name="minutes"/>, or until turned off) or off.</summary>
    public void SetKeepAwake(bool on, int? minutes)
    {
        lock (_lock)
        {
            _settings.KeepAwake = on;
            _settings.KeepAwakeUntil = on && minutes is { } m ? _time.GetUtcNow().AddMinutes(m) : null;
            _backend.SetKeepAwake(on);
            ArmKeepAwakeTimer();
            Save();
        }

        _logger.LogInformation("Keep awake {State}", on ? minutes is { } m2 ? $"on for {m2} min" : "on" : "off");
        Publish();
    }

    /// <summary>Starts a countdown; the action runs when it ends unless cancelled. False when one is already waiting.</summary>
    public bool Start(PowerAction action, int seconds, string by)
    {
        PendingPower pending;
        lock (_lock)
        {
            if (_pending is not null || _disposed)
            {
                return false;
            }

            pending = new PendingPower(action, _time.GetLocalNow().AddSeconds(seconds), seconds, by);
            _pending = pending;
            _lastError = null;
            _countdown = _time.CreateTimer(_ => Run(pending), null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);
        }

        _logger.LogInformation("{Action} in {Seconds} s (asked by {By})", action, seconds, by);
        RaisePendingChanged(pending);
        Publish();
        return true;
    }

    /// <summary>Cancels the waiting action. <paramref name="by"/>: a phone's name, or "PC". False when nothing was waiting.</summary>
    public bool Cancel(string by)
    {
        PendingPower? cancelled;
        lock (_lock)
        {
            cancelled = _pending;
            if (cancelled is null)
            {
                return false;
            }

            _pending = null;
            _countdown?.Dispose();
            _countdown = null;
        }

        _logger.LogInformation("{Action} cancelled by {By}", cancelled.Action, by);
        RaisePendingChanged(null);
        Publish();
        return true;
    }

    /// <summary>Cancel button on the PC's countdown notice; written to the command log.</summary>
    public void CancelFromPc()
    {
        var pending = Pending;
        if (pending is not null && Cancel("PC"))
        {
            _commands.LogLocal("countdown", "power.cancel", $"{Name(pending.Action)} cancelled at the PC");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _countdown?.Dispose();
            _keepAwakeTimer?.Dispose();
        }

        _state.ListenersChanged -= OnListenersChanged;
    }

    private void Run(PendingPower pending)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_pending, pending) || _disposed)
            {
                return; // cancelled meanwhile
            }

            _pending = null;
            _countdown?.Dispose();
            _countdown = null;
        }

        // Tell the phone before acting: sleep only returns once the PC wakes up again, and a shutdown may not leave
        // time to send anything afterwards.
        RaisePendingChanged(null);
        Publish();
        bool ok;
        try
        {
            ok = _backend.Execute(pending.Action);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Action} failed", pending.Action);
            ok = false;
        }

        _commands.LogLocal("countdown", "power." + Name(pending.Action), ok ? $"done (asked by {pending.By})" : "Windows refused");
        if (!ok)
        {
            lock (_lock)
            {
                _lastError = Name(pending.Action);
            }

            Publish();
        }
    }

    private void ArmKeepAwakeTimer()
    {
        _keepAwakeTimer?.Dispose();
        _keepAwakeTimer = null;
        if (_settings.KeepAwake && _settings.KeepAwakeUntil is { } until)
        {
            var due = until - _time.GetUtcNow();
            _keepAwakeTimer = _time.CreateTimer(_ => KeepAwakeEnded(until), null, due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
        }
    }

    private void KeepAwakeEnded(DateTimeOffset until)
    {
        lock (_lock)
        {
            if (_disposed || !_settings.KeepAwake || _settings.KeepAwakeUntil != until)
            {
                return;
            }

            _settings.KeepAwake = false;
            _settings.KeepAwakeUntil = null;
            _backend.SetKeepAwake(false);
            Save();
        }

        _commands.LogLocal("timer", "power.keepAwake", "off (timer ended)");
        Publish();
    }

    private void RaisePendingChanged(PendingPower? pending)
    {
        try
        {
            PendingChanged?.Invoke(this, pending);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Showing the countdown failed");
        }
    }

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        // Night light and Do Not Disturb can be changed at the PC; read them when a phone opens the Remote tab.
        if (_state.ListenerCount > 0)
        {
            Publish();
        }
    }

    private void Save()
    {
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(e, "Couldn't save power.json");
        }
    }

    // ---- Commands ----

    private RemoteReply KeepAwakeCommand(RemoteCall call)
    {
        var on = call.GetBool("on");
        var minutes = call.GetOptionalInt("minutes", 1, MaxKeepAwakeMinutes);
        SetKeepAwake(on, minutes);

        // Verify, don't assume: when the backend can tell, "on" is only OK if Windows took PocketPC's power request.
        if (_backend.KeepAwake is { } status && status.Active != on)
        {
            return RemoteReply.Fail("not_applied", 502, status.Problem);
        }

        return RemoteReply.Ok();
    }

    private RemoteReply ActionCommand(RemoteCall call)
    {
        var action = call.GetString("action", 20) switch
        {
            "lock" => PowerAction.Lock,
            "sleep" => PowerAction.Sleep,
            "restart" => PowerAction.Restart,
            "shutdown" => PowerAction.Shutdown,
            _ => throw new RemoteArgumentException("action"),
        };

        // The phone asks "Shut down?" first; a command without the answer is refused.
        if (!call.Has("confirm") || !call.GetBool("confirm"))
        {
            return RemoteReply.Fail("confirm_required");
        }

        var seconds = call.GetOptionalInt("seconds", MinCountdown, MaxCountdown) ?? DefaultCountdown;
        return Start(action, seconds, call.Device.Name)
            ? RemoteReply.Ok(new { seconds })
            : RemoteReply.Fail("already_pending", 409);
    }

    /// <summary>
    /// The phone's one-tap Lock: locks at once, no question and no countdown. A lock that was counting down is this
    /// one (it's cancelled); a sleep, restart or shutdown counting down carries on.
    /// Answers OK (<c>{"locked":true}</c>) only once Windows says the session is locked; <c>{"locked":null}</c> when
    /// this PC can't tell; <c>device_error</c> when Windows refused; <c>not_applied</c> when it accepted but still isn't
    /// locked after <see cref="DefaultLockConfirmWait"/>.
    /// </summary>
    private async Task<RemoteReply> LockNowCommand(RemoteCall call)
    {
        if (Pending is { Action: PowerAction.Lock })
        {
            Cancel(call.Device.Name);
        }

        bool ok;
        try
        {
            ok = _backend.Execute(PowerAction.Lock);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Lock failed");
            ok = false;
        }

        if (!ok)
        {
            return RemoteReply.Fail("device_error", 502, "Windows refused to lock the PC.");
        }

        // Verify, never assume: Windows' lock call only starts the lock. Wait for the session to say it's locked.
        var deadline = _time.GetUtcNow() + _lockConfirmWait;
        while (true)
        {
            bool? locked;
            try
            {
                locked = _backend.IsLocked();
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Reading the lock state failed");
                locked = null;
            }

            if (locked is null)
            {
                return RemoteReply.Ok(new { locked = (bool?)null }).WithLogNote("this PC can't confirm the lock");
            }

            if (locked.Value)
            {
                _logger.LogInformation("Locked at once (asked by {By})", call.Device.Name);
                return RemoteReply.Ok(new { locked = true });
            }

            if (_time.GetUtcNow() >= deadline)
            {
                break;
            }

            await Task.Delay(LockCheckInterval, _time, call.Cancellation);
        }

        var waited = (int)Math.Round(_lockConfirmWait.TotalSeconds);
        _logger.LogWarning("Lock: Windows accepted it, but the session still isn't locked after {Seconds} s", waited);
        return RemoteReply.Fail("not_applied", 502, $"Windows accepted the lock, but the PC still wasn't locked {waited} s later.");
    }

    private RemoteReply SettingCommand(RemoteCall call, bool night)
    {
        var on = call.GetBool("on");
        var current = night ? _backend.NightLight() : _backend.NotificationsOff();
        if (current is null)
        {
            Publish(); // the phone may still show it as available
            return RemoteReply.Fail("not_supported", 409);
        }

        var ok = night ? _backend.SetNightLight(on) : _backend.SetNotificationsOff(on);
        var now = night ? _backend.NightLight() : _backend.NotificationsOff();
        Publish();
        return ok && now == on ? RemoteReply.Ok() : RemoteReply.Fail("not_applied", 502);
    }

    // ---- Section ----

    private static string Name(PowerAction action) => action switch
    {
        PowerAction.Lock => "lock",
        PowerAction.Sleep => "sleep",
        PowerAction.Restart => "restart",
        _ => "shutdown",
    };

    private void Publish()
    {
        lock (_publishLock)
        {
            bool? nightLight;
            bool? notificationsOff;
            KeepAwakeStatus? awake;
            try
            {
                nightLight = _backend.NightLight();
                notificationsOff = _backend.NotificationsOff();
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Reading night light / notifications failed");
                nightLight = null;
                notificationsOff = null;
            }

            try
            {
                awake = _backend.KeepAwake;
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Reading the keep-awake request failed");
                awake = null;
            }

            object section;
            lock (_lock)
            {
                var now = _time.GetLocalNow();
                section = new
                {
                    keepAwake = new
                    {
                        on = _settings.KeepAwake,
                        until = _settings.KeepAwakeUntil?.ToOffset(now.Offset),

                        // Verify, never assume: whether Windows accepted PocketPC's own request (null: not known).
                        active = awake?.Active,
                        problem = awake?.Problem,
                    },
                    pending = _pending is { } p ? new
                    {
                        action = Name(p.Action),
                        at = p.At,
                        seconds = p.Seconds,
                        secondsLeft = Math.Max(0, (int)Math.Ceiling((p.At - now).TotalSeconds)),
                        by = p.By,
                    } : null,
                    lastError = _lastError,
                    countdownSeconds = DefaultCountdown,
                    nightLight,
                    doNotDisturb = notificationsOff,
                };
            }

            _state.Publish(Section, section);
        }
    }

    /// <summary>power.json: keep awake and its end time.</summary>
    private sealed class Settings
    {
        public bool KeepAwake { get; set; }

        public DateTimeOffset? KeepAwakeUntil { get; set; }

        public static Settings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new Settings();
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Defaults; the next save replaces the broken file.
            }

            return new Settings();
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, path, overwrite: true);
        }
    }
}
