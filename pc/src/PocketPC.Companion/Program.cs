using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PocketPC.Core;

namespace PocketPC.Companion;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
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

        // One companion per Windows user; a second launch just shows the running one's window.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\PocketPC.Companion", out var isFirstInstance);
        if (!isFirstInstance)
        {
            SingleInstance.SignalShowWindow();
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        CompanionHost host;
        try
        {
            host = new CompanionHost(CompanionPaths.Default);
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
            report = new { structSizes = WindowsDisplayBackend.StructSizes(), monitors = backend.Scan() };
        }
        catch (Exception e)
        {
            report = new { structSizes = WindowsDisplayBackend.StructSizes(), error = e.ToString() };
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
            var hotkey = backend.HotkeyRegistered;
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
                hotkeyRegistered = hotkey,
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

    public static void TestPower(string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-power.json");
        object report;
        try
        {
            using var backend = new WindowsPowerBackend();
            backend.SetKeepAwake(true);
            var requests = PowerRequests();
            backend.SetKeepAwake(false);
            var after = PowerRequests();
            report = new
            {
                windowsVersion = Environment.OSVersion.Version.ToString(),
                nightLight = backend.NightLight(),
                nightLightBytes = backend.NightLightBytes(),
                doNotDisturb = backend.NotificationsOff(),
                keepAwakeListed = requests?.Contains("PocketPC keep awake", StringComparison.Ordinal),
                keepAwakeClearedAfter = after is null ? (bool?)null : !after.Contains("PocketPC keep awake", StringComparison.Ordinal),
                powerRequests = requests,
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

    public static void TestLights(int seconds, string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-lights.json");
        object report;
        try
        {
            using var gameSense = new Core.Remote.Privacy.GameSenseLighting();
            using var logitech = new WindowsLogitechLighting();
            using var lighting = new Core.Remote.Privacy.RoomLighting([gameSense, logitech]);
            var apps = lighting.Apps;
            var started = Stopwatch.GetTimestamp();
            lighting.HoldOffAsync().GetAwaiter().GetResult();
            var offMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            var failedAtFirst = lighting.Failed;
            Thread.Sleep(TimeSpan.FromSeconds(seconds)); // the keep-alive runs meanwhile, as in privacy mode
            var failedAtEnd = lighting.Failed;
            lighting.ReleaseAsync().GetAwaiter().GetResult();
            report = new
            {
                apps,
                steelSeriesInstalled = gameSense.Installed,
                logitechSdk = WindowsLogitechLighting.FindServer(),
                seconds,
                switchOffMs = offMs,
                switchedOff = apps.Except(failedAtEnd).ToList(),
                failedAtFirst,
                failedAtEnd,
                note = apps.Count == 0
                    ? "No supported lighting app found (SteelSeries GG or Logitech G HUB)."
                    : "Did the lights go dark for the test and come back afterwards? SteelSeries can take up to 15 s to come back.",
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

    /// <summary><c>powercfg /requests</c> output (needs an administrator; null when it can't run).</summary>
    private static string? PowerRequests()
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powercfg", "/requests")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10000);
            return output;
        }
        catch (Exception e)
        {
            return "error: " + e.Message;
        }
    }

    private static void Write(string file, object report) =>
        File.WriteAllText(file, JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
}
