using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PocketPC.Core;
using PocketPC.Core.Remote.Safety;

namespace PocketPC.Companion;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // "PocketPC.exe --allow-darker-dimming" / "--default-dimming-limit": the administrator copy PocketPC starts (Windows
        // asks you first) to lift Windows' limit on colour-table dimming (GdiIcmGammaRange = 256), or to put the limit
        // back. Counts after a restart. Exit code 0: done; 1: Windows refused; 2: not run as administrator.
        if (args.Contains(WindowsGammaRange.AllowFlag) || args.Contains(WindowsGammaRange.DefaultFlag))
        {
            Environment.Exit(WindowsGammaRange.RunElevated(allow: args.Contains(WindowsGammaRange.AllowFlag)));
            return;
        }

        // Diagnostics: "PocketPC.exe --list-monitors [file]" writes what PocketPC sees of the monitors as JSON and exits.
        var listMonitors = Array.IndexOf(args, "--list-monitors");
        if (listMonitors >= 0)
        {
            Diagnostics.ListMonitors(listMonitors + 1 < args.Length ? args[listMonitors + 1] : null);
            return;
        }

        // "PocketPC.exe --test-cover [file]": shows a privacy cover over a test window for a moment and reports whether
        // screen capture still sees the window underneath (it must), as JSON. CI runs it on Windows.
        var testCover = Array.IndexOf(args, "--test-cover");
        if (testCover >= 0)
        {
            ApplicationConfiguration.Initialize();
            Diagnostics.TestCover(testCover + 1 < args.Length ? args[testCover + 1] : null);
            return;
        }

        // "PocketPC.exe --test-sound [file]": what PocketPC sees of the sound outputs, apps, media and Sonar, as JSON.
        // Changes nothing (volumes are written back with the values just read). CI runs it on Windows.
        var testSound = Array.IndexOf(args, "--test-sound");
        if (testSound >= 0)
        {
            Diagnostics.TestSound(testSound + 1 < args.Length ? args[testSound + 1] : null);
            return;
        }

        // "PocketPC.exe --test-power [file]": night light and Do Not Disturb as PocketPC reads them, and whether keep awake
        // shows up in Windows' power requests (switched on for a moment, then off). Changes nothing. CI runs it on Windows.
        var testPower = Array.IndexOf(args, "--test-power");
        if (testPower >= 0)
        {
            Diagnostics.TestPower(testPower + 1 < args.Length ? args[testPower + 1] : null);
            return;
        }

        // "PocketPC.exe --test-status [file]": the status panel's readings (two, 2 s apart), which CPU temperature tool
        // is running, whether OBS's settings were found (never the password) and a Peek-sized capture. CI runs it.
        var testStatus = Array.IndexOf(args, "--test-status");
        if (testStatus >= 0)
        {
            Diagnostics.TestStatus(testStatus + 1 < args.Length ? args[testStatus + 1] : null);
            return;
        }

        // "PocketPC.exe --test-access [file]": what Tailscale on this PC reports (state, its address, key expiry) and the
        // addresses phones can use. Changes nothing. CI runs it on Windows.
        var testAccess = Array.IndexOf(args, "--test-access");
        if (testAccess >= 0)
        {
            Diagnostics.TestAccess(testAccess + 1 < args.Length ? args[testAccess + 1] : null);
            return;
        }

        // "PocketPC.exe --test-exposure [file]": asks the home router (UPnP, on the home network only) which ports it
        // forwards from the internet to this PC, and reads Sunshine's UPnP setting. Only reads; changes nothing.
        var testExposure = Array.IndexOf(args, "--test-exposure");
        if (testExposure >= 0)
        {
            Diagnostics.TestExposure(testExposure + 1 < args.Length ? args[testExposure + 1] : null);
            return;
        }

        // "PocketPC.exe --test-lights [seconds] [file]": switches the RGB lighting off through SteelSeries GG and Logitech
        // G HUB for a few seconds (default 10), then hands it back, and reports which apps did it. Close PocketPC first.
        var testLights = Array.IndexOf(args, "--test-lights");
        if (testLights >= 0)
        {
            var rest = args.Skip(testLights + 1).ToList();
            var seconds = rest.Count > 0 && int.TryParse(rest[0], out var s) && s is >= 1 and <= 120 ? s : 10;
            Diagnostics.TestLights(seconds, rest.FirstOrDefault(a => !int.TryParse(a, out _)));
            return;
        }

        // "PocketPC.exe --measure [seconds] [file]": runs the whole companion (tray icon, server, every Remote feature)
        // with a throw-away data folder and a free port, and measures its CPU and memory: idle, while a simulated phone
        // watches the Remote tab, during OBS's grace period, and idle again. Close PocketPC first. CI runs it on Windows.
        var measure = Array.IndexOf(args, "--measure");
        if (measure >= 0)
        {
            var rest = args.Skip(measure + 1).ToList();
            var seconds = rest.Count > 0 && int.TryParse(rest[0], out var s) && s is >= 5 and <= 600 ? s : 60;
            var file = rest.FirstOrDefault(a => !int.TryParse(a, out _));
            Diagnostics.Measure(seconds, file);
            return;
        }

        // "PocketPC.exe --measure-cycles [minutes] [file]": a test phone connects to the live Remote feed, watches for
        // 20 s, disconnects and reconnects, for the whole run (default 30 minutes); memory is recorded every minute and
        // judged flat or not. Close PocketPC first.
        var cyclesArg = Array.IndexOf(args, "--measure-cycles");
        if (cyclesArg >= 0)
        {
            var rest = args.Skip(cyclesArg + 1).ToList();
            var minutes = rest.Count > 0 && int.TryParse(rest[0], out var m) && m is >= 1 and <= 600 ? m : 30;
            CycleTest.Run(minutes, rest.FirstOrDefault(a => !int.TryParse(a, out _)));
            return;
        }

        // "PocketPC.exe --cycle-phone port pfx seconds": the test phone of --measure-cycles, in its own process so its
        // memory isn't counted as the companion's. Started by --measure-cycles only.
        var cyclePhone = Array.IndexOf(args, "--cycle-phone");
        if (cyclePhone >= 0 && cyclePhone + 3 < args.Length
            && int.TryParse(args[cyclePhone + 1], out var phonePort) && int.TryParse(args[cyclePhone + 3], out var phoneSeconds))
        {
            CycleTest.Phone(phonePort, args[cyclePhone + 2], phoneSeconds);
            return;
        }

        // "PocketPC.exe --self-check [file]": the self-check (sound, keep awake, readings, lights, monitors) as JSON,
        // without the parts that need your eyes. The PC window's "Self-check…" button runs the same and more.
        var selfCheck = Array.IndexOf(args, "--self-check");
        if (selfCheck >= 0)
        {
            ApplicationConfiguration.Initialize();
            Diagnostics.SelfCheck(selfCheck + 1 < args.Length ? args[selfCheck + 1] : null);
            return;
        }

        // "PocketPC.exe --test-gamma [file]": dims each monitor through its colour table for about two seconds, checks
        // that screen capture still sees normal colours and simulated input doesn't undo it, and restores it exactly.
        var testGamma = Array.IndexOf(args, "--test-gamma");
        if (testGamma >= 0)
        {
            ApplicationConfiguration.Initialize();
            Diagnostics.TestGamma(testGamma + 1 < args.Length ? args[testGamma + 1] : null);
            return;
        }

        // "PocketPC.exe --test-brightness [file]": changes each DDC/CI monitor's brightness by 40 points, reads it back
        // and puts it back exactly; says "refused" (with Windows' reason) or "took it but still reports the old value".
        var testBrightness = Array.IndexOf(args, "--test-brightness");
        if (testBrightness >= 0)
        {
            Diagnostics.TestBrightness(testBrightness + 1 < args.Length ? args[testBrightness + 1] : null);
            return;
        }

        // "PocketPC.exe --test-safety [file]": the ways out of a lockout, on this Windows: the emergency hotkey is
        // registered and fires, simulated input never reads as the person's own mouse and keyboard, and simulated
        // buttons and keys left held are let go of.
        var testSafety = Array.IndexOf(args, "--test-safety");
        if (testSafety >= 0)
        {
            Diagnostics.TestSafety(testSafety + 1 < args.Length ? args[testSafety + 1] : null);
            return;
        }

        // "PocketPC.exe --test-touchpad [file]": the touchpad's mouse and keyboard into a test window (clicks, double click,
        // drag cut off like a dropped connection, scroll, typing), and, run as administrator, the administrator-window check.
        var testTouchpad = Array.IndexOf(args, "--test-touchpad");
        if (testTouchpad >= 0)
        {
            TouchpadDiagnostics.Run(testTouchpad + 1 < args.Length ? args[testTouchpad + 1] : null);
            return;
        }

        // "PocketPC.exe --test-desktop [file]": the clipboard, the window list, the quick launcher, the pointer's size and
        // the shortcuts in Notepad, as the phone uses them.
        var testDesktop = Array.IndexOf(args, "--test-desktop");
        if (testDesktop >= 0)
        {
            DesktopDiagnostics.Run(testDesktop + 1 < args.Length ? args[testDesktop + 1] : null);
            return;
        }

        // "--touchpad-probe file": the normal-user copy --test-touchpad starts to check the administrator window.
        var touchpadProbe = Array.IndexOf(args, "--touchpad-probe");
        if (touchpadProbe >= 0 && touchpadProbe + 1 < args.Length)
        {
            TouchpadDiagnostics.Probe(args[touchpadProbe + 1]);
            return;
        }

        // Safe mode: started with --safe-mode, or while Shift is held (also when starting with Windows). Phone input
        // and the on-screen controller stay off, privacy mode and keep-awake aren't brought back, schedules don't run.
        var safeModeReason = args.Contains("--safe-mode") ? "started with --safe-mode"
            : (Control.ModifierKeys & Keys.Shift) != 0 ? "Shift was held while PocketPC started"
            : null;

        // "Run as administrator" (off by default; README "Run as administrator"): ask Windows to start PocketPC elevated.
        // The person at the PC answers the UAC prompt; if they say no, PocketPC carries on as a normal user. Never from a
        // folder normal programs can change (they could swap PocketPC.exe and get administrator rights).
        string? startNotice = null;
        if (safeModeReason is null && !args.Contains(AppRestart.NoElevateFlag) && !WindowsIdentityIsElevated()
            && SafetySettings.Load(CompanionPaths.Default.Safety).RunAsAdmin)
        {
            if (!WindowsInstallLocation.Current.AdminAllowed)
            {
                startNotice = "\"Run as administrator\" is on, but PocketPC runs as a normal user: " + WindowsInstallLocation.Current.Message;
            }
            else if (AppRestart.Start(safeMode: false, elevate: true, background: args.Contains("--background")))
            {
                return;
            }
            else
            {
                startNotice = "\"Run as administrator\" is on, but Windows' prompt was declined, so PocketPC runs as a normal user: " +
                    "the touchpad can't reach administrator windows. (Tray menu → Phone control to switch it off.)";
            }
        }

        // One companion per Windows user; a second launch just shows the running one's window. A restart (tray menu,
        // reset, restoring a backup) waits for the old one to finish closing.
        Mutex mutex;
        bool isFirstInstance;
        try
        {
            mutex = new Mutex(initiallyOwned: true, @"Local\PocketPC.Companion", out isFirstInstance);
        }
        catch (UnauthorizedAccessException)
        {
            // The running PocketPC is an administrator one: a normal launch can't even open its lock.
            SingleInstance.SignalShowWindow();
            return;
        }

        using var mutexLease = mutex;
        if (!isFirstInstance && !(args.Contains(AppRestart.Flag) && WaitForPrevious(mutex)))
        {
            SingleInstance.SignalShowWindow();
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        CompanionHost host;
        try
        {
            host = new CompanionHost(CompanionPaths.Default, new StartupOptions(safeModeReason is not null, safeModeReason, startNotice));
            host.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            MessageBox.Show(
                $"PocketPC could not start:\n\n{e.Message}\n\nIf another program uses port {CompanionSettings.DefaultPort}, close it and try again.",
                "PocketPC",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.ThreadException += (_, e) =>
        {
            host.Log.LogError(e.Exception, "Unexpected error in the UI");
            MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDetails are in the log folder.", "PocketPC",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            host.Log.LogCritical(e.ExceptionObject as Exception, "Fatal error");

        var startHidden = args.Contains("--background");
        using var context = new TrayContext(host, showWindow: !startHidden);
        Application.Run(context);
        host.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static bool WindowsIdentityIsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static bool WaitForPrevious(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(AppRestart.WaitForPrevious);
        }
        catch (AbandonedMutexException)
        {
            return true; // the old one ended without letting go (it crashed while closing): the mutex is ours now
        }
    }
}

/// <summary>Starting PocketPC again: the tray's "Restart in safe mode"/"Restart normally", a reset, restoring a backup.</summary>
internal static class AppRestart
{
    public const string Flag = "--restarted";

    /// <summary>Started by an elevation attempt: don't try again (no loop if the setting can't be read as off).</summary>
    public const string NoElevateFlag = "--no-elevate";

    /// <summary>How long the new PocketPC waits for the old one to finish closing.</summary>
    public static readonly TimeSpan WaitForPrevious = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Starts the new PocketPC. With <paramref name="elevate"/>, Windows asks the person at the PC first (UAC); this
    /// blocks until they answer and returns false if they said no.
    /// </summary>
    public static bool Start(bool safeMode, bool elevate = false, bool background = true)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("PocketPC's own path is unknown");
        var arguments = new List<string> { Flag };
        if (background)
        {
            arguments.Add("--background");
        }

        if (safeMode)
        {
            arguments.Add("--safe-mode");
        }

        if (elevate)
        {
            arguments.Add(NoElevateFlag);
            var elevated = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.Join(' ', arguments),
            };
            try
            {
                Process.Start(elevated)?.Dispose();
                return true;
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                return false; // ERROR_CANCELLED: the UAC prompt was declined
            }
        }

        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process.Start(start)?.Dispose();
        return true;
    }
}

