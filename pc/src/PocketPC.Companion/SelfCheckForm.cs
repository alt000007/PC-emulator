using System.Text;
using PocketPC.Core.Remote.Privacy;

namespace PocketPC.Companion;

/// <summary>
/// "Self-check": re-runs every check and shows pass/fail with what was seen and the fix. The checks that change what
/// you see (dimming) or need your eyes (lights) are separate buttons, so nothing surprising happens on "Run".
/// </summary>
internal sealed class SelfCheckForm : Form
{
    private readonly CompanionHost _host;
    private readonly ListView _list = new()
    {
        View = View.Details,
        FullRowSelect = true,
        Dock = DockStyle.Fill,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        ShowItemToolTips = true,
    };

    private readonly Label _summary = new() { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    private readonly Button _run = new() { Text = "Run again", AutoSize = true };
    private readonly Button _brightness = new() { Text = "Test brightness (screen changes)…", AutoSize = true };
    private readonly Button _gamma = new() { Text = "Test dimming (screen goes dark ~2 s)", AutoSize = true };
    private readonly Button _lights = new() { Text = "Test lights…", AutoSize = true };
    private readonly Button _restartGHub = new() { Text = "Restart G HUB", AutoSize = true };
    private readonly Button _copy = new() { Text = "Copy report", AutoSize = true };
    private readonly List<CheckResult> _results = [];
    private bool _busy;

    public SelfCheckForm(CompanionHost host)
    {
        _host = host;
        Text = "PocketPC self-check";
        Icon = AppIcon.Get();
        Size = new Size(1000, 560);
        MinimumSize = new Size(720, 380);
        StartPosition = FormStartPosition.CenterScreen;
        Padding = new Padding(10);

        _list.Columns.Add("Result", 110);
        _list.Columns.Add("Area", 90);
        _list.Columns.Add("Check", 230);
        _list.Columns.Add("What PocketPC saw / what to do", 520);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        buttons.Controls.AddRange([_run, _brightness, _gamma, _lights, _restartGHub, _copy]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_list);
        layout.Controls.Add(_summary);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        _run.Click += async (_, _) => await RunAsync();
        _brightness.Click += (_, _) => RunBrightness();
        _gamma.Click += (_, _) => RunGamma();
        _lights.Click += async (_, _) => await TestLightsAsync();
        _restartGHub.Click += async (_, _) => await RestartGHubAsync();
        _copy.Click += (_, _) => Clipboard.SetText(Report());
        Shown += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        if (!Begin("Checking…"))
        {
            return;
        }

        try
        {
            _results.Clear();
            _list.Items.Clear();
            var progress = new Progress<CheckResult>(Add);
            await new SelfCheck(_host).RunAsync(progress);
        }
        finally
        {
            End();
        }
    }

    /// <summary>
    /// Changes each DDC/CI monitor's brightness for a moment and asks whether you saw it: only your eyes can tell a
    /// monitor that reports the new value but keeps showing the old one (a picture mode locking brightness).
    /// </summary>
    private void RunBrightness()
    {
        if (!Begin("Testing brightness…"))
        {
            return;
        }

        try
        {
            var check = new SelfCheck(_host);
            var results = check.BrightnessTest(
                sawChange: name => MessageBox.Show(this,
                    $"PocketPC just changed the brightness of {name} (darker or brighter).\n\nDid the screen change?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes,
                offerWindowsDimming: name => MessageBox.Show(this,
                    $"Brightness over DDC/CI doesn't work on {name}.\n\nUse Windows dimming for its brightness slider on the phone instead? " +
                    "(It can only darken, as far as Windows allows. You can switch back on the phone.)",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);
            foreach (var result in results)
            {
                Add(result);
            }
        }
        finally
        {
            End();
        }
    }

    private void RunGamma()
    {
        if (!Begin("Testing dimming…"))
        {
            return;
        }

        try
        {
            foreach (var result in new SelfCheck(_host).GammaTest())
            {
                Add(result);
            }
        }
        finally
        {
            End();
        }
    }

    private async Task TestLightsAsync()
    {
        if (_host.Lighting.Holding)
        {
            MessageBox.Show(this, "Privacy mode is keeping the lights off right now; turn it off first.", Text);
            return;
        }

        if (_host.Lighting.Apps.Count == 0)
        {
            foreach (var app in _host.Lighting.Status)
            {
                Add(new CheckResult("Lights", app.Name, CheckOutcome.NeedsSetup, app.Result.Reason ?? app.Result.StateName, app.Result.Fix));
            }

            if (_host.Lighting.Status.Count == 0)
            {
                Add(new CheckResult("Lights", "Lighting apps", CheckOutcome.Unavailable, "Neither SteelSeries GG nor Logitech G HUB is installed."));
            }

            return;
        }

        if (!Begin("Lights off…"))
        {
            return;
        }

        try
        {
            var status = await new SelfCheck(_host).HoldLightsOffAsync(_host.Lighting);
            var sent = status.Where(s => s.Result.Sent).ToList();
            foreach (var app in status.Where(s => !s.Result.Sent))
            {
                Add(new CheckResult("Lights", app.Name, app.Result.State == LightingState.NeedsSetup ? CheckOutcome.NeedsSetup : CheckOutcome.Fail, app.Result.Reason ?? app.Result.StateName, app.Result.Fix));
            }

            if (sent.Count > 0)
            {
                var names = string.Join(" and ", sent.Select(s => s.Name));
                var answer = MessageBox.Show(
                    this,
                    $"PocketPC asked {names} to turn every light off.\n\nAre all of your lights (mouse, keyboard…) off now?",
                    "Test lights",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                foreach (var app in sent)
                {
                    Add(answer == DialogResult.Yes
                        ? new CheckResult("Lights", app.Name, CheckOutcome.Pass, "Off: confirmed by you.")
                        : new CheckResult("Lights", app.Name, CheckOutcome.Fail, "Sent, but you saw the lights stay on. " + app.Result.Reason, app.Result.Fix));
                }
            }
        }
        finally
        {
            await SelfCheck.ReleaseLightsAsync(_host.Lighting);
            End();
        }

        if (_results.LastOrDefault() is { Outcome: CheckOutcome.Fail })
        {
            MessageBox.Show(this, "Your lighting is handed back now; it should look as before within a few seconds.\n\nIf G HUB ignored PocketPC, \"Restart G HUB\" and test again.", "Test lights");
        }
        else
        {
            MessageBox.Show(this, "Your lighting is handed back now. Did it come back exactly as it was? (SteelSeries can take up to 15 s.)", "Test lights");
        }
    }

    private async Task RestartGHubAsync()
    {
        if (MessageBox.Show(this, "Close Logitech G HUB and start it again (the way it starts with Windows)?\nYour G HUB settings aren't touched.", "Restart G HUB", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        if (!Begin("Restarting G HUB…"))
        {
            return;
        }

        try
        {
            var (ok, message) = await _host.Logitech.RestartGHubAsync();
            Add(new CheckResult("Lights", "Restart G HUB", ok ? CheckOutcome.Pass : CheckOutcome.Fail, message));
        }
        finally
        {
            End();
        }
    }

    private bool Begin(string text)
    {
        if (_busy)
        {
            return false;
        }

        _busy = true;
        UseWaitCursor = true;
        foreach (var b in new[] { _run, _gamma, _lights, _restartGHub })
        {
            b.Enabled = false;
        }

        _summary.Text = text;
        return true;
    }

    private void End()
    {
        _busy = false;
        UseWaitCursor = false;
        foreach (var b in new[] { _run, _gamma, _lights, _restartGHub })
        {
            b.Enabled = true;
        }

        var pass = _results.Count(r => r.Outcome == CheckOutcome.Pass);
        var fail = _results.Count(r => r.Outcome == CheckOutcome.Fail);
        var setup = _results.Count(r => r.Outcome == CheckOutcome.NeedsSetup);
        _summary.Text = $"{pass} passed, {fail} failed, {setup} need setup. Hover a line for the fix.";
    }

    private void Add(CheckResult result)
    {
        _results.Add(result);
        var item = new ListViewItem([result.OutcomeText, result.Area, result.Name, result.Fix is null ? result.Detail : result.Detail + "  → " + result.Fix])
        {
            ToolTipText = result.Fix is null ? result.Detail : result.Detail + "\n\nWhat to do: " + result.Fix,
            ForeColor = result.Outcome switch
            {
                CheckOutcome.Pass => Color.DarkGreen,
                CheckOutcome.Fail => Color.Firebrick,
                CheckOutcome.NeedsSetup => Color.DarkOrange,
                _ => SystemColors.WindowText,
            },
        };
        _list.Items.Add(item);
        item.EnsureVisible();
    }

    private string Report()
    {
        var text = new StringBuilder();
        text.AppendLine($"PocketPC self-check, {DateTime.Now:yyyy-MM-dd HH:mm}");
        foreach (var r in _results)
        {
            text.Append('[').Append(r.OutcomeText).Append("] ").Append(r.Area).Append(" / ").Append(r.Name).Append(": ").Append(r.Detail);
            if (r.Fix is not null)
            {
                text.Append(" -> ").Append(r.Fix);
            }

            text.AppendLine();
        }

        return text.ToString();
    }
}
