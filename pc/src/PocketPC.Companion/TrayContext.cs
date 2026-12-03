using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PocketPC.Core.Remote.Power;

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
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;
    private readonly SynchronizationContext _ui;
    private MainForm? _main;
    private CountdownForm? _countdown;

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
        menu.Items.Add("Quit PocketPC", null, (_, _) => Quit());
        menu.Opening += (_, _) =>
        {
            _startWithWindows.Checked = AutoStart.IsEnabled;
            _privacy.Checked = _host.Privacy.IsOn;
            _privacyTest.Enabled = !_host.Privacy.IsOn;
        };

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Get(),
            Text = "PocketPC",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowMain();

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

    private void Quit()
    {
        _host.EndPrivacyForQuit();
        _main?.AllowClose();
        _main?.Close();
        ExitThread();
    }
}
