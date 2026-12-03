using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Status;

/// <summary>One reading of the PC's load and temperatures. Null: not available on this PC.</summary>
public sealed record StatusSample
{
    /// <summary>CPU load, percent.</summary>
    public double? Cpu { get; init; }

    public long? RamUsedMb { get; init; }

    public long? RamTotalMb { get; init; }

    /// <summary>GPU load, percent (the busiest engine, like Task Manager).</summary>
    public double? Gpu { get; init; }

    public long? GpuMemoryUsedMb { get; init; }

    public double? GpuTemp { get; init; }

    public double? CpuTemp { get; init; }

    /// <summary>Where the CPU temperature came from: "LibreHardwareMonitor" or "HWiNFO".</summary>
    public string? CpuTempSource { get; init; }

    /// <summary>Whether StreamPilot is running (found by its process name); null when not known.</summary>
    public bool? StreamPilot { get; init; }
}

/// <summary>Reads load and temperatures. Only used while a phone watches the Remote tab.</summary>
public interface IStatusSampler
{
    /// <summary>Called when a phone starts watching (open counters…).</summary>
    void Start();

    /// <summary>One reading. The first after <see cref="Start"/> may have no CPU or GPU load yet (they need two).</summary>
    StatusSample Sample();

    /// <summary>Called when the last phone stops watching (close counters…).</summary>
    void Stop();
}

/// <summary>A small screenshot of the PC's screens for Peek.</summary>
public interface IPeekSource
{
    /// <summary>A JPEG at most <paramref name="maxWidth"/> pixels wide, or null when capture failed.</summary>
    PeekImage? Capture(int maxWidth);
}

public sealed record PeekImage(byte[] Jpeg, int Width, int Height);

