using System.Globalization;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Companion;

/// <summary>
/// "Keep these settings?" with a countdown, like Windows after changing the screen resolution. The change is already
/// in effect; if nobody presses Keep within 15 seconds it goes back by itself (the PC does that even if this window
/// is closed or hangs). Closing the window counts as "Undo".
/// </summary>
internal sealed class KeepSettingsForm : Form
{
    private readonly SafetyController _safety;
    private readonly PendingConfirmation _change;
    private readonly Label _text;
    private readonly System.Windows.Forms.Timer _tick;
    private bool _answered;

    public KeepSettingsForm(SafetyController safety, PendingConfirmation change)
    {
        _safety = safety;
        _change = change;
        Text = "PocketPC – Keep these settings?";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        _text = new Label { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 12) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false };
        var keep = new Button { Text = "Keep", AutoSize = true };
        var undo = new Button { Text = "Undo now", AutoSize = true };
        keep.Click += (_, _) =>
        {
            _answered = true;
            _safety.Keep(_change.Id);
            Close();
        };
        undo.Click += (_, _) => Close();
        buttons.Controls.Add(keep);
        buttons.Controls.Add(undo);
        layout.Controls.Add(_text);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = keep;
        CancelButton = undo;

        _tick = new System.Windows.Forms.Timer { Interval = 250 };
        _tick.Tick += (_, _) => UpdateText();
        _tick.Start();
        UpdateText();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_answered)
        {
            _safety.Revert(_change.Id);
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tick.Dispose();
        }

        base.Dispose(disposing);
    }

    private void UpdateText()
    {
        if (_safety.PendingConfirmations.All(p => p.Id != _change.Id))
        {
            _answered = true; // kept or undone elsewhere (the phone, the timer, the emergency stop)
            Close();
            return;
        }

        var left = Math.Max(0, (int)Math.Ceiling((_change.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds));
        _text.Text = $"Changed: {_change.What}.\n\nKeep this? It goes back by itself in {left} s unless you press Keep.";
    }
}

/// <summary>Reset settings: input and controller only, or everything; pairing is kept unless asked.</summary>
internal sealed class ResetSettingsForm : Form
{
    public ResetSettingsForm(string settingsFolder)
    {
        Text = "PocketPC – Reset settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var inputOnly = new RadioButton
        {
            Text = "Input and controller settings only (phone input, on-screen controller, real-input pause, screens' auto-restore)",
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Checked = true,
        };
        var everything = new RadioButton
        {
            Text = "Everything (also privacy mode, sound, power, presets and status settings). PocketPC restarts.",
            AutoSize = true,
            MaximumSize = new Size(460, 0),
        };
        var forget = new CheckBox
        {
            Text = "Also forget every paired phone (they must pair again)",
            AutoSize = true,
            Enabled = false,
            Margin = new Padding(20, 4, 0, 8),
        };
        everything.CheckedChanged += (_, _) =>
        {
            forget.Enabled = everything.Checked;
            if (!everything.Checked)
            {
                forget.Checked = false;
            }
        };
        var note = new Label
        {
            Text = "A backup of the current settings is taken first (tray menu → Restore a settings backup).\n" +
                "Settings folder: " + settingsFolder,
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Margin = new Padding(0, 8, 0, 12),
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false };
        var reset = new Button { Text = "Reset", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(reset);
        buttons.Controls.Add(cancel);
        layout.Controls.AddRange([inputOnly, everything, forget, note, buttons]);
        Controls.Add(layout);
        AcceptButton = reset;
        CancelButton = cancel;
        FormClosing += (_, _) =>
        {
            Scope = everything.Checked ? ResetScope.Everything : ResetScope.Input;
            ForgetPairing = everything.Checked && forget.Checked;
        };
    }

    public ResetScope Scope { get; private set; }

    public bool ForgetPairing { get; private set; }
}

/// <summary>The last few versions of the settings: pick one to go back to (PocketPC restarts).</summary>
internal sealed class RestoreBackupForm : Form
{
    private readonly ListBox _list;
    private readonly IReadOnlyList<SettingsBackup> _backups;

    public RestoreBackupForm(SettingsBackups backups, string settingsFolder)
    {
        _backups = backups.List();
        Text = "PocketPC – Restore a settings backup";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var intro = new Label
        {
            Text = _backups.Count == 0
                ? "There are no backups yet: one is taken each time PocketPC starts with changed settings, and before every reset."
                : "Settings come back as they were; privacy mode, a muted room and keep-awake stay off, and pairing is kept.",
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Margin = new Padding(0, 0, 0, 8),
        };
        _list = new ListBox { Width = 460, Height = 120 };
        foreach (var backup in _backups)
        {
            _list.Items.Add(backup.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                + (string.IsNullOrEmpty(backup.Reason) ? "" : " – " + backup.Reason));
        }

        if (_list.Items.Count > 0)
        {
            _list.SelectedIndex = 0;
        }

        var folder = new Label
        {
            Text = "Settings folder (delete files there by hand to reset them; quit PocketPC first): " + settingsFolder,
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Margin = new Padding(0, 8, 0, 12),
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false };
        var restore = new Button { Text = "Restore and restart", AutoSize = true, DialogResult = DialogResult.OK, Enabled = _backups.Count > 0 };
        var open = new Button { Text = "Open settings folder", AutoSize = true };
        open.Click += (_, _) => TrayContext.OpenUrl(settingsFolder);
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([restore, open, cancel]);
        layout.Controls.AddRange([intro, _list, folder, buttons]);
        Controls.Add(layout);
        CancelButton = cancel;
    }

    /// <summary>The backup picked, when closed with "Restore and restart".</summary>
    public SettingsBackup? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _backups.Count ? _backups[_list.SelectedIndex] : null;
}
