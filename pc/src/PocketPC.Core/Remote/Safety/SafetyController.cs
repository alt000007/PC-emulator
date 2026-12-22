using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Core.Remote.Safety;

/// <summary>How this run of PocketPC started, as far as the safety rules care.</summary>
public sealed record SafetyStartup
{
    /// <summary>Started with --safe-mode or with Shift held: phone input and the on-screen controller stay off this run.</summary>
    public bool SafeMode { get; init; }

    /// <summary>Why: "--safe-mode", "Shift was held", "restart in safe mode".</summary>
    public string? SafeModeReason { get; init; }

    /// <summary>The last run crashed or was killed (from <see cref="SessionMarker"/>).</summary>
    public UncleanExit? UncleanExit { get; init; }

    /// <summary>What a reset or restore done at this start changed, to show once.</summary>
    public string? SettingsChanged { get; init; }

    /// <summary>The folder with the settings files (shown so you can delete them by hand).</summary>
    public string SettingsFolder { get; init; } = "";

    /// <summary>Where the settings live, for resets and restores. Null: resets and restores aren't offered.</summary>
    public CompanionPaths? Paths { get; init; }

    /// <summary>
    /// Restarts PocketPC (a reset of everything and a restore need a fresh start). Null when this host can't restart:
    /// the files are then changed in place.
    /// </summary>
    public Func<Task>? Restart { get; init; }

    /// <summary>Forgets every paired phone, including its Sunshine pairing (reset with "forget pairing").</summary>
    public Func<Task>? ForgetAllPhones { get; init; }
}

/// <summary>A change to the safety settings; null fields stay as they are.</summary>
public sealed record SafetyEdit
{
    public bool? PhoneInput { get; init; }

    public bool? OverlayAllowed { get; init; }

    public bool? LocalInputWins { get; init; }

    public int? LocalPauseSeconds { get; init; }

    public int? IdleReleaseSeconds { get; init; }

    public int? DisplayAutoRestoreMinutes { get; init; }

    public bool? RiskyNeedsPasskey { get; init; }
}

