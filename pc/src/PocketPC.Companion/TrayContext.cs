using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PocketPC.Core.Remote.Power;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Companion;

/// <summary>The tray icon and its menu. The app lives here; windows come and go.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly CompanionHost _host;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _startWithWindows;
    private readonly ToolStripMenuItem _privacy;
    private readonly ToolStripMenuItem _privacyTest;
    private readonly ToolStripMenuItem _peek;
    private readonly ToolStripMenuItem _phoneInput;
    private readonly ToolStripMenuItem _overlayAllowed;
    private readonly ToolStripMenuItem _localWins;
    private readonly ToolStripMenuItem _autoRestore;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;
    private readonly SynchronizationContext _ui;
    private MainForm? _main;
    private CountdownForm? _countdown;
    private KeepSettingsForm? _keep;
    private bool _restarting;

    /// <summary>"Screens come back after the phone is gone": the choices offered, in minutes (0 = never).</summary>
    private static readonly int[] AutoRestoreChoices = [15, 30, 60, 120, 240, 480, 1440, 0];

    public TrayContext(CompanionHost host, bool showWindow)
    {
        _host = host;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _startWithWindows = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutoStart())
        {
            Checked = AutoStart.IsEnabled,
        };

        _privacy = new ToolStripMenuItem("Privacy mode", null, (_, _) => TogglePrivacy());
        _privacyTest = new ToolStripMenuItem($"Test privacy mode ({PrivacyTestSeconds} s)", null, (_, _) => TestPrivacy());

        var menu = new ContextMenuStrip();

        // The way out of anything: works the same as Ctrl+Alt+Shift+P, which works even if this menu doesn't.
        var emergency = new ToolStripMenuItem($"Emergency stop ({WindowsEmergencyHotkey.Text})", null, (_, _) =>
            RunInBackground("Emergency stop", () => _host.Safety.EmergencyStopAsync("tray")))
        {
            ToolTipText = "Lets go of everything the phone holds, switches phone input and the on-screen controller off, " +
                "ends the stream, and brings back the screens, the sound and normal power behaviour.",
            Font = new Font(menu.Font, FontStyle.Bold),
        };
        menu.Items.Add(emergency);

        var phoneControl = new ToolStripMenuItem("Phone control");
        _phoneInput = new ToolStripMenuItem("Phone can use the mouse and keyboard", null, (_, _) =>
            ChangeSafety(new SafetyEdit { PhoneInput = !_host.Safety.Settings.PhoneInput }));
        _overlayAllowed = new ToolStripMenuItem("Allow the phone's on-screen controller", null, (_, _) =>
            ChangeSafety(new SafetyEdit { OverlayAllowed = !_host.Safety.Settings.OverlayAllowed }));
        _localWins = new ToolStripMenuItem("My own mouse and keyboard pause the phone", null, (_, _) =>
            ChangeSafety(new SafetyEdit { LocalInputWins = !_host.Safety.Settings.LocalInputWins }));
        _autoRestore = new ToolStripMenuItem("Screens come back when no phone is connected for");
        foreach (var minutes in AutoRestoreChoices)
        {
            var label = minutes switch
            {
                0 => "Never",
                < 60 => $"{minutes} minutes",
                60 => "1 hour",
                _ => $"{minutes / 60} hours",
            };
            _autoRestore.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) =>
                ChangeSafety(new SafetyEdit { DisplayAutoRestoreMinutes = minutes })) { Tag = minutes });
        }

        phoneControl.DropDownItems.AddRange([_phoneInput, _overlayAllowed, _localWins, _autoRestore]);
        menu.Items.Add(phoneControl);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open PocketPC", null, (_, _) => ShowMain());
        menu.Items.Add("Pair new phone…", null, (_, _) => ShowMain().StartPairing());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_privacy);
        menu.Items.Add(_privacyTest);
        var presets = new ToolStripMenuItem("Presets");
        presets.DropDownItems.Add("Away", null, (_, _) => ApplyPreset("away"));
        presets.DropDownItems.Add("Night", null, (_, _) => ApplyPreset("night"));
        presets.DropDownItems.Add("Normal", null, (_, _) => ApplyPreset("normal"));
        menu.Items.Add(presets);
        _peek = new ToolStripMenuItem("Allow Peek (phone sees a screenshot)", null, (_, _) => TogglePeek())
        {
            Checked = _host.Status.PeekAllowed,
        };
        menu.Items.Add(_peek);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open Sunshine web page", null, (_, _) => OpenUrl(_host.Sunshine.WebUi.ToString()));
        menu.Items.Add(_startWithWindows);
        menu.Items.Add("Command log…", null, (_, _) => OpenCommandLog(null, _host));
        menu.Items.Add("Open log folder", null, (_, _) => OpenUrl(_host.Paths.Root));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Reset settings…", null, (_, _) => ResetSettings());
        menu.Items.Add("Restore a settings backup…", null, (_, _) => RestoreBackup());
        menu.Items.Add("Open settings folder", null, (_, _) => OpenUrl(_host.Paths.Root));
        menu.Items.Add(_host.Safety.SafeMode ? "Restart normally (leave safe mode)" : "Restart in safe mode", null, (_, _) =>
            Restart(safeMode: !_host.Safety.SafeMode));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit PocketPC", null, (_, _) => Quit());
        menu.Opening += (_, _) =>
        {
            _startWithWindows.Checked = AutoStart.IsEnabled;
            _privacy.Checked = _host.Privacy.IsOn;
            _privacyTest.Enabled = !_host.Privacy.IsOn;
            var safety = _host.Safety.Settings;
            _phoneInput.Checked = _host.Safety.PhoneInputEffective;
            _phoneInput.Enabled = !_host.Safety.SafeMode;
            _overlayAllowed.Checked = _host.Safety.PhoneInputEffective && safety.OverlayAllowed;
            _overlayAllowed.Enabled = !_host.Safety.SafeMode;
            _localWins.Checked = safety.LocalInputWins;
            foreach (ToolStripMenuItem item in _autoRestore.DropDownItems)
            {
                item.Checked = (int)item.Tag! == safety.DisplayAutoRestoreMinutes;
            }

            emergency.Text = $"Emergency stop ({WindowsEmergencyHotkey.Text}{(_host.EmergencyHotkeyRegistered ? "" : ": hotkey taken by another program")})";
        };

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Get(),
            Text = _host.Safety.SafeMode ? "PocketPC (safe mode)" : "PocketPC",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowMain();

        // Why things are off: a crash, safe mode, a reset or restore at this start; later an emergency stop, the
        // screens coming back by themselves, or a change that wasn't kept.
        if (_host.Safety.StartupNotices.Count > 0)
        {
            var text = string.Join("\n\n", _host.Safety.StartupNotices);
            _tray.ShowBalloonTip(15000, "PocketPC", text, ToolTipIcon.Warning);
            _host.Log.LogInformation("Shown at start: {Notices}", text);
        }

        _host.Safety.Notice += (_, text) => _ui.Post(_ => _tray.ShowBalloonTip(8000, "PocketPC", text, ToolTipIcon.Info), null);
        _host.RestartRequested += (_, _) => _ui.Post(_ => Restart(safeMode: false), null);

        _host.Power.PendingChanged += (_, pending) => _ui.Post(_ => ShowCountdown(pending), null);
        if (_host.Power.Pending is { } waiting)
        {
            ShowCountdown(waiting);
        }

        _host.Server.DevicePaired += (_, device) => _ui.Post(_ =>
            _tray.ShowBalloonTip(4000, "PocketPC", $"Paired with {device.Name}.", ToolTipIcon.Info), null);

        _showEvent = SingleInstance.CreateShowWindowEvent();
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => _ui.Post(_ => ShowMain(), null), null, -1, false);

        if (showWindow)
        {
            ShowMain();
        }
    }

    private const int PrivacyTestSeconds = 15;

    public static void OpenUrl(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    /// <summary>Opens commands.log (every Remote command phones sent) in Notepad.</summary>
    public static void OpenCommandLog(IWin32Window? owner, CompanionHost host)
    {
        var path = host.Remote.Log.FilePath;
        if (!File.Exists(path))
        {
            MessageBox.Show(owner, "No phone has sent a Remote command yet.", "Command log", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _showWait.Unregister(null);
            _showEvent.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _main?.Dispose();
        }

        base.Dispose(disposing);
    }

    private MainForm ShowMain()
    {
        if (_main is null || _main.IsDisposed)
        {
            _main = new MainForm(_host);
        }

        _main.Show();
        if (_main.WindowState == FormWindowState.Minimized)
        {
            _main.WindowState = FormWindowState.Normal;
        }

        _main.Activate();
        return _main;
    }

    private void ToggleAutoStart()
    {
        var enable = !AutoStart.IsEnabled;
        AutoStart.Set(enable);
        _host.Settings.StartWithWindows = enable;
        _host.SaveSettings();
        _startWithWindows.Checked = enable;
        _main?.RefreshAutoStart();
    }

    /// <summary>Privacy mode from the tray. While it's on the screens are dark or covered, so this is mostly for turning it on.</summary>
    private void TogglePrivacy()
    {
        var on = !_host.Privacy.IsOn;
        RunInBackground("Privacy mode", () => _host.Privacy.SetFromPcAsync(on, "tray"));
    }

    /// <summary>Peek is off until switched on here; phones can't switch it on.</summary>
    private void TogglePeek()
    {
        var allowed = !_host.Status.PeekAllowed;
        _host.Status.SetPeekAllowed(allowed, "tray");
        _peek.Checked = allowed;
    }

    /// <summary>Away, Night or Normal from the tray (what each changes is set on the phone).</summary>
    private void ApplyPreset(string preset) =>
        RunInBackground("The preset", () => _host.Presets.ApplyFromPcAsync(preset, "tray"));

    /// <summary>Hides the screens for a few seconds, then restores them: shows what privacy mode does on these monitors.</summary>
    private void TestPrivacy()
    {
        _tray.ShowBalloonTip(4000, "PocketPC", $"Privacy mode test: the screens come back in {PrivacyTestSeconds} seconds (or press {_host.Privacy.ExitHotkey}).", ToolTipIcon.Info);
        RunInBackground("Privacy mode", () => _host.Privacy.TestAsync(TimeSpan.FromSeconds(PrivacyTestSeconds)));
    }

    private void RunInBackground(string what, Func<Task> action) => _ = Task.Run(async () =>
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            _host.Log.LogError(e, "{What} from the tray failed", what);
            _ui.Post(_ => _tray.ShowBalloonTip(4000, "PocketPC", $"{what} failed: " + e.Message, ToolTipIcon.Warning), null);
        }
    });

    /// <summary>Shows the countdown of a power action from the phone (with Cancel), or closes it when it's over.</summary>
    private void ShowCountdown(PendingPower? pending)
    {
        var old = _countdown;
        _countdown = null;
        if (old is { IsDisposed: false })
        {
            old.Close();
        }

        if (pending is null || !ReferenceEquals(_host.Power.Pending, pending))
        {
            return;
        }

        // Cancels only this countdown, never one started after it.
        var form = new CountdownForm(pending, () =>
        {
            if (ReferenceEquals(_host.Power.Pending, pending))
            {
                _host.Power.CancelFromPc();
            }
        });
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_countdown, form))
            {
                _countdown = null;
            }
        };
        _countdown = form;
        form.Show();
    }

    /// <summary>A phone-control change from the tray; a riskier one asks "Keep these settings?" for 15 seconds.</summary>
    private void ChangeSafety(SafetyEdit edit)
    {
        var result = _host.Safety.Change(edit, "tray");
        if (!result.Ok)
        {
            _tray.ShowBalloonTip(5000, "PocketPC", result.Error == "safe_mode"
                ? "PocketPC runs in safe mode: phone input stays off until it's started normally (tray menu → Restart normally)."
                : "That setting couldn't be changed.", ToolTipIcon.Warning);
            return;
        }

        if (result.Confirmation is { } change)
        {
            _keep?.Close();
            _keep = new KeepSettingsForm(_host.Safety, change);
            _keep.FormClosed += (_, _) => _keep = null;
            _keep.Show();
            _keep.Activate();
        }
    }

    private void ResetSettings()
    {
        using var form = new ResetSettingsForm(_host.Paths.Root);
        if (form.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        if (form.ForgetPairing && MessageBox.Show(
                "Every paired phone will be forgotten and must pair again. Continue?", "PocketPC",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
        {
            return;
        }

        var scope = form.Scope;
        var forget = form.ForgetPairing;
        RunInBackground("Resetting settings", () => _host.Safety.ResetAsync(scope, forget, "tray"));
    }

    private void RestoreBackup()
    {
        using var form = new RestoreBackupForm(_host.Backups, _host.Paths.Root);
        if (form.ShowDialog() != DialogResult.OK || form.Selected is not { } backup)
        {
            return;
        }

        RunInBackground("Restoring settings", async () =>
        {
            if (!await _host.Safety.RestoreBackupAsync(backup.Id, "tray"))
            {
                _ui.Post(_ => _tray.ShowBalloonTip(5000, "PocketPC", "That backup is gone; nothing was changed.", ToolTipIcon.Warning), null);
            }
        });
    }

    /// <summary>Starts PocketPC again (in safe mode or normally) and ends this one; the new one waits until this one is gone.</summary>
    private void Restart(bool safeMode)
    {
        if (_restarting)
        {
            return;
        }

        try
        {
            AppRestart.Start(safeMode);
        }
        catch (Exception e)
        {
            _host.Log.LogError(e, "Couldn't restart PocketPC");
            _tray.ShowBalloonTip(5000, "PocketPC", "Couldn't restart PocketPC: " + e.Message, ToolTipIcon.Warning);
            return;
        }

        _restarting = true;
        _keep?.Close();
        _main?.AllowClose();
        _main?.Close();
        ExitThread();
    }

    private void Quit()
    {
        _host.EndPrivacyForQuit();
        _main?.AllowClose();
        _main?.Close();
        ExitThread();
    }
}
