using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Sound;
using PocketPC.Core.Remote.Status;
using PocketPC.Core.Sunshine;

namespace PocketPC.Companion;

/// <summary>Pass/fail of one self-check item.</summary>
internal enum CheckOutcome
{
    Pass,
    Fail,
    NeedsSetup,
    Unavailable,

    /// <summary>Only you can tell (lights) or nothing to judge right now.</summary>
    Info,
}

/// <summary>One line of the self-check: what was checked, the outcome, what was seen and the fix when there is one.</summary>
internal sealed record CheckResult(string Area, string Name, CheckOutcome Outcome, string Detail, string? Fix = null)
{
    public string OutcomeText => Outcome switch
    {
        CheckOutcome.Pass => "PASS",
        CheckOutcome.Fail => "FAIL",
        CheckOutcome.NeedsSetup => "NEEDS SETUP",
        CheckOutcome.Unavailable => "UNAVAILABLE",
        _ => "INFO",
    };
}

/// <summary>
/// Re-runs every check from the hardware test and says pass/fail for each, with what it saw. "Verify, never assume":
/// a check passes only on a read-back (the volume control answered, Windows accepted the keep-awake request, the
/// colour table reads back as written…). Lights can't be read back by any lighting SDK, so they are only "sent"
/// until you confirm them (<see cref="HoldLightsOffAsync"/>).
/// <para>
/// Changes nothing permanently: keep-awake is switched on and back off (unless it was already on), the screen is
/// dimmed for about two seconds and its exact colour table put back, volumes are written back unchanged.
/// </para>
/// </summary>
internal sealed class SelfCheck
{
    private static readonly string[] Browsers = ["opera.exe", "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "vivaldi.exe", "opera_gx.exe", "iexplore.exe"];
    private static readonly string[] NotGames =
    [
        "obs64.exe", "obs32.exe", "obs.exe", "discord.exe", "spotify.exe", "system", "steamwebhelper.exe", "steam.exe",
        "obs-browser-page.exe", "clannect.exe", "explorer.exe", "audiodg.exe", "teams.exe", "ms-teams.exe", "zoom.exe",
        "slack.exe", "whatsapp.exe", "telegram.exe", "vlc.exe", "foobar2000.exe", "msedgewebview2.exe", "pocketpc.exe",
    ];

    private readonly CompanionHost? _host;

    public SelfCheck(CompanionHost? host) => _host = host;

    /// <summary>Everything that needs no window and no answer from you.</summary>
    public async Task<List<CheckResult>> RunAsync(IProgress<CheckResult>? progress = null, CancellationToken cancellation = default)
    {
        var results = new List<CheckResult>();
        void Add(CheckResult r)
        {
            results.Add(r);
            progress?.Report(r);
        }

        await Task.Run(() => Safe("Sound", () => Sound(Add), Add), cancellation).ConfigureAwait(false);
        await Task.Run(() => Safe("Keep awake", () => KeepAwake(Add), Add), cancellation).ConfigureAwait(false);
        await Task.Run(() => Safe("Status", () => Status(Add), Add), cancellation).ConfigureAwait(false);
        await Task.Run(() => Safe("Lights", () => Lights(Add), Add), cancellation).ConfigureAwait(false);
        await Task.Run(() => Safe("Monitors", () => Monitors(Add), Add), cancellation).ConfigureAwait(false);
        Safe("Memory", () => Memory(Add), Add);
        Safe("Safety", () => Safety(Add), Add);
        try
        {
            Add(await SunshineVersionAsync(cancellation).ConfigureAwait(false));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Add(new CheckResult("Sunshine", "Version", CheckOutcome.Fail, "The check itself failed: " + e.Message));
        }

        return results;
    }

    // ---- Sunshine ----

    /// <summary>
    /// Sunshine must be <see cref="SunshineVersionPolicy.MinimumText"/> or newer: older versions let an unpaired device
    /// start a stream and send input, and let a disabled phone back in.
    /// </summary>
    private async Task<CheckResult> SunshineVersionAsync(CancellationToken cancellation)
    {
        SunshineVersionCheck check;
        if (_host is not null)
        {
            if (_host.Sunshine.Installation is null)
            {
                return new CheckResult("Sunshine", "Version", CheckOutcome.NeedsSetup, "Sunshine isn't installed.",
                    "Run install-pc.ps1, or install Sunshine " + SunshineVersionPolicy.MinimumText + " or newer from " + SunshineVersionPolicy.DownloadPage + ".");
            }

            check = await _host.Sunshine.CheckVersionAsync(cancellation).ConfigureAwait(false);
        }
        else
        {
            var installation = SunshineInstallation.Detect(SunshineInstallation.DefaultWindowsCandidates());
            if (installation is null)
            {
                return new CheckResult("Sunshine", "Version", CheckOutcome.NeedsSetup, "Sunshine isn't installed.",
                    "Run install-pc.ps1, or install Sunshine " + SunshineVersionPolicy.MinimumText + " or newer from " + SunshineVersionPolicy.DownloadPage + ".");
            }

            check = SunshineVersionPolicy.Check(SunshineInstalledVersion.Read(installation));
        }

        return check.State switch
        {
            SunshineVersionState.Ok => new CheckResult("Sunshine", "Version", CheckOutcome.Pass, check.Message),
            SunshineVersionState.TooOld => new CheckResult("Sunshine", "Version", CheckOutcome.Fail, check.Message,
                "Run install-pc.ps1 again (it updates Sunshine with winget), or download Sunshine from " + SunshineVersionPolicy.DownloadPage + "."),
            _ => new CheckResult("Sunshine", "Version", CheckOutcome.Info, check.Message),
        };
    }

    // ---- Safety ----

    /// <summary>The ways out: the emergency hotkey, safe mode, and what the phone may do.</summary>
    private void Safety(Action<CheckResult> add)
    {
        if (_host is null)
        {
            return;
        }

        add(_host.EmergencyHotkeyRegistered
            ? new CheckResult("Safety", "Emergency hotkey", CheckOutcome.Pass,
                $"{WindowsEmergencyHotkey.Text} is ready: it lets go of everything, switches phone input off and brings back the screens and sound.")
            : new CheckResult("Safety", "Emergency hotkey", CheckOutcome.Fail,
                $"Another program uses {WindowsEmergencyHotkey.Text}; PocketPC tries again every 30 seconds.",
                "Close or reconfigure the program that uses it. Until then, use Emergency stop in the tray menu."));
        var location = WindowsInstallLocation.Current;
        add(location.AdminAllowed
            ? new CheckResult("Safety", "Install location", CheckOutcome.Pass, location.Message)
            : new CheckResult("Safety", "Install location", _host.Safety.Settings.RunAsAdmin || _host.Elevated ? CheckOutcome.Fail : CheckOutcome.Info,
                location.Message, "Run install-pc.ps1 as administrator: it moves PocketPC to " + PocketPC.Core.Security.InstallLocationPolicy.SuggestedFolder + "."));
        var safety = _host.Safety;
        add(new CheckResult("Safety", "Phone input", CheckOutcome.Info, safety.SafeMode
            ? "Safe mode: phone input and the on-screen controller are off. Tray menu → Restart normally."
            : $"Phone input {(safety.PhoneInputEffective ? "on" : "off")}, on-screen controller {(safety.Settings.OverlayAllowed ? "allowed" : "off")}, " +
                $"your own mouse and keyboard {(safety.Settings.LocalInputWins ? "pause the phone" : "don't pause the phone")}."));
    }

    // ---- Sound ----

    private void Sound(Action<CheckResult> add)
    {
        var own = _host is null ? new WindowsSoundBackend() : null;
        try
        {
            var backend = _host?.SoundBackend ?? own!;
            var outputs = backend.Outputs();
            if (backend.InitError is { } error)
            {
                add(new CheckResult("Sound", "Windows sound", CheckOutcome.Fail, "Core Audio isn't available: " + error, "Make sure the Windows Audio service is running."));
                return;
            }

            var sessions = backend.Sessions();
            var apps = sessions.Where(s => !s.IsSystemSounds)
                .GroupBy(s => s.AppId ?? s.AppName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Id = g.Key,
                    Name = g.First().AppName,
                    Playing = g.Any(s => s.Playing),
                    Outputs = g.Select(s => outputs.FirstOrDefault(o => o.Id == s.OutputId)?.Name ?? "?").Distinct().ToList(),
                    First = g.First(),
                })
                .OrderByDescending(a => a.Playing).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (apps.Count == 0)
            {
                add(new CheckResult("Sound", "Per-app list", CheckOutcome.Info,
                    $"No app has a sound session right now ({outputs.Count} outputs checked).", "Play something (browser, Discord, OBS, a game) and run the check again."));
            }
            else
            {
                var outputsUsed = apps.SelectMany(a => a.Outputs).Distinct().Count();
                add(new CheckResult("Sound", "Per-app list", CheckOutcome.Pass,
                    $"{apps.Count} apps on {outputsUsed} outputs: " + string.Join("; ", apps.Select(a => $"{a.Name}{(a.Playing ? " (playing)" : "")} on {string.Join(", ", a.Outputs)}"))));

                // Volume control really answers: write the current value back, unchanged.
                var probe = apps[0].First;
                var ok = backend.SetSessionVolume(probe.Id, probe.Volume) && backend.SetSessionMute(probe.Id, probe.Muted);
                add(new CheckResult("Sound", "App volume control", ok ? CheckOutcome.Pass : CheckOutcome.Fail,
                    ok ? $"{probe.AppName}: volume and mute written back unchanged." : $"Windows refused to change {probe.AppName}'s volume."));
            }

            bool Has(Func<string, bool> match) => apps.Any(a => match(a.Id));
            var game = apps.FirstOrDefault(a => a.Id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !NotGames.Contains(a.Id, StringComparer.OrdinalIgnoreCase) && !Browsers.Contains(a.Id, StringComparer.OrdinalIgnoreCase));
            var expected = new[]
            {
                ("OBS", Has(id => id.StartsWith("obs", StringComparison.OrdinalIgnoreCase) && id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))),
                ("a browser", Has(id => Browsers.Contains(id, StringComparer.OrdinalIgnoreCase))),
                ("Discord", Has(id => id.Equals("discord.exe", StringComparison.OrdinalIgnoreCase))),
                (game is null ? "a game" : $"a game? ({game.Name})", game is not null),
            };
            var missing = expected.Where(e => !e.Item2).Select(e => e.Item1).ToList();
            add(new CheckResult("Sound", "OBS, browser, Discord, game", missing.Count == 0 ? CheckOutcome.Pass : CheckOutcome.Info,
                "Listed: " + string.Join(", ", expected.Select(e => (e.Item2 ? "yes " : "no ") + e.Item1)),
                missing.Count == 0 ? null : $"Not in the list right now: {string.Join(", ", missing)}. An app only appears once it has opened sound (start playing something in it)."));
        }
        finally
        {
            own?.Dispose();
        }
    }

    // ---- Keep awake ----

    private void KeepAwake(Action<CheckResult> add)
    {
        var own = _host is null ? new WindowsPowerBackend() : null;
        try
        {
            var power = _host?.PowerBackend ?? own!;
            var before = power.KeepAwake;
            if (before.Requested)
            {
                add(new CheckResult("Keep awake", "Windows accepted the request", before.Active ? CheckOutcome.Pass : CheckOutcome.Fail,
                    before.Active ? "Keep awake is on and Windows holds PocketPC's request." : before.Problem ?? "Windows doesn't hold the request."));
            }
            else
            {
                power.SetKeepAwake(true);
                var on = power.KeepAwake;
                power.SetKeepAwake(false);
                var off = power.KeepAwake;
                var ok = on.Active && !off.Active;
                add(new CheckResult("Keep awake", "On and off without administrator", ok ? CheckOutcome.Pass : CheckOutcome.Fail,
                    ok ? "Windows accepted PocketPC's keep-awake request and released it again (checked on PocketPC's own request handle)."
                       : $"on: {on.Active} ({on.Problem ?? "-"}), off: {!off.Active} ({off.Problem ?? "-"})"));
            }

            var (exit, output) = PowerRequests();
            add(exit == 0
                ? new CheckResult("Keep awake", "Optional: powercfg /requests", CheckOutcome.Info, "powercfg ran (administrator): " + (output.Contains("PocketPC", StringComparison.Ordinal) ? "lists PocketPC." : "PocketPC's request isn't listed right now (it's only there while keep awake or privacy mode is on)."))
                : new CheckResult("Keep awake", "Optional: powercfg /requests", CheckOutcome.Info, "Skipped: powercfg /requests needs an administrator (not needed for the check above)."));
        }
        finally
        {
            own?.Dispose();
        }
    }

    /// <summary><c>powercfg /requests</c>: exit code and output (it exits 1 without administrator rights).</summary>
    internal static (int Exit, string Output) PowerRequests()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("powercfg", "/requests")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return (-1, "");
            }