/// <summary>What a safety change did: refused (<see cref="Error"/>), applied, or applied and waiting for "Keep?".</summary>
public sealed record SafetyChangeResult(string? Error, PendingConfirmation? Confirmation)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Phone input and the ways back. Publishes the <c>input</c> section (what the phone's stream obeys) and handles
/// <c>input.set</c>, <c>confirm.keep</c>, <c>confirm.revert</c>, <c>settings.reset</c>, <c>settings.backups</c> and
/// <c>settings.restore</c>.
/// <list type="bullet">
/// <item>Real local input wins: while a phone streams, using the PC's own mouse or keyboard pauses the phone's input
/// (the phone lets go of what it held) and lets go of anything simulated input still holds down.</item>
/// <item>A phone that stops streaming (disconnects, sleeps, the app is killed) leaves nothing held down; simulated
/// buttons and modifier keys held with no input for a while are let go of on the PC too.</item>
/// <item>The emergency stop (Ctrl+Alt+Shift+P, or the tray) works in every state: it lets go of everything, switches
/// phone input and the on-screen controller off, ends the streams, and brings back the screens, the sound and normal
/// power behaviour.</item>
/// <item>Riskier settings must be kept within 15 seconds or they go back by themselves.</item>
/// <item>Screens a phone left dark come back by themselves after a while with no phone (configurable).</item>
/// <item>After a crash with the on-screen controller in use, it stays off until turned on again; safe mode starts
/// with phone input off.</item>
/// </list>
/// </summary>
public sealed class SafetyController : IDisposable, ITouchpadGate
{
    public const string Section = "input";
    public const string EmergencyHotkey = "Ctrl+Alt+Shift+P";

    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    /// <summary>Added to the phone's idle time before the PC lets go by itself, so a working phone always goes first.</summary>
    public static readonly TimeSpan PcReleaseGrace = TimeSpan.FromSeconds(2);

    /// <summary>The emergency stop's steps that talk to other programs (Sunshine, monitors) give up after this long.</summary>
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(15);

    private readonly RemoteStateHub _state;
    private readonly RemoteCommandRouter _commands;
    private readonly string _path;
    private readonly ISafetyActions _actions;
    private readonly ILocalInput? _localInput;
    private readonly SessionMarker? _marker;
    private readonly SettingsBackups? _backups;
    private readonly SafetyStartup _startup;
    private readonly KeepConfirmations _confirmations;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly object _publishLock = new();
    private readonly List<string> _startupNotices = [];
    private SafetySettings _settings;
    private ITimer? _tick;
    private int _listeners;
    private int _streaming;
    private int _overlay;
    private int _touchpad;
    private InputEnvironment _environment = new();
    private bool _localActive;
    private DateTimeOffset _localUntil;
    private DateTimeOffset? _restoreAt;
    private bool _hotkeyRegistered;
    private int _emergencyRunning;
    private bool _changePending;
    private bool _disposed;

    public SafetyController(
        RemoteControl remote,
        string settingsPath,
        ISafetyActions actions,
        SafetyStartup? startup = null,
        ILocalInput? localInput = null,
        SessionMarker? marker = null,
        SettingsBackups? backups = null,
        ILogger? logger = null,
        TimeProvider? time = null)
    {
        _state = remote.State;
        _commands = remote.Commands;
        _path = settingsPath;
        _actions = actions;
        _startup = startup ?? new SafetyStartup();
        _localInput = localInput;
        _marker = marker;
        _backups = backups;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _confirmations = new KeepConfirmations(_time, _logger);
        _confirmations.Changed += (_, _) => Publish();
        _confirmations.Reverted += OnReverted;

        _settings = SafetySettings.Load(settingsPath);
        if (_settings.LoadError is not null)
        {
            _logger.LogWarning("safety.json couldn't be read ({Error}); using the safe defaults (copy kept as safety.json.bad)", _settings.LoadError);
        }

        if (_startup.UncleanExit is { } unclean)
        {
            var when = unclean.LastWrite == DateTimeOffset.MinValue ? "" : " (last seen " + Local(unclean.LastWrite) + ")";
            if (unclean.Overlay)
            {
                _settings.OverlayAllowed = false;
                SetNotice($"PocketPC stopped unexpectedly{when} while a phone's on-screen controller was in use. The on-screen " +
                    "controller is off until you turn it on again (PocketPC tray menu → Phone control, or on the phone).");
                Save();
            }
            else
            {
                _startupNotices.Add($"PocketPC didn't close normally last time{when}. It started with safe settings: privacy " +
                    "mode was turned off if it was on, and keep-awake is off.");
            }

            if (_settings.Notice is { } notice && unclean.Overlay)
            {
                _startupNotices.Add(notice);
            }

            _commands.LogLocal("start", "safety.uncleanExit", unclean.Overlay ? "on-screen controller switched off" : "safe start");
        }

        if (_startup.SafeMode)
        {
            _startupNotices.Add($"Safe mode ({_startup.SafeModeReason ?? "asked"}): phone input, the on-screen controller, privacy " +
                "mode, keep-awake and schedules are off for this run. Your settings are kept. Quit PocketPC and start it " +
                "again (or tray menu → Restart normally) to leave safe mode.");
            _commands.LogLocal("start", "safety.safeMode", _startup.SafeModeReason ?? "on");
        }

        if (_startup.SettingsChanged is { } changed)
        {
            _startupNotices.Add(changed);
        }

        remote.Commands.Register("input.set", call => Task.FromResult(SetCommand(call)));
        remote.Commands.Register("confirm.keep", call => Task.FromResult(
            _confirmations.Keep(call.GetString("id", 32)) ? RemoteReply.Ok() : RemoteReply.Fail("not_pending", 404)));
        remote.Commands.Register("confirm.revert", call => Task.FromResult(
            _confirmations.Revert(call.GetString("id", 32)) ? RemoteReply.Ok() : RemoteReply.Fail("not_pending", 404)));
        remote.Commands.Register("settings.reset", ResetCommand);
        remote.Commands.Register("settings.backups", _ => Task.FromResult(BackupsCommand()));
        remote.Commands.Register("settings.restore", RestoreCommand);

        if (_localInput is not null)
        {
            _localInput.RealInput += OnRealInput;
        }

        _state.ListenersChanged += OnListenersChanged;
        OnListenersChanged(this, EventArgs.Empty);
        Publish();
    }

    /// <summary>Raised (on any thread) with a message for the person at the PC: an emergency stop, the screens coming back, a change undone.</summary>
    public event EventHandler<string>? Notice;

    /// <summary>Messages to show once at start (crash detected, safe mode, settings reset or restored).</summary>
    public IReadOnlyList<string> StartupNotices => _startupNotices;

    public bool SafeMode => _startup.SafeMode;

    /// <summary>Phone input as it's applied now (off in safe mode whatever the setting).</summary>
    public bool PhoneInputEffective
    {
        get
        {
            lock (_lock)
            {
                return _settings.PhoneInput && !_startup.SafeMode;
            }
        }
    }

    /// <summary>A copy of the saved settings.</summary>
    public SafetySettings Settings
    {
        get
        {
            lock (_lock)
            {
                return _settings.Copy();
            }
        }
    }

    /// <summary>A phone's real-input pause is in effect (someone uses the PC's own mouse or keyboard).</summary>
    public bool LocalActive
    {
        get
        {
            lock (_lock)
            {
                return _localActive;
            }
        }
    }

    /// <summary>When the screens come back by themselves, if a phone left them dark; null otherwise.</summary>
    public DateTimeOffset? AutoRestoreAt
    {
        get
        {
            lock (_lock)
            {
                return _restoreAt;
            }
        }
    }

    public IReadOnlyList<PendingConfirmation> PendingConfirmations => _confirmations.Pending;

    public SettingsBackups? Backups => _backups;

    /// <summary>Why phone input can't be used now (the touchpad's own reasons come on top), or null.</summary>
    public string? TouchpadBlocked()
    {
        lock (_lock)
        {
            return _startup.SafeMode ? "safe_mode"
                : !_settings.PhoneInput ? "phone_input_off"
                : _localActive ? "local_input"
                : null;
        }
    }

    /// <summary>A touchpad connection opened: watch the PC's own mouse and keyboard while it's open.</summary>
    public IDisposable BeginTouchpad()
    {
        lock (_lock)
        {
            _touchpad++;
        }

        OnListenersChanged(this, EventArgs.Empty);
        return new TouchpadLease(this);
    }

    /// <summary>The PC's input setup for the phone: administrator, the gamepad driver.</summary>
    public void SetEnvironment(InputEnvironment environment)
    {
        lock (_lock)
        {
            _environment = environment;
        }

        Publish();
    }

    /// <summary>"Run as administrator" on or off (takes effect at the next start). Logged; the caller restarts.</summary>
    public void SetRunAsAdmin(bool on, string by)
    {
        lock (_lock)
        {
            _settings.RunAsAdmin = on;
            _environment = _environment with { AdminMode = on };
            Save();
        }

        _logger.LogInformation("Run as administrator {State} by {By}", on ? "on" : "off", by);
        LogFromPc(by, "input.adminMode", on ? "on" : "off");
        Publish();
    }

    /// <summary>The emergency hotkey's registration (another program may own the combination).</summary>
    public void SetHotkeyRegistered(bool registered)
    {
        lock (_lock)
        {
            _hotkeyRegistered = registered;
        }

        Publish();
    }

    /// <summary>
    /// Changes safety settings (phone with <c>input.set</c>, or the tray). A riskier change takes effect at once and must
    /// be kept within 15 seconds (<see cref="Keep"/>); otherwise it goes back by itself.
    /// </summary>
    public SafetyChangeResult Change(SafetyEdit edit, string by)
    {
        if (edit.LocalPauseSeconds is { } pause && pause is < SafetySettings.MinLocalPauseSeconds or > SafetySettings.MaxLocalPauseSeconds)
        {
            return new SafetyChangeResult("invalid_args", null);
        }

        if (edit.IdleReleaseSeconds is { } idle && idle is < SafetySettings.MinIdleReleaseSeconds or > SafetySettings.MaxIdleReleaseSeconds)
        {
            return new SafetyChangeResult("invalid_args", null);
        }

        if (edit.DisplayAutoRestoreMinutes is { } minutes && !SafetySettings.IsValidAutoRestore(minutes))
        {
            return new SafetyChangeResult("invalid_args", null);
        }

        SafetySettings before;
        List<string> riskier;
        lock (_lock)
        {
            if (_startup.SafeMode && (edit.PhoneInput == true || edit.OverlayAllowed == true))
            {
                return new SafetyChangeResult("safe_mode", null);
            }

            before = _settings.Copy();
            var after = _settings;
            after.PhoneInput = edit.PhoneInput ?? after.PhoneInput;
            after.OverlayAllowed = edit.OverlayAllowed ?? after.OverlayAllowed;
            after.LocalInputWins = edit.LocalInputWins ?? after.LocalInputWins;
            after.LocalPauseSeconds = edit.LocalPauseSeconds ?? after.LocalPauseSeconds;
            after.IdleReleaseSeconds = edit.IdleReleaseSeconds ?? after.IdleReleaseSeconds;
            after.DisplayAutoRestoreMinutes = edit.DisplayAutoRestoreMinutes ?? after.DisplayAutoRestoreMinutes;
            after.RiskyNeedsPasskey = edit.RiskyNeedsPasskey ?? after.RiskyNeedsPasskey;
            riskier = Riskier(before, after);
            after.Notice = null;
            after.NoticeId = null;
            Save();
            if (!after.LocalInputWins)
            {
                _localActive = false;
            }
        }

        _logger.LogInformation("Safety settings changed by {By}", by);
        LogFromPc(by, "input.set", Describe(edit));
        PendingConfirmation? confirmation = null;
        if (riskier.Count > 0)
        {
            confirmation = _confirmations.Begin(string.Join(", ", riskier), by, () => Undo(before, edit));
        }

        OnListenersChanged(this, EventArgs.Empty);
        Publish();
        return new SafetyChangeResult(null, confirmation);
    }

    /// <summary>Keeps a change waiting for "Keep these settings?". False when it's no longer waiting.</summary>
    public bool Keep(string id) => _confirmations.Keep(id);

    /// <summary>Undoes a change waiting for "Keep these settings?" now. False when it's no longer waiting.</summary>
    public bool Revert(string id) => _confirmations.Revert(id);

    /// <summary>
    /// Emergency stop: lets go of everything held, switches phone input and the on-screen controller off (until turned
    /// on again), undoes changes waiting to be kept, ends the streams, and brings back the screens, the sound and
    /// normal power behaviour. Every step runs even if another fails. <paramref name="source"/>: "hotkey" or "tray".
    /// </summary>
    public async Task<string> EmergencyStopAsync(string source)
    {
        if (Interlocked.Exchange(ref _emergencyRunning, 1) == 1)
        {
            return "already stopping";
        }

        var done = new List<string>();
        try
        {
            _logger.LogWarning("Emergency stop ({Source})", source);
            if (_localInput is not null)
            {
                var released = Try("let go of input", _localInput.ReleaseForEmergency);
                done.Add(released is { Count: > 0 } ? "let go of " + string.Join(", ", released) : "nothing held");
            }

            var undone = _confirmations.RevertAll();
            lock (_lock)
            {
                _settings.PhoneInput = false;
                _settings.OverlayAllowed = false;
                _localActive = false;
                _restoreAt = null;
                SetNotice($"Emergency stop ({(source == "hotkey" ? EmergencyHotkey : source)}) at {Local(_time.GetUtcNow())}: phone input and " +
                    "the on-screen controller are off until you turn them on again (PocketPC tray menu → Phone control, or on the phone).");
                Save();
            }

            Publish(); // phones stop sending at once
            done.Add("phone input off");
            if (undone > 0)
            {
                done.Add(undone == 1 ? "1 unconfirmed change undone" : $"{undone} unconfirmed changes undone");
            }

            var streams = Step("streams", ct => _actions.EndStreamsAsync(ct));
            var display = Step("screens", _ => _actions.RestoreDisplayAsync(source));
            done.Add(await streams);
            done.Add(await display);
            done.Add(await Step("sound", _ => _actions.RestoreAudioAsync(source)));
            done.Add(Try("power", () => _actions.StopPower(source)) ?? "power: failed");
        }
        finally
        {
            Interlocked.Exchange(ref _emergencyRunning, 0);
        }

        var summary = string.Join("; ", done);
        _commands.LogLocal(source, "emergency.stop", summary);
        _logger.LogWarning("Emergency stop done: {Summary}", summary);
        Publish();
        RaiseNotice("Emergency stop: " + summary + ". Phone input stays off until you turn it on again.");
        return summary;
    }

    /// <summary>
    /// Settings back to their safe defaults. <see cref="ResetScope.Input"/> applies at once; everything (and forgetting
    /// pairing) is done at a fresh start, so PocketPC restarts for it. A backup is taken first. Returns whether it restarts.
    /// </summary>
    public async Task<bool> ResetAsync(ResetScope scope, bool forgetPairing, string by)
    {
        _confirmations.RevertAll();
        if (scope == ResetScope.Input && !forgetPairing)
        {
            _backups?.Create("before input reset");
            lock (_lock)
            {
                _settings = new SafetySettings();
                _localActive = false;
                Save();
            }

            LogFromPc(by, "settings.reset", "input settings");
            OnListenersChanged(this, EventArgs.Empty);
            Publish();
            RaiseNotice("Input and controller settings were reset to the safe defaults.");
            return false;
        }

        LogFromPc(by, "settings.reset",
            (scope == ResetScope.Input ? "input settings" : "everything") + (forgetPairing ? ", forget pairing" : ", pairing kept"));
        return await ChangeAtFreshStartAsync(PendingSettingsChange.Reset(scope, forgetPairing, by), forgetPairing);
    }

    /// <summary>
    /// Restores a settings backup (at a fresh start: PocketPC restarts for it). False if there's no such backup.
    /// <paramref name="fromPhone"/>: the restore never weakens <see cref="SettingsBackups.Protections"/> (the phone also
    /// needed a fresh passkey unlock to ask, see <see cref="Security.RiskyActions"/>).
    /// </summary>
    public async Task<bool> RestoreBackupAsync(string id, string by, bool fromPhone = false)
    {
        if (_backups is null || !SettingsBackups.IsValidId(id) || _backups.List().All(b => b.Id != id))
        {
            return false;
        }

        _confirmations.RevertAll();
        LogFromPc(by, "settings.restore", id);
        await ChangeAtFreshStartAsync(PendingSettingsChange.Restore(id, by, fromPhone), forgetPairing: false);
        return true;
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
            _tick?.Dispose();
            _tick = null;
        }

        _state.ListenersChanged -= OnListenersChanged;
        if (_localInput is not null)
        {
            _localInput.RealInput -= OnRealInput;
            _localInput.SetWatching(false);
        }

        // Quitting with a change still waiting means nobody kept it.
        _confirmations.RevertAll();
        _confirmations.Dispose();
    }

    private static List<string> Riskier(SafetySettings before, SafetySettings after)
    {
        var riskier = new List<string>();
        if (after.PhoneInput && !before.PhoneInput)
        {
            riskier.Add("phone input on");
        }

        if (after.OverlayAllowed && !before.OverlayAllowed)
        {
            riskier.Add("on-screen controller allowed");
        }

        if (!after.LocalInputWins && before.LocalInputWins)
        {
            riskier.Add("real mouse and keyboard no longer pause the phone");
        }

        if (after.LocalPauseSeconds < before.LocalPauseSeconds)
        {
            riskier.Add($"phone pauses {after.LocalPauseSeconds} s after real input");
        }

        if (after.IdleReleaseSeconds > before.IdleReleaseSeconds)
        {
            riskier.Add($"held input let go after {after.IdleReleaseSeconds} s");
        }

        if (!after.RiskyNeedsPasskey && before.RiskyNeedsPasskey)
        {
            riskier.Add("risky actions without asking for the passkey again");
        }

        var oldRestore = before.DisplayAutoRestoreMinutes == 0 ? int.MaxValue : before.DisplayAutoRestoreMinutes;
        var newRestore = after.DisplayAutoRestoreMinutes == 0 ? int.MaxValue : after.DisplayAutoRestoreMinutes;
        if (newRestore > oldRestore)
        {
            riskier.Add(after.DisplayAutoRestoreMinutes == 0
                ? "screens never come back by themselves"
                : $"screens come back after {after.DisplayAutoRestoreMinutes} min");
        }

        return riskier;
    }

    private static string Local(DateTimeOffset at) => at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

    private static string Describe(SafetyEdit edit)
    {
        var parts = new List<string>();
        void Add<T>(string name, T? value)
            where T : struct
        {
            if (value is { } v)
            {
                parts.Add(name + "=" + Convert.ToString(v, CultureInfo.InvariantCulture)!.ToLowerInvariant());
            }
        }

        Add("phoneInput", edit.PhoneInput);
        Add("overlayAllowed", edit.OverlayAllowed);
        Add("localInputWins", edit.LocalInputWins);
        Add("localPauseSeconds", edit.LocalPauseSeconds);
        Add("idleReleaseSeconds", edit.IdleReleaseSeconds);
        Add("displayAutoRestoreMinutes", edit.DisplayAutoRestoreMinutes);
        Add("riskyNeedsPasskey", edit.RiskyNeedsPasskey);
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    /// <summary>
    /// Changes made on the PC itself go to the command log here; a phone's are logged by the command router already
    /// (time, phone, action, arguments, result).
    /// </summary>
    private void LogFromPc(string by, string what, string result)
    {
        if (by is "tray" or "hotkey")
        {
            _commands.LogLocal(by, what, result);
        }
    }

    /// <summary>Undoes the fields <paramref name="edit"/> changed, unless something else changed them since.</summary>
    private void Undo(SafetySettings before, SafetyEdit edit)
    {
        lock (_lock)
        {
            if (edit.PhoneInput is { } p && _settings.PhoneInput == p)
            {
                _settings.PhoneInput = before.PhoneInput;
            }

            if (edit.OverlayAllowed is { } o && _settings.OverlayAllowed == o)
            {
                _settings.OverlayAllowed = before.OverlayAllowed;
            }

            if (edit.LocalInputWins is { } w && _settings.LocalInputWins == w)
            {
                _settings.LocalInputWins = before.LocalInputWins;
            }

            if (edit.LocalPauseSeconds is { } l && _settings.LocalPauseSeconds == l)
            {
                _settings.LocalPauseSeconds = before.LocalPauseSeconds;
            }

            if (edit.IdleReleaseSeconds is { } i && _settings.IdleReleaseSeconds == i)
            {
                _settings.IdleReleaseSeconds = before.IdleReleaseSeconds;
            }

            if (edit.DisplayAutoRestoreMinutes is { } d && _settings.DisplayAutoRestoreMinutes == d)
            {
                _settings.DisplayAutoRestoreMinutes = before.DisplayAutoRestoreMinutes;
            }

            if (edit.RiskyNeedsPasskey is { } r && _settings.RiskyNeedsPasskey == r)
            {
                _settings.RiskyNeedsPasskey = before.RiskyNeedsPasskey;
            }

            Save();
        }

        Publish();
    }

    private void OnReverted(object? sender, PendingConfirmation change)
    {
        _commands.LogLocal("automatic", "confirm.revert", $"{change.What} (by {change.By}): not kept in time, undone");
        RaiseNotice($"Not kept, so it was undone: {change.What}.");
    }

    private async Task<bool> ChangeAtFreshStartAsync(PendingSettingsChange change, bool forgetPairing)
    {
        if (_startup.Paths is not { } paths)
        {
            return false;
        }

        lock (_lock)
        {
            if (_changePending)
            {
                return _startup.Restart is not null;
            }

            _changePending = true;
        }

        // Running state first, while the values to restore are still known: screens back, keep-awake off.
        await Step("screens", _ => _actions.RestoreDisplayAsync("settings change"));
        Try("power", () => _actions.StopPower("settings change"));

        if (_startup.Restart is not { } restart)
        {
            // This host can't restart: change the files now and reload what this controller holds.
            if (forgetPairing && _startup.ForgetAllPhones is { } forgetNow)
            {
                await forgetNow();
            }

            var message = WriteAndApply(change, paths);
            lock (_lock)
            {
                _settings = SafetySettings.Load(_path);
                _changePending = false;
            }

            OnListenersChanged(this, EventArgs.Empty);
            Publish();
            if (message is not null)
            {
                RaiseNotice(message);
            }

            return false;
        }

        change.Save(paths);
        _ = Task.Run(async () =>
        {
            // Let the phone get its answer first: forgetting phones and restarting end its connection.
            await Task.Delay(TimeSpan.FromSeconds(1), _time);
            if (forgetPairing && _startup.ForgetAllPhones is { } forget)
            {
                try
                {
                    await forget();
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Forgetting the paired phones failed");
                }
            }

            await restart();
        });
        return true;
    }

    private string? WriteAndApply(PendingSettingsChange change, CompanionPaths paths)
    {
        change.Save(paths);
        return PendingSettingsChange.ApplyAtStartup(paths, _backups ?? new SettingsBackups(paths));
    }

    private RemoteReply SetCommand(RemoteCall call)
    {
        var edit = new SafetyEdit
        {
            PhoneInput = call.Has("phoneInput") ? call.GetBool("phoneInput") : null,
            OverlayAllowed = call.Has("overlayAllowed") ? call.GetBool("overlayAllowed") : null,
            LocalInputWins = call.Has("localInputWins") ? call.GetBool("localInputWins") : null,
            LocalPauseSeconds = call.GetOptionalInt("localPauseSeconds", SafetySettings.MinLocalPauseSeconds, SafetySettings.MaxLocalPauseSeconds),
            IdleReleaseSeconds = call.GetOptionalInt("idleReleaseSeconds", SafetySettings.MinIdleReleaseSeconds, SafetySettings.MaxIdleReleaseSeconds),
            DisplayAutoRestoreMinutes = call.GetOptionalInt("displayAutoRestoreMinutes", 0, SafetySettings.MaxDisplayAutoRestoreMinutes),
            RiskyNeedsPasskey = call.Has("riskyNeedsPasskey") ? call.GetBool("riskyNeedsPasskey") : null,
        };

        var result = Change(edit, call.Device.Name);
        if (!result.Ok)
        {
            return result.Error == "safe_mode"
                ? RemoteReply.Fail("safe_mode", 409, "PocketPC started in safe mode; start it normally first")
                : RemoteReply.Fail(result.Error!, detail: "displayAutoRestoreMinutes");
        }

        return result.Confirmation is { } c
            ? RemoteReply.Ok(new { confirmId = c.Id, seconds = c.Seconds, what = c.What })
            : RemoteReply.Ok(new { });
    }

    private async Task<RemoteReply> ResetCommand(RemoteCall call)
    {
        var scope = call.GetString("scope", 20) switch
        {
            "input" => ResetScope.Input,
            "everything" => ResetScope.Everything,
            _ => throw new RemoteArgumentException("scope"),
        };
        var forget = call.Has("forgetPairing") && call.GetBool("forgetPairing");
        if (scope != ResetScope.Input && _startup.Paths is null)
        {
            return RemoteReply.Fail("not_supported", 501);
        }

        var restarts = await ResetAsync(scope, forget, call.Device.Name);
        return RemoteReply.Ok(new { restart = restarts });
    }

    private RemoteReply BackupsCommand()
    {
        if (_backups is null)
        {
            return RemoteReply.Ok(new { folder = _startup.SettingsFolder, backups = Array.Empty<object>() });
        }

        var list = _backups.List().Select(b => new { id = b.Id, createdAt = b.CreatedAt, reason = b.Reason, files = b.Files });
        return RemoteReply.Ok(new { folder = _startup.SettingsFolder, backupsFolder = _backups.Folder, backups = list });
    }

    private async Task<RemoteReply> RestoreCommand(RemoteCall call)
    {
        var id = call.GetString("id", 32);
        if (!SettingsBackups.IsValidId(id))
        {
            throw new RemoteArgumentException("id");
        }

        return await RestoreBackupAsync(id, call.Device.Name, fromPhone: true)
            ? RemoteReply.Ok(new { restart = _startup.Restart is not null })
            : RemoteReply.Fail("unknown_backup", 404);
    }

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        var listeners = _state.ListenerCount;
        var streaming = _state.StreamingCount;
        var overlay = _state.OverlayCount;
        var dark = Try("screens", () => _actions.DisplayDark);
        bool releaseNow;
        bool watch;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            // A streaming phone went away (disconnected, asleep, killed): nothing it held may stay held.
            releaseNow = streaming < _streaming;
            if (listeners == 0 && _listeners > 0 && dark && _settings.DisplayAutoRestoreMinutes > 0)
            {
                _restoreAt = _time.GetUtcNow().AddMinutes(_settings.DisplayAutoRestoreMinutes);
                _logger.LogInformation("The last phone left with the screens dark; they come back at {At} unless a phone returns", _restoreAt);
            }
            else if (listeners > 0 || _settings.DisplayAutoRestoreMinutes == 0)
            {
                _restoreAt = null;
            }

            _listeners = listeners;
            _streaming = streaming;
            _overlay = overlay;
            if (streaming == 0 && _touchpad == 0)
            {
                _localActive = false;
            }

            watch = streaming > 0 || _touchpad > 0;
            UpdateTimer();
        }

        if (_localInput is not null)
        {
            Try("watch input", () =>
            {
                _localInput.SetWatching(watch);
                return true;
            });

            if (releaseNow && Try("let go of input", _localInput.ReleaseSimulated) is { Count: > 0 } released)
            {
                _logger.LogInformation("A phone stopped streaming; let go of {Released}", string.Join(", ", released));
                _commands.LogLocal("automatic", "input.release", "phone stopped streaming: let go of " + string.Join(", ", released));
            }
        }

        _marker?.Update(streaming > 0, overlay > 0, Try("privacy", () => _actions.PrivacyOn));
        Publish();
    }

    private void OnRealInput(object? sender, EventArgs e)
    {
        bool started;
        lock (_lock)
        {
            if (_disposed || (_streaming == 0 && _touchpad == 0) || !_settings.LocalInputWins)
            {
                return;
            }

            _localUntil = _time.GetUtcNow().AddSeconds(_settings.LocalPauseSeconds);
            started = !_localActive;
            _localActive = true;
            UpdateTimer();
        }

        if (!started)
        {
            return;
        }

        _logger.LogInformation("The PC's own mouse or keyboard is in use: phone input paused");
        if (_localInput is not null && Try("let go of input", _localInput.ReleaseSimulated) is { Count: > 0 } released)
        {
            _commands.LogLocal("local input", "input.release", "real mouse/keyboard used: let go of " + string.Join(", ", released));
        }

        Publish();
    }

    /// <summary>Once a second while needed: ends the real-input pause, lets go of stale simulated input, restores the screens.</summary>
    private void OnTick()
    {
        var now = _time.GetUtcNow();
        var publish = false;
        var restore = false;
        var checkHeld = false;
        TimeSpan idle;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            if (_localActive && now >= _localUntil)
            {
                _localActive = false;
                publish = true;
            }

            if (_restoreAt is { } at && now >= at)
            {
                _restoreAt = null;
                restore = _listeners == 0;
                publish = true;
            }

            checkHeld = _streaming > 0;
            idle = TimeSpan.FromSeconds(_settings.IdleReleaseSeconds) + PcReleaseGrace;
            UpdateTimer();
        }

        // A phone that's still streaming but sent nothing for a while: what simulated input holds down is stale (the
        // phone lost the finger-lift). The phone lets go first; this is the PC's own backstop.
        if (checkHeld && _localInput?.SimulatedHeldQuietFor is { } quiet && quiet >= idle
            && Try("let go of input", _localInput.ReleaseSimulated) is { Count: > 0 } released)
        {
            _logger.LogInformation("Simulated input held with nothing sent for {Seconds} s; let go of {Released}", (int)quiet.TotalSeconds, string.Join(", ", released));
            _commands.LogLocal("automatic", "input.release", $"nothing sent for {(int)quiet.TotalSeconds} s: let go of " + string.Join(", ", released));
        }

        if (restore)
        {
            _ = AutoRestoreAsync();
        }

        if (publish)
        {
            Publish();
        }
    }

    private async Task AutoRestoreAsync()
    {
        if (!Try("screens", () => _actions.DisplayDark))
        {
            return;
        }

        int minutes;
        lock (_lock)
        {
            minutes = _settings.DisplayAutoRestoreMinutes;
        }

        var what = await Step("screens", _ => _actions.RestoreDisplayAsync("auto-restore"));
        _commands.LogLocal("automatic", "display.autoRestore", $"no phone for {minutes} min: {what}");
        RaiseNotice($"No phone for {minutes} minutes, so the screens were turned back on ({what}).");
    }

    /// <summary>Runs the 1-second timer only while something needs it. Call with the lock held.</summary>
    private void UpdateTimer()
    {
        var needed = !_disposed && (_streaming > 0 || _localActive || _restoreAt is not null);
        if (needed && _tick is null)
        {
            _tick = _time.CreateTimer(_ => OnTick(), null, TickInterval, TickInterval);
        }
        else if (!needed && _tick is not null)
        {
            _tick.Dispose();
            _tick = null;
        }
    }

    private void SetNotice(string text)
    {
        _settings.Notice = text;
        _settings.NoticeId = _time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
    }

    private void Save()
    {
        try
        {
            _settings.Save(_path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(e, "Couldn't save safety.json");
        }
    }

    private void Publish()
    {
        lock (_publishLock)
        {
            object section;
            lock (_lock)
            {
                var phoneInput = _settings.PhoneInput && !_startup.SafeMode;
                section = new
                {
                    phoneInput,
                    overlayAllowed = phoneInput && _settings.OverlayAllowed,
                    localInputWins = _settings.LocalInputWins,
                    localActive = _localActive,
                    localPauseSeconds = _settings.LocalPauseSeconds,
                    idleReleaseSeconds = _settings.IdleReleaseSeconds,
                    displayAutoRestoreMinutes = _settings.DisplayAutoRestoreMinutes,
                    autoRestoreAt = _restoreAt,
                    safeMode = _startup.SafeMode,
                    safeModeReason = _startup.SafeModeReason,
                    notice = _startup.SafeMode && _settings.Notice is null
                        ? "PocketPC on the PC started in safe mode: phone input and the on-screen controller are off until it's started normally."
                        : _settings.Notice,
                    noticeId = _startup.SafeMode && _settings.Notice is null ? "safe-mode" : _settings.NoticeId,
                    emergencyHotkey = EmergencyHotkey,
                    hotkeyRegistered = _hotkeyRegistered,
                    settingsFolder = _startup.SettingsFolder,
                    resetSupported = _startup.Paths is not null,
                    streaming = _streaming,
                    overlayInUse = _overlay,
                    touchpadOpen = _touchpad,
                    touchpadSupported = _environment.TouchpadSupported,
                    riskyNeedsPasskey = _settings.RiskyNeedsPasskey,
                    elevated = _environment.Elevated,
                    adminMode = _settings.RunAsAdmin,
                    adminModeSupported = _environment.AdminModeSupported,
                    adminModeBlocked = _environment.AdminModeBlocked,
                    gamepadDriver = _environment.GamepadDriver,
                    pending = _confirmations.Pending.Select(p => new
                    {
                        id = p.Id,
                        what = p.What,
                        by = p.By,
                        seconds = Math.Max(0, (int)Math.Ceiling((p.ExpiresAt - _time.GetUtcNow()).TotalSeconds)),
                    }).ToList(),
                };
            }

            _state.Publish(Section, section);
        }
    }

    private void EndTouchpad()
    {
        lock (_lock)
        {
            _touchpad = Math.Max(0, _touchpad - 1);
        }

        OnListenersChanged(this, EventArgs.Empty);
    }

    private void RaiseNotice(string text)
    {
        try
        {
            Notice?.Invoke(this, text);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Notice handler failed");
        }
    }

    private T? Try<T>(string what, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Safety: {What} failed", what);
            return default;
        }
    }

    private async Task<string> Step(string what, Func<CancellationToken, Task<string>> action)
    {
        using var timeout = new CancellationTokenSource(StepTimeout);
        try
        {
            var task = action(timeout.Token);
            var finished = await Task.WhenAny(task, Task.Delay(StepTimeout, CancellationToken.None));
            return finished == task ? await task : what + ": gave up after " + (int)StepTimeout.TotalSeconds + " s";
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Safety: {What} failed", what);
            return what + ": failed (" + e.Message + ")";
        }
    }

    private sealed class TouchpadLease(SafetyController owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.EndTouchpad();
            }
        }
    }
}