/// <summary>Lets a second launch ask the first instance to show its window.</summary>
internal static class SingleInstance
{
    private const string EventName = @"Local\PocketPC.Companion.Show";

    public static void SignalShowWindow()
    {
        if (EventWaitHandle.TryOpenExisting(EventName, out var handle))
        {
            handle.Set();
            handle.Dispose();
        }
    }

    public static EventWaitHandle CreateShowWindowEvent() => new(false, EventResetMode.AutoReset, EventName);
}

/// <summary>Command-line diagnostics (no window, no tray icon).</summary>
internal static class Diagnostics
{
    public static void ListMonitors(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-monitors.json");
        object report;
        try
        {
            using var backend = new WindowsDisplayBackend();
            var colorMode = new WindowsColorMode();
            var monitors = backend.Scan();
            report = new
            {
                structSizes = WindowsDisplayBackend.StructSizes(),
                colorStructSizes = WindowsColorMode.StructSizes(),
                monitors,
                colorModes = monitors.Select(m => new
                {
                    m.Id,
                    m.GdiDevice,
                    mode = string.IsNullOrEmpty(m.GdiDevice) ? null : colorMode.Read(m.GdiDevice),
                }),
                gammaRange = WindowsGammaRange.Read(),
            };
        }
        catch (Exception e)
        {
            report = new { structSizes = WindowsDisplayBackend.StructSizes(), colorStructSizes = WindowsColorMode.StructSizes(), error = e.ToString() };
        }

        Write(file, report);
    }

