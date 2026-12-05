using System.Diagnostics;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PocketPC.Core;
using PocketPC.Core.Devices;
using PocketPC.Core.Security;

namespace PocketPC.Companion;

/// <summary>
/// "PocketPC.exe --measure-cycles [minutes] [file]": the memory test for phones coming and going. Runs the whole
/// companion (tray icon, server, every Remote feature) with a throw-away data folder and a free port, then a test
/// phone connects to the live Remote feed over TLS exactly like the app does (its own client certificate, paired in
/// the throw-away folder), watches for 20 s, disconnects, and reconnects 2 s later, for the whole run. Memory is
/// recorded every minute. "Flat" means: after the first 5 minutes (warm-up), private memory grows by less than 8 MB
/// and the managed heap after a full collection by less than 3 MB.
/// </summary>
internal static class CycleTest
{
    private static readonly TimeSpan Watch = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WarmUp = TimeSpan.FromMinutes(5);

    public static void Run(int minutes, string? file)
    {
        file ??= Path.Combine(Path.GetTempPath(), "pocketpc-cycles.json");
        var folder = Path.Combine(Path.GetTempPath(), "pocketpc-cycles-" + Guid.NewGuid().ToString("N"));
        var samples = new List<Sample>();
        var cycles = 0;
        var failures = new List<string>();
        object report;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write(file, new { minutes, cycles, samples = samples.ToList(), error = "crashed: " + e.ExceptionObject });
        try
        {
            ApplicationConfiguration.Initialize();
            var paths = new CompanionPaths(folder);
            var settings = CompanionSettings.LoadOrCreate(paths.Settings);
            settings.Port = 0;
            settings.Save(paths.Settings);

            using var phoneCertificate = PhoneCertificate();
            var host = new CompanionHost(paths);
            string? failure = null;
            var done = false;
            try
            {
                host.StartAsync().GetAwaiter().GetResult();
                host.Devices.Add(new PairedDevice
                {
                    Id = "6379636c65746573",
                    Name = "Cycle test phone",
                    CertificateFingerprint = Fingerprint.Of(phoneCertificate),
                    PairedAt = DateTimeOffset.UtcNow,
                    RemoteAllowed = true,
                });

                using var context = new TrayContext(host, showWindow: false);
                var started = Stopwatch.GetTimestamp();
                var worker = new Thread(() =>
                {
                    try
                    {
                        Thread.Sleep(TimeSpan.FromSeconds(15)); // start-up: monitor scan, Tailscale, first sections
                        var deadline = Stopwatch.GetTimestamp() + (long)(TimeSpan.FromMinutes(minutes).TotalSeconds * Stopwatch.Frequency);
                        var nextSample = Stopwatch.GetTimestamp();
                        var minute = 0;
                        while (Stopwatch.GetTimestamp() < deadline)
                        {
                            if (Stopwatch.GetTimestamp() >= nextSample)
                            {
                                samples.Add(Measure(minute, cycles, fullCollect: minute % 5 == 0));
                                minute++;
                                nextSample += Stopwatch.Frequency * 60;
                            }

                            var error = Cycle(host.Server.BoundPort, phoneCertificate);
                            if (error is null)
                            {
                                cycles++;
                            }
                            else if (failures.Count < 20)
                            {
                                failures.Add(error);
                            }

                            Thread.Sleep(Pause);
                        }

                        samples.Add(Measure(minute, cycles, fullCollect: true));
                    }
                    catch (Exception e)
                    {
                        failure = e.ToString();
                    }
                    finally
                    {
                        Volatile.Write(ref done, true);
                    }
                }) { IsBackground = true, Name = "PocketPC-cycles" };
                worker.Start();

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

                report = new
                {
                    windowsVersion = Environment.OSVersion.Version.ToString(),
                    minutes,
                    totalSeconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds),
                    cycles,
                    failedConnections = failures,
                    verdict = Verdict(samples),
                    samples,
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
            report = new { minutes, cycles, samples, error = e.ToString() };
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

    /// <summary>One connection: open the live feed, read it for 20 s, close. Null when it worked, else what went wrong.</summary>
    private static string? Cycle(int port, X509Certificate2 certificate)
    {
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = [certificate],
                RemoteCertificateValidationCallback = (_, _, _, _) => true, // the test trusts its own companion
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var stop = new CancellationTokenSource(Watch);
        try
        {
            using var response = client.GetAsync(new Uri($"https://127.0.0.1:{port}/v1/remote/live"), HttpCompletionOption.ResponseHeadersRead, stop.Token)
                .GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                return $"HTTP {(int)response.StatusCode}";
            }

            using var stream = response.Content.ReadAsStream(stop.Token);
            using var reader = new StreamReader(stream);
            var events = 0;
            while (!stop.IsCancellationRequested)
            {
                var line = reader.ReadLineAsync(stop.Token).AsTask().GetAwaiter().GetResult();
                if (line is null)
                {
                    return events == 0 ? "the feed closed before any update" : null;
                }

                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    events++;
                }
            }

            return events == 0 ? "no update in 20 s" : null;
        }
        catch (OperationCanceledException)
        {
            return null; // watched for 20 s: disconnect
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return e.GetType().Name + ": " + e.Message;
        }
    }

    private static Sample Measure(int minute, int cycles, bool fullCollect)
    {
        using var process = Process.GetCurrentProcess();
        return new Sample(
            minute,
            cycles,
            Math.Round(process.WorkingSet64 / 1048576.0, 1),
            Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            fullCollect ? Math.Round(GC.GetTotalMemory(true) / 1048576.0, 1) : null,
            process.Threads.Count,
            process.HandleCount);
    }

    private static object Verdict(List<Sample> samples)
    {
        var afterWarmUp = samples.Where(s => s.Minute >= WarmUp.TotalMinutes).ToList();
        if (afterWarmUp.Count < 2)
        {
            return new { flat = (bool?)null, note = "Too short to judge: run at least 10 minutes." };
        }

        var first = afterWarmUp[0];
        var last = afterWarmUp[^1];
        var collected = afterWarmUp.Where(s => s.ManagedAfterFullGcMb is not null).ToList();
        var privateGrowth = Math.Round(last.PrivateMb - first.PrivateMb, 1);
        double? heapGrowth = collected.Count >= 2 ? Math.Round(collected[^1].ManagedAfterFullGcMb!.Value - collected[0].ManagedAfterFullGcMb!.Value, 1) : null;
        var handleGrowth = last.Handles - first.Handles;
        var flat = privateGrowth < 8 && (heapGrowth ?? 0) < 3 && handleGrowth < 200;
        return new
        {
            flat,
            fromMinute = first.Minute,
            toMinute = last.Minute,
            privateGrowthMb = privateGrowth,
            managedAfterFullGcGrowthMb = heapGrowth,
            handleGrowth,
            threadGrowth = last.Threads - first.Threads,
        };
    }

    /// <summary>A self-signed client certificate like the phone's (loaded through PKCS#12 so Windows' TLS can use its key).</summary>
    private static X509Certificate2 PhoneCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=PocketPC cycle test", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    private static void Write(string file, object report) =>
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }));

    private sealed record Sample(int Minute, int Cycles, double WorkingSetMb, double PrivateMb, double ManagedHeapMb, double? ManagedAfterFullGcMb, int Threads, int Handles);
}