/// <summary>
/// The status panel: CPU, RAM and GPU load, temperatures, OBS live/recording, StreamPilot, and Peek. Publishes the
/// <c>status</c> section and handles <c>status.peek</c>.
/// <list type="bullet">
/// <item>Nothing is measured while no phone watches: sampling (every <see cref="SampleInterval"/>) and the OBS
/// connection start with the first phone that opens the Remote tab and stop after the last one leaves.</item>
/// <item>Peek is off until switched on at the PC (status.json); the phone can't switch it on. Every Peek is logged.</item>
/// </list>
/// </summary>
public sealed class StatusController : IDisposable
{
    public const string Section = "status";
    public const int DefaultPeekWidth = 640;
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);

    /// <summary>OBS stays connected this long after the last phone leaves (it may come right back).</summary>
    public static readonly TimeSpan ObsGrace = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PeekGap = TimeSpan.FromSeconds(1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IStatusSampler _sampler;
    private readonly IObs? _obs;
    private readonly IPeekSource? _peek;
    private readonly RemoteStateHub _state;
    private readonly RemoteCommandRouter _commands;
    private readonly string _settingsPath;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly object _publishLock = new();
    private readonly Settings _settings;
    private ITimer? _sampleTimer;
    private ITimer? _obsStopTimer;
    private StatusSample? _last;
    private long _lastPeek;
    private bool _watching;
    private bool _disposed;

    public StatusController(
        IStatusSampler sampler,
        IObs? obs,
        IPeekSource? peek,
        RemoteControl remote,
        string settingsPath,
        ILogger? logger = null,
        TimeProvider? time = null)
    {
        _sampler = sampler;
        _obs = obs;
        _peek = peek;
        _state = remote.State;
        _commands = remote.Commands;
        _settingsPath = settingsPath;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _settings = Settings.Load(settingsPath);

        _commands.Register("status.peek", call => Task.FromResult(PeekCommand(call)));
        _state.ListenersChanged += OnListenersChanged;
        if (_obs is not null)
        {
            _obs.Changed += OnObsChanged;
        }

        if (_state.ListenerCount > 0)
        {
            StartWatching();
        }

        Publish();
    }

    /// <summary>Peek, switched on or off at the PC (off by default).</summary>
    public bool PeekAllowed
    {
        get
        {
            lock (_lock)
            {
                return _settings.PeekAllowed;
            }
        }
    }

    /// <summary>Whether status is being gathered (a phone is watching).</summary>
    public bool Watching
    {
        get
        {
            lock (_lock)
            {
                return _watching;
            }
        }
    }

    /// <summary>Switches Peek on or off from the PC (tray or window); logged.</summary>
    public void SetPeekAllowed(bool allowed, string source)
    {
        lock (_lock)
        {
            _settings.PeekAllowed = allowed;
            Save();
        }

        _commands.LogLocal(source, "status.peekAllowed", allowed ? "on" : "off");
        Publish();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _sampleTimer?.Dispose();
            _sampleTimer = null;
            _obsStopTimer?.Dispose();
            _obsStopTimer = null;
        }

        _state.ListenersChanged -= OnListenersChanged;
        if (_obs is not null)
        {
            _obs.Changed -= OnObsChanged;
            _obs.Stop();
        }

        try
        {
            _sampler.Stop();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Stopping the status sampler failed");
        }
    }

    private void OnListenersChanged(object? sender, EventArgs e)
    {
        if (_state.ListenerCount > 0)
        {
            StartWatching();
        }
        else
        {
            StopWatching();
        }
    }

    private void StartWatching()
    {
        ITimer timer;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _obsStopTimer?.Dispose();
            _obsStopTimer = null;
            if (_watching)
            {
                return;
            }

            _watching = true;
            try
            {
                _sampler.Start();
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Starting the status sampler failed");
            }

            timer = _time.CreateTimer(_ => SampleNow(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _sampleTimer = timer;
        }

        // Started outside the lock: the first reading may run right away on this thread.
        timer.Change(TimeSpan.Zero, SampleInterval);
        _obs?.Start();
        _logger.LogDebug("Status: a phone is watching; sampling started");
    }

    private void StopWatching()
    {
        lock (_lock)
        {
            if (!_watching)
            {
                return;
            }

            _watching = false;
            _sampleTimer?.Dispose();
            _sampleTimer = null;
            _last = null;
            try
            {
                _sampler.Stop();
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Stopping the status sampler failed");
            }

            if (_obs is not null && !_disposed)
            {
                _obsStopTimer = _time.CreateTimer(_ => StopObs(), null, ObsGrace, Timeout.InfiniteTimeSpan);
            }
        }

        _logger.LogDebug("Status: no phone is watching; sampling stopped");
        Publish();
    }

    private void StopObs()
    {
        lock (_lock)
        {
            if (_watching || _disposed)
            {
                return;
            }

            _obsStopTimer?.Dispose();
            _obsStopTimer = null;
        }

        _obs?.Stop();
    }

    private void SampleNow()
    {
        StatusSample sample;
        try
        {
            sample = _sampler.Sample();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Reading the status failed");
            return;
        }

        lock (_lock)
        {
            if (!_watching)
            {
                return; // stopped meanwhile
            }

            _last = sample;
        }

        Publish();
    }

    private void OnObsChanged(object? sender, EventArgs e) => Publish();

    private void Save()
    {
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(e, "Couldn't save status.json");
        }
    }

    // ---- Peek ----

    private RemoteReply PeekCommand(RemoteCall call)
    {
        var width = call.GetOptionalInt("maxWidth", 160, 1280) ?? DefaultPeekWidth;
        lock (_lock)
        {
            if (!_settings.PeekAllowed)
            {
                return RemoteReply.Fail("peek_off", 403);
            }

            var now = _time.GetTimestamp();
            if (_lastPeek != 0 && _time.GetElapsedTime(_lastPeek, now) < PeekGap)
            {
                return RemoteReply.Fail("rate_limited", 429);
            }

            _lastPeek = now;
        }

        if (_peek?.Capture(width) is not { } image)
        {
            return RemoteReply.Fail("capture_failed", 502);
        }

        return RemoteReply.Ok(new { image = Convert.ToBase64String(image.Jpeg), image.Width, image.Height, at = _time.GetLocalNow() })
            .WithLogNote($"screenshot sent ({image.Width}×{image.Height})");
    }

    // ---- Section ----

    private static double? Round(double? value) => value is { } v ? Math.Round(v, 1) : null;

    private void Publish()
    {
        lock (_publishLock)
        {
            object section;
            lock (_lock)
            {
                var s = _last;
                var obs = _obs?.Current;
                section = new
                {
                    watching = _watching,
                    cpu = Round(s?.Cpu),
                    ramUsedMb = s?.RamUsedMb,
                    ramTotalMb = s?.RamTotalMb,
                    gpu = Round(s?.Gpu),
                    gpuMemoryUsedMb = s?.GpuMemoryUsedMb,
                    gpuTemp = Round(s?.GpuTemp),
                    cpuTemp = Round(s?.CpuTemp),
                    cpuTempSource = s?.CpuTempSource,
                    obs = obs is null ? null : new { state = obs.State, streaming = obs.Streaming, recording = obs.Recording },
                    streamPilot = s?.StreamPilot,
                    peekAllowed = _settings.PeekAllowed,
                    sampleSeconds = (int)SampleInterval.TotalSeconds,
                };
            }

            _state.Publish(Section, section);
        }
    }

    /// <summary>status.json: whether Peek is allowed.</summary>
    private sealed class Settings
    {
        public bool PeekAllowed { get; set; }

        public static Settings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new Settings();
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Defaults (Peek off); the next save replaces the broken file.
            }

            return new Settings();
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, path, overwrite: true);
        }
    }
}