    /// <summary>
    /// Puts a magenta window on screen, covers it with a privacy cover and samples the screen through GDI capture
    /// (the same path many screenshot tools use). Capture must still show magenta: the cover is invisible to it.
    /// Also checks the cover's window properties and that the power request shows up in <c>powercfg /requests</c>.
    /// </summary>
    public static void TestCover(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-cover-test.json");
        object report;
        try
        {
            using var backend = new WindowsPrivacyBackend();
            var screen = Screen.PrimaryScreen!.Bounds;
            var area = new Rectangle(screen.Left + 100, screen.Top + 100, 400, 300);
            using var underneath = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                BackColor = Color.Magenta,
                StartPosition = FormStartPosition.Manual,
                Bounds = area,
                TopMost = true,
                ShowInTaskbar = false,
            };
            underneath.Show();
            Pump(400);
            var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            var before = Sample(center);

            var failed = backend.ShowCovers([new Core.Remote.Privacy.CoverArea("test", area.Left, area.Top, area.Width, area.Height)]);
            Pump(600);
            var during = Sample(center);
            var covers = backend.DescribeCovers();

            backend.SetActive(true);
            var requests = PowerRequests();
            backend.SetActive(false);
            backend.HideCovers();

            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                coverSupported = backend.CoverSupported,
                failed,
                covers,
                captureWorks = before == "#FF00FF",
                captureBefore = before,
                captureWithCover = during,
                hiddenFromCapture = during == before,
                powerRequestSeen = requests?.Contains("PocketPC privacy mode", StringComparison.Ordinal),
                powerRequests = requests,
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    public static void TestSound(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-sound.json");
        object report;
        try
        {
            using var backend = new WindowsSoundBackend();
            using var media = new WindowsMediaBackend();
            using var sonar = new Core.Remote.Sound.SonarClient();

            var outputs = backend.Outputs();
            var sessions = backend.Sessions();

            // Write each value back unchanged: proves volume and mute can be set without changing anything.
            var writeBack = outputs.Select(o => new
            {
                o.Name,
                volume = backend.SetVolume(o.Id, o.Volume),
                mute = backend.SetMute(o.Id, o.Muted),
            }).ToList();

            media.WaitReadyAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            Core.Remote.Sound.SonarState? sonarState = null;
            string? sonarError = null;
            try
            {
                sonarState = sonar.ReadAsync().GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                sonarError = e.Message;
            }

            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                soundError = backend.InitError,
                outputs,
                devices = backend.Describe(),
                apps = sessions.Select(s => new { s.AppName, s.ProcessId, s.IsSystemSounds, output = outputs.FirstOrDefault(o => o.Id == s.OutputId)?.Name, s.Volume, s.Muted, s.Playing }),
                writeBack,
                mediaError = media.InitError,
                media = media.Current(),
                sonar = sonarState,
                sonarProblem = sonar.Problem,
                sonarError,
                sonarOutputIsWindowsId = sonarState?.OutputDeviceId is { } id ? outputs.Any(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase)) : (bool?)null,
                sonarOutputNameMatches = sonarState?.OutputDeviceName is { } name ? outputs.Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)) : (bool?)null,
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    /// <summary>
    /// Keep awake checked without administrator rights: passes when Windows accepted PocketPC's own power request
    /// (and released it again). <c>powercfg /requests</c> is only an optional extra (it needs an administrator).
    /// </summary>
    public static void TestPower(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-power.json");
        object report;
        try
        {
            using var backend = new WindowsPowerBackend();
            backend.SetKeepAwake(true);
            var on = backend.KeepAwake;
            var (exit, requests) = Companion.SelfCheck.PowerRequests();
            backend.SetKeepAwake(false);
            var off = backend.KeepAwake;
            var (exitAfter, after) = Companion.SelfCheck.PowerRequests();
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                nightLight = backend.NightLight(),
                nightLightBytes = backend.NightLightBytes(),
                doNotDisturb = backend.NotificationsOff(),
                keepAwakePass = on.Active && !off.Active,
                keepAwakeOn = on,
                keepAwakeOff = off,
                powercfgRan = exit == 0,
                powercfgNote = exit == 0 ? null : $"powercfg /requests exited {exit} (it needs an administrator); not needed for keepAwakePass.",
                keepAwakeListed = exit == 0 ? requests.Contains("PocketPC keep awake", StringComparison.Ordinal) : (bool?)null,
                keepAwakeClearedAfter = exitAfter == 0 ? !after.Contains("PocketPC keep awake", StringComparison.Ordinal) : (bool?)null,
                powerRequests = exit == 0 ? requests : null,
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    /// <summary>Everything the self-check does without a window or an answer from you, as JSON.</summary>
    public static void SelfCheck(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-self-check.json");
        object report;
        try
        {
            var results = new Companion.SelfCheck(null).RunAsync().GetAwaiter().GetResult();
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                passed = results.Count(r => r.Outcome == CheckOutcome.Pass),
                failed = results.Count(r => r.Outcome == CheckOutcome.Fail),
                needsSetup = results.Count(r => r.Outcome == CheckOutcome.NeedsSetup),
                results = results.Select(r => new { result = r.OutcomeText, r.Area, check = r.Name, r.Detail, r.Fix }),
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    /// <summary>
    /// The safety net on this Windows: (1) Ctrl+Alt+Shift+P registers and Windows delivers it; (2) Raw Input reads
    /// simulated input (what Sunshine plays from the phone) as simulated, never as the person's own mouse or keyboard;
    /// (3) a simulated mouse button and Shift left held are let go of; (4) the emergency release lets go of mouse
    /// buttons. Uses the back/forward mouse buttons and left Shift, which do nothing on their own. Needs a desktop
    /// that takes simulated input (<c>inputAvailable</c>); everything is let go of again at the end in any case.
    /// </summary>
    public static void TestSafety(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-safety.json");
        object report;
        try
        {
            // 1. The hotkey. Fails to register when PocketPC already runs (it owns the combination).
            bool registered, pressSent, hotkeyFired;
            using (var hotkey = new WindowsEmergencyHotkey())
            using (var pressed = new ManualResetEventSlim())
            {
                hotkey.Pressed += (_, _) => pressed.Set();
                registered = WaitUntil(() => hotkey.Registered, 2000);
                pressSent = registered && WindowsEmergencyHotkey.SimulatePress();
                hotkeyFired = pressSent && pressed.Wait(3000);
            }

            using var local = new WindowsLocalInput();
            local.SetWatching(true);
            var watching = WaitUntil(() => local.Watching, 2000);
            var realEvents = 0;
            local.RealInput += (_, _) => Interlocked.Increment(ref realEvents);

            // 2. Simulated movement: seen, and as simulated.
            var simulatedBefore = local.SimulatedSeen;
            var realBefore = local.RealSeen;
            var inputAvailable = SendTestInput(MouseMove(1), MouseMove(-1));
            var simulatedSeen = WaitUntil(() => local.SimulatedSeen > simulatedBefore, 2000);
            Thread.Sleep(300);
            var readAsReal = local.RealSeen - realBefore;

            // 3. A simulated back button and left Shift left held: let go of.
            SendTestInput(MouseButton(MouseEventFXDown, 1), Key(VkLeftShift, up: false));
            Thread.Sleep(300);
            var heldBefore = new { backButton = WindowsLocalInput.IsHeld(VkBack), leftShift = WindowsLocalInput.IsHeld(VkLeftShift) };
            var quietFor = local.SimulatedHeldQuietFor;
            var released = local.ReleaseSimulated();
            Thread.Sleep(300);
            var heldAfter = new { backButton = WindowsLocalInput.IsHeld(VkBack), leftShift = WindowsLocalInput.IsHeld(VkLeftShift) };

            // 4. The emergency release: a forward button held.
            SendTestInput(MouseButton(MouseEventFXDown, 2));
            Thread.Sleep(300);
            var forwardHeld = WindowsLocalInput.IsHeld(VkForward);
            var emergencyReleased = local.ReleaseForEmergency();
            Thread.Sleep(300);
            var forwardAfter = WindowsLocalInput.IsHeld(VkForward);

            local.SetWatching(false);
            var stopped = WaitUntil(() => !local.Watching, 2000);
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                hotkey = WindowsEmergencyHotkey.Text,
                hotkeyRegistered = registered,
                hotkeyNote = registered ? null : "another program (or a running PocketPC) owns the combination",
                hotkeyPressSent = pressSent,
                hotkeyFired,
                inputAvailable,
                rawInputWatching = watching,
                simulatedSeen,
                simulatedReadAsReal = readAsReal,
                realInputEvents = realEvents,
                held = new
                {
                    before = heldBefore,
                    quietForSeconds = quietFor is { } q && q != TimeSpan.MaxValue ? Math.Round(q.TotalSeconds, 1) : (double?)null,
                    released,
                    after = heldAfter,
                },
                emergency = new { forwardHeld, released = emergencyReleased, forwardAfter },
                stoppedWatching = stopped,
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }
        finally
        {
            // Whatever happened above: nothing stays held.
            SendTestInput(MouseButton(MouseEventFXUp, 1), MouseButton(MouseEventFXUp, 2), Key(VkLeftShift, up: true));
        }

        Write(file, report);
    }

    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFXDown = 0x0080;
    private const uint MouseEventFXUp = 0x0100;
    private const ushort VkLeftShift = 0xA0;
    private const int VkBack = 0x05;
    private const int VkForward = 0x06;

    private static bool WaitUntil(Func<bool> condition, int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > until)
            {
                return false;
            }

            Thread.Sleep(50);
        }

        return true;
    }

    private static WindowsEmergencyHotkey.Input MouseMove(int dx) => new()
    {
        Type = 0,
        Union = new WindowsEmergencyHotkey.InputUnion { Mouse = new WindowsEmergencyHotkey.MouseInput { Dx = dx, Flags = MouseEventFMove } },
    };

    private static WindowsEmergencyHotkey.Input MouseButton(uint flags, uint data) => new()
    {
        Type = 0,
        Union = new WindowsEmergencyHotkey.InputUnion { Mouse = new WindowsEmergencyHotkey.MouseInput { Flags = flags, MouseData = data } },
    };

    private static WindowsEmergencyHotkey.Input Key(ushort vk, bool up) => new()
    {
        Type = 1,
        Union = new WindowsEmergencyHotkey.InputUnion { Keyboard = new WindowsEmergencyHotkey.KeybdInput { Vk = vk, Flags = up ? 0x2u : 0 } },
    };

    private static bool SendTestInput(params WindowsEmergencyHotkey.Input[] inputs) =>
        WindowsEmergencyHotkey.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<WindowsEmergencyHotkey.Input>()) == inputs.Length;

    public static void TestBrightness(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-brightness.json");
        object report;
        try
        {
            var results = new Companion.SelfCheck(null).BrightnessTest();
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                results = results.Select(r => new { result = r.OutcomeText, check = r.Name, r.Detail, r.Fix }),
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    public static void TestGamma(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-gamma.json");
        object report;
        try
        {
            var results = new Companion.SelfCheck(null).GammaTest();
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                results = results.Select(r => new { result = r.OutcomeText, check = r.Name, r.Detail, r.Fix }),
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    public static void Measure(int phaseSeconds, string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-measure.json");
        var folder = Path.Combine(Path.GetTempPath(), "pocketpc-measure-" + Guid.NewGuid().ToString("N"));
        object report;
        var phases = new List<object>();

        // Whatever goes wrong, the report says so (and keeps the phases measured until then).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write(file, new { phaseSeconds, phases = phases.ToList(), error = "crashed: " + e.ExceptionObject });
        try
        {
            ApplicationConfiguration.Initialize();
            var paths = new CompanionPaths(folder);
            var settings = CompanionSettings.LoadOrCreate(paths.Settings);
            settings.Port = 0; // a free port, so it can run next to nothing else's
            settings.Save(paths.Settings);

            var host = new CompanionHost(paths);
            string? failure = null;
            var done = false;
            try
            {
                host.StartAsync().GetAwaiter().GetResult();
                var phone = new Core.Devices.PairedDevice
                {
                    Id = "6d65617375726531",
                    Name = "Measurement phone",
                    CertificateFingerprint = new string('0', 64),
                    PairedAt = DateTimeOffset.UtcNow,
                };
                host.Devices.Add(phone);

                using var context = new TrayContext(host, showWindow: false);
                var started = Stopwatch.GetTimestamp();
                var measuring = new Thread(() =>
                {
                    try
                    {
                        var length = TimeSpan.FromSeconds(phaseSeconds);
                        Thread.Sleep(TimeSpan.FromSeconds(15)); // start-up: monitor scan, Tailscale, first sections
                        phases.Add(Phase("idle", length));

                        // A phone with the Remote tab open: what the live connection does with each update. The
                        // reader stops (and is waited for) before the subscription goes away.
                        using (var subscription = host.Remote.State.Subscribe(phone))
                        using (var stop = new CancellationTokenSource())
                        {
                            var reader = new Thread(() =>
                            {
                                try
                                {
                                    while (!stop.IsCancellationRequested)
                                    {
                                        if (subscription.WaitAsync(TimeSpan.FromSeconds(1), stop.Token).GetAwaiter().GetResult())
                                        {
                                            foreach (var update in subscription.TakePending())
                                            {
                                                _ = update.Value?.GetRawText();
                                            }
                                        }
                                    }
                                }
                                catch (OperationCanceledException)
                                {
                                    // stopped
                                }
                            }) { IsBackground = true, Name = "PocketPC-measure-phone" };
                            reader.Start();
                            phases.Add(Phase("phone watching", length));
                            stop.Cancel();
                            reader.Join(TimeSpan.FromSeconds(5));
                        }

                        phases.Add(Phase("phone left (OBS grace period)", Core.Remote.Status.StatusController.ObsGrace));
                        phases.Add(Phase("idle again", length));
                    }
                    catch (Exception e)
                    {
                        failure = e.ToString();
                    }
                    finally
                    {
                        Volatile.Write(ref done, true);
                    }
                }) { IsBackground = true, Name = "PocketPC-measure" };
                measuring.Start();

                using var check = new System.Windows.Forms.Timer { Interval = 500 };
                check.Tick += (_, _) =>
                {
                    if (Volatile.Read(ref done))
                    {
                        check.Stop();
                        context.ExitThread();
                    }
                };
                check.Start();
                Application.Run(context);

                using var self = Process.GetCurrentProcess();
                report = new
                {
                    windowsVersion = Environment.OSVersion.Version.ToString(),
                    logicalProcessors = Environment.ProcessorCount,
                    phaseSeconds,
                    totalSeconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds),
                    phases,
                    error = failure,
                };
            }
            finally
            {
                host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a log file still open: it's in %TEMP%
        }

        Write(file, report);
    }

    /// <summary>CPU used over one phase (per core, and as Task Manager shows it: of the whole PC) and memory at its end.</summary>
    private static object Phase(string name, TimeSpan length)
    {
        using var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        var started = Stopwatch.GetTimestamp();
        Thread.Sleep(length);
        process.Refresh();
        var cpu = process.TotalProcessorTime - cpuBefore;
        var elapsed = Stopwatch.GetElapsedTime(started);
        var ofOneCore = cpu.TotalMilliseconds / elapsed.TotalMilliseconds * 100;
        return new
        {
            name,
            seconds = Math.Round(elapsed.TotalSeconds, 1),
            cpuMs = Math.Round(cpu.TotalMilliseconds),
            cpuPercentOfOneCore = Math.Round(ofOneCore, 3),
            cpuPercentOfPc = Math.Round(ofOneCore / Environment.ProcessorCount, 3),
            workingSetMb = Math.Round(process.WorkingSet64 / 1048576.0, 1),
            privateMb = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            managedHeapMb = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            threads = process.Threads.Count,
            handles = process.HandleCount,
        };
    }

    /// <summary>
    /// Switches the lights off for a few seconds and reports each app's state. No lighting SDK can read the lights
    /// back, so "sent_not_confirmed" is the best an app can say: you confirm by looking (the note asks).
    /// </summary>
    public static void TestLights(int seconds, string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-lights.json");
        object report;
        try
        {
            using var gameSense = new Core.Remote.Privacy.GameSenseLighting(deviceConnected: () => UsbDevices.AnyFrom(UsbDevices.SteelSeries));
            using var logitech = new WindowsLogitechLighting();
            using var lighting = new Core.Remote.Privacy.RoomLighting([gameSense, logitech]);
            var before = lighting.Status;
            var heldBefore = WindowsLogitechLighting.HeldByAnotherApp(); // read-only: who G HUB gives the lights to
            var apps = lighting.Apps;
            var started = Stopwatch.GetTimestamp();
            lighting.HoldOffAsync().GetAwaiter().GetResult();
            var offMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            var atFirst = lighting.Status;
            Thread.Sleep(TimeSpan.FromSeconds(seconds)); // the keep-alive runs meanwhile, as in privacy mode
            var atEnd = lighting.Status;
            lighting.ReleaseAsync().GetAwaiter().GetResult();
            static object Describe(IReadOnlyList<Core.Remote.Privacy.LightingAppStatus> list) =>
                list.Select(s => new { app = s.Name, state = s.Result.StateName, reason = s.Result.Reason, fix = s.Result.Fix }).ToList();
            report = new
            {
                apps,
                steelSeriesInstalled = gameSense.Installed,
                steelSeriesDeviceConnected = UsbDevices.AnyFrom(UsbDevices.SteelSeries),
                logitechSdk = WindowsLogitechLighting.FindServer(),
                gHubAllowLedSdk = WindowsLogitechLighting.GHub.AllowLedSdk(),
                gHubAgentStarted = WindowsLogitechLighting.GHub.AgentStarted(),
                windowsDynamicLightingOnLogitech = WindowsLogitechLighting.GHub.DynamicLightingInCharge(),
                gHubLightsHeldByAnotherAppBefore = heldBefore?.Reason,
                seconds,
                switchOffMs = offMs,
                before = Describe(before),
                atFirst = Describe(atFirst),
                atEnd = Describe(atEnd),
                confirmedOff = atEnd.Where(s => s.Result.State == Core.Remote.Privacy.LightingState.Confirmed).Select(s => s.Name).ToList(),
                sentNotConfirmed = atEnd.Where(s => s.Result.State == Core.Remote.Privacy.LightingState.SentNotConfirmed).Select(s => s.Name).ToList(),
                note = apps.Count == 0
                    ? "No lighting app can be used right now (see 'before' for why)."
                    : "Sent, not confirmed: no lighting SDK reads the lights back. Did they go dark for the test and come back afterwards? SteelSeries can take up to 15 s to come back.",
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    public static void TestAccess(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-access.json");
        object report;
        try
        {
            using var probe = new WindowsTailscaleProbe();
            var started = Environment.TickCount64;
            var status = probe.Read();
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                tailscaleCli = WindowsTailscaleProbe.FindCli(),
                tailscale = status,
                askedInMs = Environment.TickCount64 - started,
                addresses = Core.Net.HostAddresses.Discover(),
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    public static void TestExposure(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-exposure.json");
        object report;
        try
        {
            using var probe = new Core.Net.UpnpRouterProbe();
            var started = Environment.TickCount64;
            var home = Core.Net.HostAddresses.Discover()
                .Where(a => !(System.Net.IPAddress.TryParse(a, out var ip) && Core.Net.HostAddresses.IsTailnet(ip)))
                .ToList();
            var router = probe.CheckAsync(home, CancellationToken.None).GetAwaiter().GetResult();
            var sunshine = Core.Sunshine.SunshineInstallation.Detect(Core.Sunshine.SunshineInstallation.DefaultWindowsCandidates());
            var sunshineUpnp = sunshine is null ? null : Core.Net.Exposure.SunshineUpnp(sunshine.ReadCurrentConfig());
            report = new
            {
                verdict = Core.Net.Exposure.Verdict(router, sunshineUpnp),
                router,
                sharedPublicAddress = Core.Net.Exposure.IsSharedPublicAddress(router.PublicAddress),
                sunshineInstalled = sunshine is not null,
                sunshineUpnp,
                askedInMs = Environment.TickCount64 - started,
                homeAddresses = home,
                meaning = "verdict closed: the router forwards no port to this PC (router none: it doesn't take UPnP, so no "
                    + "program can open one by itself). open: see router.toThisPc and sunshineUpnp. unknown: check the "
                    + "router's port-forwarding page by hand.",
            };
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    public static void TestStatus(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-status.json");
        object report;
        try
        {
            using var sampler = new WindowsStatusSampler();
            sampler.Start();
            var first = sampler.Sample();
            Thread.Sleep(2000);
            var second = sampler.Sample();
            var obs = Core.Remote.Status.ObsClient.ReadSettings(CompanionHost.ObsConfigDirectory);
            var peek = new WindowsPeekSource().Capture(Core.Remote.Status.StatusController.DefaultPeekWidth);
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                first,
                second,
                gpuError = sampler.GpuError,
                obsSettingsFound = obs is not null,
                obsSettingsFile = obs?.Source,
                obsEnabled = obs?.Enabled,
                obsPort = obs?.Port,
                obsHasPassword = obs?.Password is not null,
                peek = peek is null ? null : new { peek.Width, peek.Height, bytes = peek.Jpeg.Length },
            };
            sampler.Stop();
        }
        catch (Exception e)
        {
            report = new { error = e.ToString() };
        }

        Write(file, report);
    }

    private static void Pump(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
    }

    private static string? Sample(Point point)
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
        catch (Exception e)
        {
            return "error: " + e.Message;
        }
    }

    /// <summary><c>powercfg /requests</c> output, or null when it didn't run (it needs an administrator).</summary>
    private static string? PowerRequests()
    {
        var (exit, output) = Companion.SelfCheck.PowerRequests();
        return exit == 0 ? output : null;
    }

    private static void Write(string file, object report) =>
        File.WriteAllText(file, JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
}
