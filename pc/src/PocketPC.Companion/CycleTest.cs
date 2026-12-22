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
/// companion (tray icon, server, every Remote feature) with a throw-away data folder and a free port. A test phone,
/// in a separate process (<c>--cycle-phone</c>) so its own TLS and HTTP memory isn't counted as PocketPC's, connects
/// to the live Remote feed over TLS exactly like the app does (its own client certificate and passkey, paired in the
/// throw-away folder; it unlocks for a session token each time), watches for 20 s, disconnects, and reconnects 2 s
/// later, for the whole run.
/// <para>
/// Memory is recorded every minute. Every 5 minutes (and at the end) the companion also does a full, compacting
/// collection first and then reads its private memory and what .NET's collector has committed: those points are
/// comparable, the others go up and down with garbage that just hasn't been collected yet. "Flat" means: after the
/// first 5 minutes (warm-up), private memory after a full collection grows by less than 3 MB (endpoints and trend),
/// the managed heap after a full collection by less than 3 MB, and handles by fewer than 200.
/// </para>
/// </summary>
internal static class CycleTest
{
    private static readonly TimeSpan Watch = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WarmUp = TimeSpan.FromMinutes(5);
    private const double FlatLimitMb = 3;
    private const string PhoneId = "6379636c65746573";
    private const string PasskeyFile = "cycle-phone-passkey.bin";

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

