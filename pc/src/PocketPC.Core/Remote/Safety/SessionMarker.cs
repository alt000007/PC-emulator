using System.Text.Json;

namespace PocketPC.Core.Remote.Safety;

/// <summary>What the last run of PocketPC was doing when it ended without closing normally (crash, killed, power cut).</summary>
public sealed record UncleanExit(DateTimeOffset StartedAt, DateTimeOffset LastWrite, bool Streaming, bool Overlay, bool PrivacyOn);

/// <summary>
/// session.json: written when PocketPC starts ("running"), updated when a phone starts or stops streaming or showing
/// its on-screen controller, and marked "ended normally" when PocketPC quits, restarts itself, or Windows signs out
/// or shuts down. If the next start still finds "running", the last run crashed or was killed: that start goes back to
/// safe settings and says why.
/// </summary>
public sealed class SessionMarker
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private Data _data;

    private SessionMarker(string path, TimeProvider time, Data data, UncleanExit? previous)
    {
        _path = path;
        _time = time;
        _data = data;
        Previous = previous;
    }

    /// <summary>How the last run ended, when it didn't end normally; null after a normal exit or on the first start.</summary>
    public UncleanExit? Previous { get; }

    /// <summary>Reads how the last run ended and marks this run as running.</summary>
    public static SessionMarker Begin(string path, TimeProvider? time = null, bool privacyOn = false)
    {
        time ??= TimeProvider.System;
        UncleanExit? previous = null;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Options) is { Running: true } last)
            {
                previous = new UncleanExit(last.StartedAt, last.LastWrite, last.Streaming, last.Overlay, last.PrivacyOn);
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A half-written marker: the last run was cut off while writing it, which is an unclean end too.
            previous = new UncleanExit(DateTimeOffset.MinValue, DateTimeOffset.MinValue, Streaming: false, Overlay: false, PrivacyOn: false);
        }

        var now = time.GetUtcNow();
        var marker = new SessionMarker(path, time, new Data { Running = true, StartedAt = now, PrivacyOn = privacyOn }, previous);
        marker.Write();
        return marker;
    }

    public bool Streaming
    {
        get
        {
            lock (_lock)
            {
                return _data.Streaming;
            }
        }
    }

    public bool Overlay
    {
        get
        {
            lock (_lock)
            {
                return _data.Overlay;
            }
        }
    }

    /// <summary>Records what phones are doing right now (written only when it changes).</summary>
    public void Update(bool streaming, bool overlay, bool privacyOn)
    {
        lock (_lock)
        {
            if (_data.Running && _data.Streaming == streaming && _data.Overlay == overlay && _data.PrivacyOn == privacyOn)
            {
                return;
            }

            _data = _data with { Running = true, Streaming = streaming, Overlay = overlay, PrivacyOn = privacyOn };
            Write();
        }
    }

    /// <summary>PocketPC is ending normally (quit, restart, Windows signing out or shutting down).</summary>
    public void End()
    {
        lock (_lock)
        {
            if (!_data.Running)
            {
                return;
            }

            _data = _data with { Running = false, Streaming = false, Overlay = false };
            Write();
        }
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            _data = _data with { LastWrite = _time.GetUtcNow() };
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_data, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Crash detection is best effort; PocketPC itself must keep working.
        }
    }

    private sealed record Data
    {
        public bool Running { get; init; }

        public DateTimeOffset StartedAt { get; init; }

        public DateTimeOffset LastWrite { get; init; }

        public bool Streaming { get; init; }

        public bool Overlay { get; init; }

        public bool PrivacyOn { get; init; }
    }
}
