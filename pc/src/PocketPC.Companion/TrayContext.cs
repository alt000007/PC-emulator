using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PocketPC.Core.Remote.Power;
using PocketPC.Core.Remote.Safety;
using PocketPC.Core.Sunshine;

namespace PocketPC.Companion;

/// <summary>The tray icon and its menu. The app lives here; windows come and go.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly CompanionHost _host;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _startWithWindows;
    private readonly ToolStripMenuItem _privacy;
    private readonly ToolStripMenuItem _darkerDimming;
    private readonly ToolStripMenuItem _privacyTest;
    private readonly ToolStripMenuItem _peek;
    private readonly ToolStripMenuItem _phoneInput;
    private readonly ToolStripMenuItem _overlayAllowed;
    private readonly ToolStripMenuItem _localWins;
    private readonly ToolStripMenuItem _autoRestore;
    private readonly ToolStripMenuItem _riskyPasskey;
    private readonly ToolStripMenuItem _runAsAdmin;
    private readonly ToolStripMenuItem _resetPasskey;
    private readonly ToolStripMenuItem _sunshineUpdate;
    private readonly System.Windows.Forms.Timer _sunshineVersionTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    private SunshineVersionCheck? _sunshineVersion;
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
        _darkerDimming = new ToolStripMenuItem("Allow darker Windows dimming…", null, (_, _) => AllowDarkerDimming())
        {
            ToolTipText = "Windows only lets a colour table dim a screen about half way. This lifts that limit " +
                "(GdiIcmGammaRange = 256 in the registry). Windows asks for permission, and it counts after a restart.",
        };
        _privacyTest = new ToolStripMenuItem($"Test privacy mode ({PrivacyTestSeconds} s)", null, (_, _) => TestPrivacy());

        var menu = new ContextMenuStrip();

        // Shown only while the installed Sunshine is older than the minimum (known security holes).
        _sunshineUpdate = new ToolStripMenuItem("⚠ Sunshine needs a security update…", null, (_, _) => ShowSunshineUpdate())
        {
            Visible = false,
            ForeColor = Color.Firebrick,
            Font = new Font(menu.Font, FontStyle.Bold),
        };
        menu.Items.Add(_sunshineUpdate);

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

        _riskyPasskey = new ToolStripMenuItem("Ask for the phone's passkey again for risky actions", null, (_, _) =>
            ChangeSafety(new SafetyEdit { RiskyNeedsPasskey = !_host.Safety.Settings.RiskyNeedsPasskey }))
        {
            ToolTipText = "Shutting down, restarting, Peek, the touchpad and turning phone input on ask for the phone's " +
                "fingerprint, face or screen lock again when the last unlock is more than 2 minutes old.",
        };
        _runAsAdmin = new ToolStripMenuItem("Run PocketPC as administrator…", null, (_, _) => ToggleRunAsAdmin());

        // A lost or replaced passkey is reset here only, never from the phone: the phone then asks for a new one.
        _resetPasskey = new ToolStripMenuItem("Reset a phone's passkey");
        phoneControl.DropDownItems.AddRange([_phoneInput, _overlayAllowed, _localWins, _autoRestore, new ToolStripSeparator(),
            _riskyPasskey, _resetPasskey, _runAsAdmin]);
        menu.Items.Add(phoneControl);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open PocketPC", null, (_, _) => ShowMain());
        menu.Items.Add("Pair new phone…", null, (_, _) => ShowMain().StartPairing());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_privacy);
        menu.Items.Add(_privacyTest);
        menu.Items.Add(_darkerDimming);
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
        menu.Items.Add("Pin a file to the phone's quick launcher…", null, (_, _) => PinFile());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open Sunshine web page", null, (_, _) => OpenUrl(_host.Sunshine.WebUi.ToString()));
        menu.Items.Add(_startWithWindows);
        menu.Items.Add("Command log…", null, (_, _) => OpenCommandLog(null, _host));
        menu.Items.Add("Refused requests log…", null, (_, _) => OpenRefusedLog(null, _host));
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
            var range = WindowsGammaRange.Read();
            _darkerDimming.Checked = range >= WindowsGammaRange.FullRange;
            _darkerDimming.Text = range < WindowsGammaRange.FullRange || range is null
                ? "Allow darker Windows dimming…"
                : _host.GammaRange.RestartNeeded ? "Darker Windows dimming allowed (counts after a restart)" : "Darker Windows dimming allowed";
            _darkerDimming.Enabled = range is null or < WindowsGammaRange.FullRange;
            _privacyTest.Enabled = !_host.Privacy.IsOn;
            var safety = _host.Safety.Settings;
            _phoneInput.Checked = _host.Safety.PhoneInputEffective;
            _phoneInput.Enabled = !_host.Safety.SafeMode;
            _overlayAllowed.Checked = _host.Safety.PhoneInputEffective && safety.OverlayAllowed;
            _overlayAllowed.Enabled = !_host.Safety.SafeMode;
            _localWins.Checked = safety.LocalInputWins;
            _riskyPasskey.Checked = safety.RiskyNeedsPasskey;
            _runAsAdmin.Checked = safety.RunAsAdmin;
            _runAsAdmin.Text = _host.Elevated ? "Run PocketPC as administrator (running as administrator now)…" : "Run PocketPC as administrator…";
            FillPasskeyMenu();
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
        var startNotices = _host.Safety.StartupNotices.ToList();
        if (_host.Options.Notice is { } startNotice)
        {
            startNotices.Add(startNotice);
        }

        if (startNotices.Count > 0)
        {
            var text = string.Join("\n\n", startNotices);
            _tray.ShowBalloonTip(15000, "PocketPC", text, ToolTipIcon.Warning);
            _host.Log.LogInformation("Shown at start: {Notices}", text);
        }

        _host.Safety.Notice += (_, text) => _ui.Post(_ => _tray.ShowBalloonTip(8000, "PocketPC", text, ToolTipIcon.Info), null);
        _host.RestartRequested += (_, _) => _ui.Post(_ => Restart(safeMode: false), null);
        _host.ElevationRequested += (_, _) => _ui.Post(_ => RestartElevated(), null);

        _host.Power.PendingChanged += (_, pending) => _ui.Post(_ => ShowCountdown(pending), null);
        if (_host.Power.Pending is { } waiting)
        {
            ShowCountdown(waiting);
        }

        _host.Server.DevicePaired += (_, device) => _ui.Post(_ =>
            _tray.ShowBalloonTip(4000, "PocketPC", $"Paired with {device.Name}.", ToolTipIcon.Info), null);

        // Sunshine's version: a few seconds after start (its service may still be starting), then every 6 hours.
        _sunshineVersionTimer.Tick += async (_, _) => await CheckSunshineVersionAsync();
        _sunshineVersionTimer.Start();
        _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => _ui.Post(async _ => await CheckSunshineVersionAsync(), null), TaskScheduler.Default);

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

    /// <summary>
    /// Opens refused.log: requests turned away before reaching a command (unpaired devices, no session, no fresh
    /// unlock), at most one line per address every 10 seconds, kept apart so they can't push commands.log out.
    /// </summary>
    public static void OpenRefusedLog(IWin32Window? owner, CompanionHost host)
    {
        var path = host.Remote.RefusedLog.FilePath;
        if (!File.Exists(path))
        {
            MessageBox.Show(owner, "No request has been refused yet.", "Refused requests", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
    }

    /// <summary>
    /// Warns (balloon, the tray item, companion.log) when Sunshine is older than <see cref="SunshineVersionPolicy.Minimum"/>.
    /// The balloon is shown once per start, and again only if Sunshine was fine in between.
    /// </summary>
    private async Task CheckSunshineVersionAsync()
    {
        SunshineVersionCheck check;
        try
        {
            _host.Sunshine.Reload();
            if (_host.Sunshine.Installation is null)
            {
                return;
            }

            check = await _host.Sunshine.CheckVersionAsync();
        }
        catch (Exception e)
        {
            _host.Log.LogWarning(e, "Checking Sunshine's version failed");
            return;
        }

        var warnedBefore = _sunshineVersion?.TooOld == true;
        _sunshineVersion = check;
        _sunshineUpdate.Visible = check.TooOld;
        if (!check.TooOld)
        {
            return;
        }

        _host.Log.LogWarning("{Message}", check.Message);
        if (!warnedBefore)
        {
            _tray.ShowBalloonTip(20000, "PocketPC: update Sunshine", check.Message, ToolTipIcon.Warning);
        }
    }

    private void ShowSunshineUpdate()
    {
        var message = (_sunshineVersion?.Message ?? SunshineVersionPolicy.Check(null).Message) +
            "\n\nOpen Sunshine's download page now?";
        if (MessageBox.Show(message, "PocketPC: update Sunshine", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
        {
            OpenUrl(SunshineVersionPolicy.DownloadPage);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sunshineVersionTimer.Dispose();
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

    private void FillPasskeyMenu()
    {
        _resetPasskey.DropDownItems.Clear();
        foreach (var device in _host.Devices.All)
        {
            var label = device.Name + (device.PasskeyPublicKey is null ? " (no passkey yet)" : "");
            var id = device.Id;
            var name = device.Name;
            _resetPasskey.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => ResetPasskey(id, name))
            {
                Enabled = device.PasskeyPublicKey is not null,
            });
        }

        if (_resetPasskey.DropDownItems.Count == 0)
        {
            _resetPasskey.DropDownItems.Add(new ToolStripMenuItem("No paired phones") { Enabled = false });
        }
    }

    private void ResetPasskey(string deviceId, string name)
    {
        if (MessageBox.Show(
                $"Reset the passkey of \"{name}\"?\n\nThe phone is locked out of PocketPC right away. It stays paired: the next " +
                "time the app opens, it asks its owner to set up a new passkey with the phone's fingerprint, face or screen lock.",
                "Reset passkey", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        var done = _host.ResetPasskey(deviceId);
        _tray.ShowBalloonTip(4000, "PocketPC", done ? $"The passkey of {name} was reset." : $"{name} isn't paired any more.", ToolTipIcon.Info);
    }

    /// <summary>
    /// Off by default. On: PocketPC asks Windows to run it as administrator (a UAC prompt here at every start), so the
    /// touchpad also reaches administrator windows. The trade-off is explained before anything changes.
    /// </summary>
    private void AllowDarkerDimming()
    {
        var answer = MessageBox.Show(
            "Windows only lets a colour table dim a screen about half way; darker tables are refused without a word. " +
            "PocketPC can lift that limit (the registry value GdiIcmGammaRange = 256, the same one f.lux uses), so the " +
            "brightness slider goes down to 20 % on screens without DDC/CI.\n\n" +
            "Windows asks for permission (administrator), and it counts after the next restart. Only colour-table dimming " +
            "changes: with Windows HDR on, PocketPC uses Windows' SDR content brightness instead, which has no such limit.\n\n" +
            "To undo it: run \"PocketPC.exe --default-dimming-limit\" as administrator (README \"Brightness\").\n\n" +
            "Allow darker Windows dimming now?",
            "Allow darker Windows dimming",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            return;
        }

        RunInBackground("Allow darker dimming", async () =>
        {
            var reply = await _host.Display.AllowDarkerDimmingAsync();
            _ui.Post(_ => _tray.ShowBalloonTip(6000, "PocketPC", reply.Error is null
                ? "Darker Windows dimming is allowed. It counts after you restart Windows."
                : "Nothing changed: Windows' permission prompt was declined.", reply.Error is null ? ToolTipIcon.Info : ToolTipIcon.Warning), null);
        });
    }

    private void ToggleRunAsAdmin()
    {
        if (_host.Safety.Settings.RunAsAdmin)
        {
            _host.SetRunAsAdmin(false);
            _tray.ShowBalloonTip(6000, "PocketPC", _host.Elevated
                ? "\"Run as administrator\" is off. PocketPC stays administrator until you quit it and start it again."
                : "\"Run as administrator\" is off.", ToolTipIcon.Info);
            return;
        }

        if (!WindowsInstallLocation.Current.AdminAllowed)
        {
            MessageBox.Show(WindowsInstallLocation.Current.Message, "Run PocketPC as administrator", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var answer = MessageBox.Show(
            "Windows doesn't let normal programs send mouse and keyboard input into windows that run as administrator " +
            "(Task Manager, installers, some games and tools). Running PocketPC as administrator lets the phone's touchpad " +
            "reach them too.\n\n" +
            "The trade-off: PocketPC gets full control of this PC. A bug in PocketPC, or someone who has your unlocked, paired " +
            "phone, could then do more than now, such as changing system settings through those windows. Windows also asks " +
            "you (a UAC prompt) every time PocketPC starts.\n\n" +
            "Neither mode reaches the UAC prompts themselves or the lock screen: Windows keeps those for the real mouse and " +
            "keyboard. Streaming with the on-screen controller isn't affected either way (Sunshine runs as a service).\n\n" +
            "Run PocketPC as administrator now?",
            "Run PocketPC as administrator",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            return;
        }

        _host.SetRunAsAdmin(true);
        if (!_host.Elevated)
        {
            RestartElevated();
        }
    }

    /// <summary>Starts PocketPC again as administrator once the UAC prompt is answered; keeps running as is if it's declined.</summary>
    private void RestartElevated()
    {
        if (_restarting || _host.Elevated)
        {
            return;
        }

        _restarting = true;
        _ = Task.Run(() =>
        {
            bool started;
            try
            {
                started = AppRestart.Start(safeMode: false, elevate: true);
            }
            catch (Exception e)
            {
                _host.Log.LogError(e, "Couldn't restart PocketPC as administrator");
                started = false;
            }

            _ui.Post(_ =>
            {
                if (!started)
                {
                    _restarting = false;
                    _host.Remote.Commands.LogLocal("tray", "input.adminMode", "Windows' administrator prompt was declined; running as a normal user");
                    _tray.ShowBalloonTip(6000, "PocketPC", "Windows' administrator prompt was declined: PocketPC keeps running as a normal user.", ToolTipIcon.Info);
                    return;
                }

                _keep?.Close();
                _main?.AllowClose();
                _main?.Close();
                ExitThread();
            }, null);
        });
    }

    /// <summary>Pins a file or program chosen here, so nobody has to type its path on the phone.</summary>
    private void PinFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Pin a file or program to the phone's quick launcher",
            CheckFileExists = true,
            DereferenceLinks = true,
        };
        if (dialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        if (_host.Desktop.PinFile(dialog.FileName) is not { } item)
        {
            MessageBox.Show(
                "This file can't be pinned. It has to be on one of this PC's own drives (not a network folder), and the launcher holds up to "
                    + PocketPC.Core.Remote.Desktop.LauncherStore.MaxItems + " items.",
                "PocketPC", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _tray.ShowBalloonTip(4000, "PocketPC", $"\"{item.Name}\" is in the phone's quick launcher now.", ToolTipIcon.Info);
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