            var (phoneCertificate, pfxBytes) = PhoneCertificate();
            using var _ = phoneCertificate;
            var pfx = Path.Combine(folder, "cycle-phone.pfx"); // the test phone's own key, in the throw-away folder
            File.WriteAllBytes(pfx, pfxBytes);
            using var passkey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllBytes(Path.Combine(folder, PasskeyFile), passkey.ExportPkcs8PrivateKey());
            var host = new CompanionHost(paths);
            string? failure = null;
            var done = false;
            Process? phone = null;
            try
            {
                host.StartAsync().GetAwaiter().GetResult();
                host.Devices.Add(new PairedDevice
                {
                    Id = PhoneId,
                    Name = "Cycle test phone",
                    CertificateFingerprint = Fingerprint.Of(phoneCertificate),
                    PairedAt = DateTimeOffset.UtcNow,
                    RemoteAllowed = true,
                    PasskeyPublicKey = Convert.ToBase64String(passkey.ExportSubjectPublicKeyInfo()),
                    PasskeyRegisteredAt = DateTimeOffset.UtcNow,
                });

                using var context = new TrayContext(host, showWindow: false);
                var started = Stopwatch.GetTimestamp();
                var worker = new Thread(() =>
                {
                    try
                    {
                        Thread.Sleep(TimeSpan.FromSeconds(15)); // start-up: monitor scan, Tailscale, first sections
                        var length = TimeSpan.FromMinutes(minutes);
                        phone = StartPhone(host.Server.BoundPort, pfx, length, ok => Interlocked.Increment(ref cycles), error =>
                        {
                            lock (failures)
                            {
                                if (failures.Count < 20)
                                {
                                    failures.Add(error);
                                }
                            }
                        });

                        var deadline = Stopwatch.GetTimestamp() + (long)(length.TotalSeconds * Stopwatch.Frequency);
                        var minute = 0;
                        while (Stopwatch.GetTimestamp() < deadline)
                        {
                            samples.Add(Measure(minute, Volatile.Read(ref cycles), fullCollect: minute % 5 == 0));
                            minute++;
                            var next = started + (long)((15 + minute * 60) * (double)Stopwatch.Frequency);
                            var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), Math.Min(next, deadline));
                            if (wait > TimeSpan.Zero)
                            {
                                Thread.Sleep(wait);
                            }
                        }

                        // The phone stops at the same deadline; give its last 20 s connection time to end.
                        if (!phone.WaitForExit(TimeSpan.FromSeconds(40)))
                        {
                            phone.Kill();
                        }

                        phone.WaitForExit(); // all its output read
                        samples.Add(Measure(minute, Volatile.Read(ref cycles), fullCollect: true));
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
                    phoneInSeparateProcess = true,
                    failedConnections = failures,
                    verdict = Verdict(samples),
                    samples,
                    error = failure,
                };
            }
            finally
            {
                try
                {
                    if (phone is { HasExited: false })
                    {
                        phone.Kill();
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // already gone
                }

                phone?.Dispose();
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

    /// <summary>
    /// "PocketPC.exe --cycle-phone port pfx seconds": the test phone, in its own process. Connects, watches 20 s,
    /// disconnects, pauses 2 s, until the time is up; writes "ok" or "fail reason" per connection.
    /// </summary>
    public static void Phone(int port, string pfx, int seconds)
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, null);
        using var passkey = ECDsa.Create();
        passkey.ImportPkcs8PrivateKey(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(pfx)!, PasskeyFile)), out _);
        var deadline = Stopwatch.GetTimestamp() + (long)(seconds * (double)Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            var error = Cycle(port, certificate, passkey);
            Console.WriteLine(error is null ? "ok" : "fail " + error.ReplaceLineEndings(" "));
            Console.Out.Flush();
            Thread.Sleep(Pause);
        }
    }

    private static Process StartPhone(int port, string pfx, TimeSpan length, Action<string> ok, Action<string> failed)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("--cycle-phone");
        info.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        info.ArgumentList.Add(pfx);
        info.ArgumentList.Add(((int)length.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
        var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is "ok")
            {
                ok(e.Data);
            }
            else if (e.Data is { Length: > 0 } line)
            {
                failed(line.StartsWith("fail ", StringComparison.Ordinal) ? line[5..] : line);
            }
        };
        process.Start();
        process.BeginOutputReadLine();
        return process;
    }

    /// <summary>One connection: open the live feed, read it for 20 s, close. Null when it worked, else what went wrong.</summary>
    private static string? Cycle(int port, X509Certificate2 certificate, ECDsa passkey)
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
            // Unlock, as the app does when it opens: sign the PC's challenge with the passkey, get a session token.
            using var challengeResponse = client.PostAsync(new Uri($"https://127.0.0.1:{port}/v1/auth/challenge"), null, stop.Token).GetAwaiter().GetResult();
            var challenge = System.Text.Json.JsonDocument.Parse(challengeResponse.Content.ReadAsStringAsync(stop.Token).GetAwaiter().GetResult())
                .RootElement.GetProperty("challenge").GetString()!;
            var signature = Convert.ToBase64String(passkey.SignData(
                SessionAuthority.SignedData("unlock", PhoneId, challenge), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            using var unlock = client.PostAsync(
                new Uri($"https://127.0.0.1:{port}/v1/auth/unlock"),
                new StringContent(System.Text.Json.JsonSerializer.Serialize(new { challenge, signature }), System.Text.Encoding.UTF8, "application/json"),
                stop.Token).GetAwaiter().GetResult();
            if (!unlock.IsSuccessStatusCode)
            {
                return $"unlock: HTTP {(int)unlock.StatusCode}";
            }

            var token = System.Text.Json.JsonDocument.Parse(unlock.Content.ReadAsStringAsync(stop.Token).GetAwaiter().GetResult())
                .RootElement.GetProperty("token").GetString()!;
            client.DefaultRequestHeaders.Add(SessionAuthority.HeaderName, token);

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
        var sample = new Sample(
            minute,
            cycles,
            Math.Round(process.WorkingSet64 / 1048576.0, 1),
            Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            null,
            null,
            null,
            process.Threads.Count,
            process.HandleCount);
        if (!fullCollect)
        {
            return sample;
        }

        // Comparable points: everything collectable collected and compacted, finalizers run, then read.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Thread.Sleep(500);
        process.Refresh();
        return sample with
        {
            ManagedAfterFullGcMb = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            PrivateAfterFullGcMb = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            GcCommittedAfterFullGcMb = Math.Round(GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576.0, 1),
        };
    }

    private static object Verdict(List<Sample> samples)
    {
        var points = samples.Where(s => s.Minute >= WarmUp.TotalMinutes && s.PrivateAfterFullGcMb is not null).ToList();
        if (points.Count < 2)
        {
            return new { flat = (bool?)null, note = "Too short to judge: run at least 10 minutes." };
        }

        var first = points[0];
        var last = points[^1];
        var privateGrowth = Math.Round(last.PrivateAfterFullGcMb!.Value - first.PrivateAfterFullGcMb!.Value, 1);
        var heapGrowth = Math.Round(last.ManagedAfterFullGcMb!.Value - first.ManagedAfterFullGcMb!.Value, 1);
        var gcCommittedGrowth = Math.Round(last.GcCommittedAfterFullGcMb!.Value - first.GcCommittedAfterFullGcMb!.Value, 1);
        var handleGrowth = last.Handles - first.Handles;

        // Trend (least squares over the comparable points), so one noisy endpoint can't decide.
        var n = points.Count;
        double mx = points.Average(p => p.Minute), my = points.Average(p => p.PrivateAfterFullGcMb!.Value);
        var sxx = points.Sum(p => (p.Minute - mx) * (p.Minute - mx));
        var slopePerMinute = sxx == 0 ? 0 : points.Sum(p => (p.Minute - mx) * (p.PrivateAfterFullGcMb!.Value - my)) / sxx;
        var trendGrowth = Math.Round(slopePerMinute * (last.Minute - first.Minute), 1);

        var flat = privateGrowth < FlatLimitMb && trendGrowth < FlatLimitMb && heapGrowth < 3 && handleGrowth < 200;
        return new
        {
            flat,
            fromMinute = first.Minute,
            toMinute = last.Minute,
            comparablePoints = n,
            privateAfterFullGcGrowthMb = privateGrowth,
            privateAfterFullGcTrendMbPerHour = Math.Round(slopePerMinute * 60, 1),
            privateAfterFullGcTrendGrowthMb = trendGrowth,
            managedAfterFullGcGrowthMb = heapGrowth,
            gcCommittedAfterFullGcGrowthMb = gcCommittedGrowth,
            handleGrowth,
            threadGrowth = last.Threads - first.Threads,
            limitMb = FlatLimitMb,
        };
    }

    /// <summary>
    /// A self-signed client certificate like the phone's (loaded through PKCS#12 so Windows' TLS can use its key), and
    /// its PKCS#12 bytes for the test phone's process (the loaded copy's key can't be exported again).
    /// </summary>
    private static (X509Certificate2 Certificate, byte[] Pfx) PhoneCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=PocketPC cycle test", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        var pfx = certificate.Export(X509ContentType.Pfx);
        return (X509CertificateLoader.LoadPkcs12(pfx, null), pfx);
    }

    private static void Write(string file, object report) =>
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }));

    private sealed record Sample(
        int Minute,
        int Cycles,
        double WorkingSetMb,
        double PrivateMb,
        double ManagedHeapMb,
        double? ManagedAfterFullGcMb,
        double? PrivateAfterFullGcMb,
        double? GcCommittedAfterFullGcMb,
        int Threads,
        int Handles);
}
