using PocketPC.Core.Remote.Power;

namespace PocketPC.Companion;

/// <summary>
/// "Shutting down in 8 s (asked by Pixel) – Cancel": shown on the PC, bottom right and on top, while a power action
/// from the phone counts down, so someone at the PC can stop it.
/// </summary>
internal sealed class CountdownForm : Form
{
    private readonly PendingPower _pending;
    private readonly Action _cancel;
    private readonly Label _text;
    private readonly System.Windows.Forms.Timer _tick;

    public CountdownForm(PendingPower pending, Action cancel)
    {
        _pending = pending;
        _cancel = cancel;
        Text = "PocketPC";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        _text = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 11f), Margin = new Padding(0, 0, 0, 8) };
        var button = new Button { Text = "Cancel", AutoSize = true };
        button.Click += (_, _) => Close();
        layout.Controls.Add(_text);
        layout.Controls.Add(button);
        Controls.Add(layout);
        CancelButton = button;

        _tick = new System.Windows.Forms.Timer { Interval = 250 };
        _tick.Tick += (_, _) => UpdateText();
        _tick.Start();
        UpdateText();
    }

    /// <summary>Shown without taking the focus: whatever you're typing or playing keeps the keyboard and mouse.</summary>
    protected override bool ShowWithoutActivation => true;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 800, 600);
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
    }

    /// <summary>
    /// Closing the notice (Cancel, the X or Esc) cancels the action. When PocketPC closes it because the countdown ended
    /// or was cancelled from the phone, the callback finds nothing left to cancel.
    /// </summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cancel();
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
        var left = Math.Max(0, (int)Math.Ceiling((_pending.At - DateTimeOffset.Now).TotalSeconds));
        var what = _pending.Action switch
        {
            PowerAction.Lock => "Locking",
            PowerAction.Sleep => "Going to sleep",
            PowerAction.Restart => "Restarting",
            _ => "Shutting down",
        };
        _text.Text = $"{what} in {left} s (asked by {_pending.By} from the phone).";
    }
}