            var stderr = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10000);
            return (process.HasExited ? process.ExitCode : -1, output + stderr.GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, e.Message);
        }
    }

    // ---- Status readings ----

    private static void Status(Action<CheckResult> add)
    {
        using var sampler = new WindowsStatusSampler();
        sampler.Start();
        sampler.Sample();
        Thread.Sleep(1500);
        var sample = sampler.Sample();
        sampler.Stop();

        Metric(add, "CPU load", sample.Cpu, "%", StatusSample.CpuKey, sample.Notes, null);
        Metric(add, "CPU temperature", sample.CpuTemp, "°C", StatusSample.CpuTempKey, sample.Notes, sample.CpuTempSource);
        Metric(add, "GPU load", sample.Gpu, "%", StatusSample.GpuKey, sample.Notes, Join(sample.GpuSource, sample.GpuName));
        Metric(add, "GPU memory", sample.GpuMemoryUsedMb, sample.GpuMemoryTotalMb is { } t ? $" MB of {t} MB" : " MB", StatusSample.GpuMemoryKey, sample.Notes, sample.GpuSource);
        Metric(add, "GPU temperature", sample.GpuTemp, "°C", StatusSample.GpuTempKey, sample.Notes, "graphics driver");
    }

    private static string? Join(string? a, string? b) => a is null ? b : b is null ? a : $"{a}, {b}";

    private static void Metric(Action<CheckResult> add, string name, double? value, string unit, string key, IReadOnlyDictionary<string, MetricNote>? notes, string? source)
    {
        if (value is { } v)
        {
            add(new CheckResult("Status", name, CheckOutcome.Pass,
                string.Create(CultureInfo.CurrentCulture, $"{Math.Round(v, 1)}{(unit.StartsWith(' ') ? unit : " " + unit)}") + (source is null ? "" : $" ({source})")));
            return;
        }

        if (notes is not null && notes.TryGetValue(key, out var note))
        {
            add(new CheckResult("Status", name, note.State == MetricNote.NeedsSetupState ? CheckOutcome.NeedsSetup : CheckOutcome.Unavailable, note.Reason, note.Fix));
            return;
        }

        add(new CheckResult("Status", name, CheckOutcome.Fail, "No value and no reason given (this is a PocketPC bug: please report it)."));
    }

    private static void Metric(Action<CheckResult> add, string name, long? value, string unit, string key, IReadOnlyDictionary<string, MetricNote>? notes, string? source) =>
        Metric(add, name, value is { } v ? (double?)v : null, unit, key, notes, source); // (double?): else it calls itself

    // ---- Lights ----

    private void Lights(Action<CheckResult> add)
    {
        if (_host is null)
        {
            using var gameSense = new GameSenseLighting(deviceConnected: () => UsbDevices.AnyFrom(UsbDevices.SteelSeries));
            using var logitech = new WindowsLogitechLighting();
            using var lighting = new RoomLighting([gameSense, logitech]);
            LightsFrom(WithHolder(lighting.Status), add);
            return;
        }

        LightsFrom(WithHolder(_host.Lighting.Status), add);
    }

    /// <summary>
    /// A G HUB that's "ready" is asked (read-only) whether another app has the Logitech lights: G HUB would ignore
    /// PocketPC's "off" then (measured: Opera GX's GX Lights kept them), so that's "needs setup", naming the app.
    /// </summary>
    private static List<LightingAppStatus> WithHolder(IReadOnlyList<LightingAppStatus> status) =>
        status.Select(s => s.Result.State == LightingState.Ready && s.Name == "Logitech G HUB" && WindowsLogitechLighting.HeldByAnotherApp() is { } held
            ? s with { Result = held }
            : s).ToList();

    private static void LightsFrom(IReadOnlyList<LightingAppStatus> status, Action<CheckResult> add)
    {
        if (status.Count == 0)
        {
            add(new CheckResult("Lights", "Lighting apps", CheckOutcome.Unavailable, "Neither SteelSeries GG nor Logitech G HUB is installed."));
            return;
        }

        foreach (var app in status)
        {
            var r = app.Result;
            var outcome = r.State switch
            {
                LightingState.Confirmed => CheckOutcome.Pass,
                LightingState.SentNotConfirmed or LightingState.Ready => CheckOutcome.Info,
                LightingState.NeedsSetup => CheckOutcome.NeedsSetup,
                LightingState.Unavailable => CheckOutcome.Unavailable,
                _ => CheckOutcome.Fail,
            };
            var detail = r.State switch
            {
                LightingState.Ready => "Ready. Only you can see whether lights go off: use \"Test lights…\".",
                LightingState.SentNotConfirmed => "Sent, not confirmed. " + r.Reason,
                _ => r.Reason ?? r.StateName,
            };
            add(new CheckResult("Lights", app.Name, outcome, detail, r.Fix));
        }
    }

    /// <summary>Switches the lights off (as privacy mode does) and returns each app's answer; call <see cref="ReleaseLightsAsync"/> after asking you.</summary>
    public async Task<IReadOnlyList<LightingAppStatus>> HoldLightsOffAsync(RoomLighting lighting)
    {
        await lighting.HoldOffAsync().ConfigureAwait(false);
        return lighting.Status;
    }

    public static Task ReleaseLightsAsync(RoomLighting lighting) => lighting.ReleaseAsync();

    // ---- Monitors and dimming ----

    private void Monitors(Action<CheckResult> add)
    {
        IReadOnlyList<MonitorScan> monitors;
        if (_host is not null)
        {
            monitors = _host.Display.Monitors;
        }
        else
        {
            using var display = new WindowsDisplayBackend();
            monitors = display.Scan();
        }

        if (monitors.Count == 0)
        {
            add(new CheckResult("Monitors", "Monitors", CheckOutcome.Fail, "Windows didn't list any monitor."));
            return;
        }

        var colorMode = _host?.ColorMode ?? new WindowsColorMode();
        var range = WindowsGammaRange.Read();
        add(new CheckResult("Monitors", "Colour-table dimming limit", CheckOutcome.Info,
            range >= WindowsGammaRange.FullRange
                ? "Lifted (GdiIcmGammaRange = " + range.Value.ToString(CultureInfo.InvariantCulture) + ")"
                    + (_host?.GammaRange.RestartNeeded == true ? "; counts after the next restart." : ".")
                : "Windows' default: a colour table may dim a screen only about half way (darker ones are refused without a word).",
            range >= WindowsGammaRange.FullRange ? null : "Tray menu → \"Allow darker Windows dimming…\" (Windows asks for permission; counts after a restart)."));

        foreach (var m in monitors)
        {
            var name = $"{m.Name}{(m.Connection is null ? "" : " (" + m.Connection + ")")}";
            if (!string.IsNullOrEmpty(m.GdiDevice))
            {
                var mode = colorMode.Read(m.GdiDevice);
                add(new CheckResult("Monitors", name + ": colour mode", mode is null ? CheckOutcome.Unavailable : CheckOutcome.Info, mode switch
                {
                    null => "Windows didn't report this display's colour mode.",
                    { HdrOn: true } => "Windows HDR is on" + (mode.SdrWhiteNits is { } nits ? $", SDR content brightness {nits} nits" : "")
                        + (mode.BitsPerChannel is { } bits ? $", {bits}-bit" : "")
                        + ". Windows ignores colour tables in HDR, so Windows dimming lowers the SDR content brightness instead.",
                    { WideColorOn: true } => "Wide colour (automatic colour management) is on; colour tables still work.",
                    { HdrSupported: true } => "SDR. Windows HDR is available (Settings → Display → HDR); Windows dimming uses the colour table.",
                    _ => "SDR (this display doesn't offer HDR); Windows dimming uses the colour table.",
                }));
            }

            add(m.Ddc
                ? new CheckResult("Monitors", name + ": DDC/CI", CheckOutcome.Pass, $"Answers DDC/CI (brightness {m.Brightness?.Current.ToString(CultureInfo.InvariantCulture) ?? "?"}).")
                : new CheckResult("Monitors", name + ": DDC/CI", CheckOutcome.Info, $"No DDC/CI answer ({m.NoDdcReason ?? "unknown"}). PocketPC retries after 5 s, 15 s, 1 min and 5 min; gamma dimming works without it."));

            if (_host is not null)
            {
                var via = _host.Display.BrightnessVia(m.Id);
                add(new CheckResult("Monitors", name + ": brightness slider", via is null ? CheckOutcome.Unavailable : CheckOutcome.Info,
                    via switch
                    {
                        BrightnessMethod.Monitor => "Changes the monitor's own brightness (DDC/CI). \"Test brightness\" checks it really does.",
                        BrightnessMethod.Windows => string.Create(CultureInfo.InvariantCulture,
                            $"Windows dimming ({(!string.IsNullOrEmpty(m.GdiDevice) && colorMode.Read(m.GdiDevice) is { HdrOn: true } ? "SDR content brightness, HDR is on" : "the colour table")}), now at {Math.Round(_host.Display.WindowsDimming(m.Id) * 100)}%."),
                        _ => "No brightness control: no DDC/CI, and Windows can't dim this display.",
                    }));

                var method = _host.Privacy.Resolve(m);
                add(new CheckResult("Monitors", name + ": privacy method", method == PrivacyMethod.None ? CheckOutcome.Fail : CheckOutcome.Info,
                    "Privacy mode would use: " + PrivacyController.MethodName(method) + "."));
            }
        }
    }

    /// <summary>
    /// The brightness test: for each monitor that answers DDC/CI, its brightness is changed by 40 points, read back
    /// (written once more if it doesn't report it), and put back exactly. Tells apart "refused" (with Windows' reason),
    /// "took it but still reports the old value" and, when <paramref name="sawChange"/> is given (the window asks you
    /// while the screen is changed), "reports it but the screen didn't change" (a picture mode locks brightness).
    /// <paramref name="offerWindowsDimming"/> is asked whether to use Windows dimming for a monitor that fails.
    /// </summary>
    public List<CheckResult> BrightnessTest(Func<string, bool>? sawChange = null, Func<string, bool>? offerWindowsDimming = null)
    {
        var results = new List<CheckResult>();
        if (_host?.Privacy.IsOn == true)
        {
            results.Add(new CheckResult("Brightness", "Brightness test", CheckOutcome.Info, "Skipped: privacy mode is on."));
            return results;
        }

        var own = _host is null ? new WindowsDisplayBackend() : null;
        try
        {
            IDisplayBackend backend = (IDisplayBackend?)own ?? _host!.DisplayBackend;
            var monitors = own?.Scan() ?? _host!.Display.Monitors;
            foreach (var m in monitors)
            {
                var name = $"{m.Name}{(m.Connection is null ? "" : " (" + m.Connection + ")")}";
                if (!m.Ddc || m.Brightness is not { Maximum: > 0 })
                {
                    results.Add(new CheckResult("Brightness", name, CheckOutcome.Info,
                        m.Ddc ? "Answers DDC/CI but offers no brightness." : $"No DDC/CI answer ({m.NoDdcReason ?? "unknown"}), so nothing to test.",
                        "The phone's slider uses Windows dimming for it."));
                    continue;
                }

                var failed = BrightnessTest(backend, m, name, results, sawChange);
                if (failed && _host is not null && offerWindowsDimming is not null && _host.Display.BrightnessVia(m.Id) != BrightnessMethod.Windows
                    && offerWindowsDimming(m.Name))
                {
                    var set = _host.Display.SetBrightnessMethod(m.Id, BrightnessMethod.Windows);
                    results.Add(new CheckResult("Brightness", name + ": slider", set == DisplayResult.Ok ? CheckOutcome.Pass : CheckOutcome.Fail,
                        set == DisplayResult.Ok
                            ? "The phone's brightness slider now uses Windows dimming for this monitor (Brightness → Change on the phone to switch back)."
                            : "Couldn't switch to Windows dimming: " + set + "."));
                }
            }
        }
        finally
        {
            own?.Dispose();
        }

        if (results.Count == 0)
        {
            results.Add(new CheckResult("Brightness", "Brightness test", CheckOutcome.Unavailable, "Windows didn't list any monitor."));
        }

        return results;
    }

    /// <summary>One monitor; true when brightness over DDC/CI doesn't work on it.</summary>
    private static bool BrightnessTest(IDisplayBackend backend, MonitorScan m, string name, List<CheckResult> results, Func<string, bool>? sawChange)
    {
        const string LockedFix =
            "The monitor ignores brightness from the PC. Usually a picture setting locks it: on MSI monitors turn off MPRT (Anti Motion Blur) " +
            "and Night Vision (Gaming menu), HDR if there is one, and pick the User picture mode (sRGB, Eco and Anti-Blue lock it too). " +
            "Or use Windows dimming: on the phone, Screens → your monitor → Change → Windows dimming.";
        var original = backend.GetVcp(m.Id, MccsCapabilities.Brightness);
        if (original is not { } before)
        {
            results.Add(new CheckResult("Brightness", name, CheckOutcome.Fail,
                "Didn't answer when asked for its brightness" + Reason(backend, m.Id) + ".",
                "Check DDC/CI is on in the monitor's own menu, then try again."));
            return true;
        }

        var step = (uint)Math.Max(1, Math.Round(before.Maximum * 0.4));
        var target = before.Current > before.Maximum / 2 ? before.Current - step : before.Current + step;
        var failed = false;
        try
        {
            var attempts = 0;
            var ok = false;
            while (!ok && attempts < DisplayController.WriteAttempts)
            {
                attempts++;
                ok = backend.SetVcp(m.Id, MccsCapabilities.Brightness, target);
                if (!ok)
                {
                    Thread.Sleep(100 * attempts);
                }
            }

            if (!ok)
            {
                results.Add(new CheckResult("Brightness", name + ": write", CheckOutcome.Fail,
                    $"Refused brightness {target} {attempts} times" + Reason(backend, m.Id) + ".",
                    "Check DDC/CI is on in the monitor's menu. If it is, the graphics driver isn't passing DDC/CI on (try another cable or port, or update the driver). Meanwhile the phone's slider uses Windows dimming."));
                return true;
            }

            Thread.Sleep(400);
            var after = backend.GetVcp(m.Id, MccsCapabilities.Brightness);
            var second = false;
            if (after?.Current != target && backend.SetVcp(m.Id, MccsCapabilities.Brightness, target))
            {
                second = true;
                Thread.Sleep(400);
                after = backend.GetVcp(m.Id, MccsCapabilities.Brightness) ?? after;
            }

            var tries = attempts == 1 ? "" : $" (on try {attempts})";
            if (after is not { } read)
            {
                results.Add(new CheckResult("Brightness", name + ": read back", CheckOutcome.Fail,
                    $"Took brightness {before.Current} → {target}{tries}, but didn't answer when asked for it again" + Reason(backend, m.Id) + ".",
                    "Look at the screen next time: if it doesn't change, use Windows dimming on the phone."));
                failed = true;
            }
            else if (read.Current != target)
            {
                results.Add(new CheckResult("Brightness", name + ": read back", CheckOutcome.Fail,
                    $"Took the command{tries} but still reports brightness {read.Current}, not {target}.", LockedFix));
                failed = true;
            }
            else
            {
                results.Add(new CheckResult("Brightness", name + ": write and read back", CheckOutcome.Pass,
                    $"Took brightness {before.Current} → {target} of {before.Maximum}{tries}{(second ? ", after a second write (it dropped the first)" : "")}, and reported it back."));
            }

            if (sawChange is not null && !failed)
            {
                var seen = sawChange(m.Name);
                results.Add(new CheckResult("Brightness", name + ": on screen", seen ? CheckOutcome.Pass : CheckOutcome.Fail,
                    seen ? "You saw the screen change." : "The monitor reported the new value, but you didn't see the screen change.",
                    seen ? null : LockedFix));
                failed = !seen;
            }
        }
        finally
        {
            var back = false;
            for (var attempt = 1; attempt <= DisplayController.WriteAttempts && !back; attempt++)
            {
                back = backend.SetVcp(m.Id, MccsCapabilities.Brightness, before.Current);
                if (!back)
                {
                    Thread.Sleep(100 * attempt);
                }
            }

            Thread.Sleep(300);
            var now = backend.GetVcp(m.Id, MccsCapabilities.Brightness);
            results.Add(new CheckResult("Brightness", name + ": put back", back && now?.Current == before.Current ? CheckOutcome.Pass : CheckOutcome.Fail,
                back && now?.Current == before.Current
                    ? $"Brightness {before.Current} again, as before."
                    : $"Brightness reads {now?.Current.ToString(CultureInfo.InvariantCulture) ?? "?"}; it was {before.Current}.",
                back && now?.Current == before.Current ? null : "Set it back with the monitor's buttons or the phone's slider."));
        }

        return failed;
    }

    private static string Reason(IDisplayBackend backend, string id) => backend.LastError(id) is { } error ? $" ({error})" : "";

    /// <summary>
    /// The gamma test, on the UI thread (it shows a test window): for each monitor, how dark Windows lets the colour
    /// table go, whether screen capture still sees normal colours meanwhile, whether simulated input undoes it, and
    /// that the exact original table comes back. The screen is dark for about two seconds per monitor.
    /// </summary>
    public List<CheckResult> GammaTest()
    {
        var results = new List<CheckResult>();
        if (_host?.Privacy.IsOn == true)
        {
            results.Add(new CheckResult("Dimming", "Gamma test", CheckOutcome.Info, "Skipped: privacy mode is on."));
            return results;
        }

        IReadOnlyList<MonitorScan> monitors;
        if (_host is not null)
        {
            monitors = _host.Display.Monitors;
        }
        else
        {
            using var display = new WindowsDisplayBackend();
            monitors = display.Scan();
        }

        var own = _host is null ? new WindowsPrivacyBackend() : null;
        var colorMode = _host?.ColorMode ?? new WindowsColorMode();
        try
        {
            var privacy = _host?.PrivacyBackend ?? own!;
            foreach (var m in monitors.Where(m => !string.IsNullOrEmpty(m.GdiDevice)).DistinctBy(m => m.GdiDevice))
            {
                // With HDR on, Windows ignores colour tables (they still read back as written): test what dims instead.
                results.AddRange(colorMode.Read(m.GdiDevice!) is { HdrOn: true } mode ? SdrWhiteTest(colorMode, m, mode) : GammaTest(privacy, m));
            }
        }
        finally
        {
            own?.Dispose();
        }

        if (results.Count == 0)
        {
            results.Add(new CheckResult("Dimming", "Gamma test", CheckOutcome.Unavailable, "No monitor has a Windows display device to dim."));
        }

        return results;
    }

    private static List<CheckResult> GammaTest(WindowsPrivacyBackend privacy, MonitorScan monitor)
    {
        var results = new List<CheckResult>();
        var area = monitor.Name;
        var original = privacy.ReadGamma(monitor.GdiDevice!);
        if (original is null)
        {
            results.Add(new CheckResult("Dimming", area + ": colour table", CheckOutcome.Unavailable, "Windows didn't give this display's colour table (gamma ramp)."));
            return results;
        }

        using var window = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            BackColor = Color.Magenta,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(monitor.Left + 40, monitor.Top + 40, 160, 120),
            TopMost = true,
            ShowInTaskbar = false,
        };
        window.Show();
        Pump(300);
        var center = new Point(window.Left + 80, window.Top + 60);
        var before = Pixel(center);

        double? floor = null;
        try
        {
            foreach (var level in GammaRamp.Levels)
            {
                var ramp = GammaRamp.Scale(original, level);
                if (privacy.WriteGamma(monitor.GdiDevice!, ramp) && privacy.ReadGamma(monitor.GdiDevice!) is { } back && GammaRamp.Matches(back, ramp))
                {
                    floor = level;
                    break;
                }
            }

            if (floor is not { } f)
            {
                results.Add(new CheckResult("Dimming", area + ": gamma dimming", CheckOutcome.Unavailable, "Windows refused every darker colour table on this display."));
                return results;
            }

            results.Add(new CheckResult("Dimming", area + ": how dark", CheckOutcome.Pass,
                string.Create(CultureInfo.InvariantCulture, $"Windows accepted {Math.Round(f * 100)}% brightness (lower was refused), read back as written.")));

            Pump(500);
            var during = Pixel(center);
            results.Add(new CheckResult("Dimming", area + ": capture still sees the desktop", during == before ? CheckOutcome.Pass : CheckOutcome.Fail,
                $"Test window captured as {before} before and {during} while dimmed."));

            // Simulated input (what remote control and automation send): a 1-pixel mouse nudge and back.
            NudgeMouse();
            Pump(800);
            var after = privacy.ReadGamma(monitor.GdiDevice!);
            var stays = after is not null && GammaRamp.Matches(after, GammaRamp.Scale(original, f));
            results.Add(new CheckResult("Dimming", area + ": simulated input doesn't undo it", stays ? CheckOutcome.Pass : CheckOutcome.Fail,
                stays ? "Still dimmed after simulated mouse input." : "The colour table changed after simulated input."));
        }
        finally
        {
            privacy.WriteGamma(monitor.GdiDevice!, original);
            var restored = privacy.ReadGamma(monitor.GdiDevice!);
            var exact = restored is not null && restored.AsSpan().SequenceEqual(original);
            results.Add(new CheckResult("Dimming", area + ": restored exactly", exact ? CheckOutcome.Pass : CheckOutcome.Fail,
                exact ? "The original colour table reads back unchanged." : "The colour table didn't read back exactly as before."));
            window.Close();
        }

        return results;
    }

    /// <summary>
    /// With Windows HDR on: lowers the SDR content brightness for about two seconds, reads it back, looks at what screen
    /// capture sees meanwhile (in HDR it usually gets darker too), and puts the exact value back.
    /// </summary>
    private static List<CheckResult> SdrWhiteTest(WindowsColorMode colorMode, MonitorScan monitor, DisplayColorMode mode)
    {
        var results = new List<CheckResult>();
        var area = monitor.Name;
        results.Add(new CheckResult("Dimming", area + ": HDR is on", CheckOutcome.Info,
            "Windows ignores colour tables in HDR (writing one \"works\" and reads back, but the screen doesn't change), so the colour-table test is skipped."));
        if (mode.SdrWhiteNits is not { } original)
        {
            results.Add(new CheckResult("Dimming", area + ": SDR content brightness", CheckOutcome.Unavailable, "Windows didn't report the SDR content brightness."));
            return results;
        }

        var target = Math.Max(WindowsColorMode.MinSdrWhiteNits, (int)Math.Round(original * 0.6));
        if (target >= original - 2)
        {
            results.Add(new CheckResult("Dimming", area + ": SDR content brightness", CheckOutcome.Info,
                $"Already at {original} nits, Windows' lowest: Windows dimming can't go darker in HDR.",
                "Raise \"SDR content brightness\" in Settings → Display → HDR, then dim from the phone."));
            return results;
        }

        using var window = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            BackColor = Color.Magenta,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(monitor.Left + 40, monitor.Top + 40, 160, 120),
            TopMost = true,
            ShowInTaskbar = false,
        };
        window.Show();
        Pump(300);
        var center = new Point(window.Left + 80, window.Top + 60);
        var before = Pixel(center);
        try
        {
            var set = colorMode.SetSdrWhiteNits(monitor.GdiDevice!, target);
            Pump(400);
            var back = colorMode.Read(monitor.GdiDevice!)?.SdrWhiteNits;
            var ok = set && back is { } b && Math.Abs(b - target) <= 2;
            results.Add(new CheckResult("Dimming", area + ": SDR content brightness", ok ? CheckOutcome.Pass : CheckOutcome.Fail,
                ok ? $"Lowered from {original} to {target} nits, read back as {back}." : $"Asked for {target} nits; Windows {(set ? "reports " + (back?.ToString(CultureInfo.InvariantCulture) ?? "nothing") : "refused it")}."));
            var during = Pixel(center);
            results.Add(new CheckResult("Dimming", area + ": capture while dimmed", CheckOutcome.Info, during == before
                ? $"Screen capture still sees the test window as {before}."
                : $"Screen capture sees the test window as {during} (was {before}): in HDR the stream gets darker too. " +
                  "\"Clean SDR\" on the phone switches HDR off while it streams, so the stream stays normal."));
        }
        finally
        {
            colorMode.SetSdrWhiteNits(monitor.GdiDevice!, original);
            Pump(300);
            var restored = colorMode.Read(monitor.GdiDevice!)?.SdrWhiteNits;
            var exact = restored is { } r && Math.Abs(r - original) <= 1;
            results.Add(new CheckResult("Dimming", area + ": put back exactly", exact ? CheckOutcome.Pass : CheckOutcome.Fail,
                exact ? $"SDR content brightness reads {restored} nits again." : $"SDR content brightness reads {restored?.ToString(CultureInfo.InvariantCulture) ?? "nothing"}, not {original} nits."));
            window.Close();
        }

        return results;
    }

    // ---- Memory ----

    private static void Memory(Action<CheckResult> add)
    {
        using var self = Process.GetCurrentProcess();
        add(new CheckResult("Memory", "PocketPC now", CheckOutcome.Info,
            string.Create(CultureInfo.InvariantCulture,
                $"working set {self.WorkingSet64 / 1048576.0:0.0} MB, private {self.PrivateMemorySize64 / 1048576.0:0.0} MB, managed heap {GC.GetTotalMemory(false) / 1048576.0:0.0} MB, {self.Threads.Count} threads, {self.HandleCount} handles."),
            "For the 30-minute connect/disconnect test run: PocketPC.exe --measure-cycles 30"));
    }

    // ---- Helpers ----

    private static void Safe(string area, Action check, Action<CheckResult> add)
    {
        try
        {
            check();
        }
        catch (Exception e)
        {
            add(new CheckResult(area, "Check", CheckOutcome.Fail, "The check itself failed: " + e.Message));
        }
    }

    internal static void Pump(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
    }

    internal static string Pixel(Point point)
    {
        try
        {
            using var bitmap = new Bitmap(1, 1);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.CopyFromScreen(point, Point.Empty, new Size(1, 1));
            }

            var c = bitmap.GetPixel(0, 0);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ArgumentException or ExternalException)
        {
            return "error: " + e.Message;
        }
    }

    private static void NudgeMouse()
    {
        var inputs = new[]
        {
            new INPUT { Type = 0, Mouse = new MOUSEINPUT { Dx = 1, Dy = 0, Flags = MouseEventMove } },
            new INPUT { Type = 0, Mouse = new MOUSEINPUT { Dx = -1, Dy = 0, Flags = MouseEventMove } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private const uint MouseEventMove = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    /// <summary>INPUT with the mouse member; the union is as large as MOUSEINPUT on x64.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public MOUSEINPUT Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
