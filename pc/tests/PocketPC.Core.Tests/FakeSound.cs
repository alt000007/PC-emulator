using System.Globalization;
using PocketPC.Core.Remote.Sound;

namespace PocketPC.Core.Tests;

/// <summary>Windows sound in memory. Like Windows, every change (from PocketPC or "at the PC") raises <see cref="Changed"/>.</summary>
internal sealed class FakeSoundBackend : ISoundBackend
{
    private readonly object _lock = new();
    private readonly List<SoundOutput> _outputs = [];
    private readonly List<SoundSession> _sessions = [];
    private readonly List<string> _calls = [];

    public event EventHandler? Changed;

    /// <summary>What PocketPC asked for, e.g. "mute speakers true", "volume speakers 0.40", "default headphones".</summary>
    public List<string> Calls
    {
        get
        {
            lock (_lock)
            {
                return [.. _calls];
            }
        }
    }

    public IReadOnlyList<SoundOutput> Outputs()
    {
        lock (_lock)
        {
            return [.. _outputs];
        }
    }

    public IReadOnlyList<SoundSession> Sessions()
    {
        lock (_lock)
        {
            return [.. _sessions];
        }
    }

    public SoundOutput Output(string id) => Outputs().Single(o => o.Id == id);

    public SoundSession Session(string id) => Sessions().Single(s => s.Id == id);

    public void Add(SoundOutput output) => Update(() => _outputs.Add(output));

    public void Add(SoundSession session) => Update(() => _sessions.Add(session));

    public void Remove(string outputId) => Update(() => _outputs.RemoveAll(o => o.Id == outputId));

    /// <summary>A change made at the PC (volume keys, the Windows mixer).</summary>
    public void ChangeAtPc(string outputId, float? volume = null, bool? muted = null) => Update(() =>
    {
        var i = _outputs.FindIndex(o => o.Id == outputId);
        _outputs[i] = _outputs[i] with { Volume = volume ?? _outputs[i].Volume, Muted = muted ?? _outputs[i].Muted };
    });

    public void ClearCalls()
    {
        lock (_lock)
        {
            _calls.Clear();
        }
    }

    public bool SetVolume(string outputId, float level) => SetOutput(outputId, string.Create(CultureInfo.InvariantCulture, $"volume {outputId} {level:0.00}"), o => o with { Volume = level });

    public bool SetMute(string outputId, bool muted) => SetOutput(outputId, $"mute {outputId} {muted}", o => o with { Muted = muted });

    public bool SetSessionVolume(string sessionId, float level) => SetSession(sessionId, string.Create(CultureInfo.InvariantCulture, $"appVolume {sessionId} {level:0.00}"), s => s with { Volume = level });

    public bool SetSessionMute(string sessionId, bool muted) => SetSession(sessionId, $"appMute {sessionId} {muted}", s => s with { Muted = muted });

    public bool SetDefaultOutput(string outputId)
    {
        var found = false;
        Update(() =>
        {
            found = _outputs.Any(o => o.Id == outputId);
            if (found)
            {
                _calls.Add($"default {outputId}");
                for (var i = 0; i < _outputs.Count; i++)
                {
                    _outputs[i] = _outputs[i] with { IsDefault = _outputs[i].Id == outputId };
                }
            }
        });
        return found;
    }

    private bool SetOutput(string outputId, string call, Func<SoundOutput, SoundOutput> change)
    {
        var found = false;
        Update(() =>
        {
            var i = _outputs.FindIndex(o => o.Id == outputId);
            found = i >= 0;
            if (found)
            {
                _calls.Add(call);
                _outputs[i] = change(_outputs[i]);
            }
        });
        return found;
    }

    /// <summary>Sessions whose volume and mute Windows refuses to change (the app just closed them…).</summary>
    public HashSet<string> RefusedSessions { get; } = [];

    private bool SetSession(string sessionId, string call, Func<SoundSession, SoundSession> change)
    {
        var found = false;
        Update(() =>
        {
            var i = _sessions.FindIndex(s => s.Id == sessionId);
            found = i >= 0 && !RefusedSessions.Contains(sessionId);
            if (found)
            {
                _calls.Add(call);
                _sessions[i] = change(_sessions[i]);
            }
        });
        return found;
    }

    private void Update(Action change)
    {
        lock (_lock)
        {
            change();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Sonar in memory. <see cref="Running"/> false is "Sonar closed".</summary>
internal sealed class FakeSonar : ISonar
{
    private readonly object _lock = new();
    private readonly Dictionary<string, SonarChannel> _channels = new(StringComparer.Ordinal)
    {
        ["master"] = new SonarChannel("master", 0.8f, false, 1f, false),
        ["game"] = new SonarChannel("game", 0.5f, false, 0.7f, false),
        ["media"] = new SonarChannel("media", 0.6f, false, 0.4f, true),
    };

    public bool Running { get; set; } = true;

    public bool Streamer { get; set; } = true;

    public string? OutputDeviceId { get; set; }

    public string? Problem { get; set; }

    public int Reads { get; private set; }

    public List<string> Calls { get; } = [];

    public Task<SonarState?> ReadAsync(CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            Reads++;
            return Task.FromResult(Running ? new SonarState(Streamer, [.. _channels.Values], OutputDeviceId) : null);
        }
    }

    public Task<bool> SetVolumeAsync(string channel, string? mix, float volume, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            if (!Running || !_channels.TryGetValue(channel, out var c))
            {
                return Task.FromResult(false);
            }

            Calls.Add(string.Create(CultureInfo.InvariantCulture, $"volume {channel} {mix ?? "monitoring"} {volume:0.00}"));
            _channels[channel] = mix == "streaming" ? c with { StreamVolume = volume } : c with { Volume = volume };
            return Task.FromResult(true);
        }
    }

    public Task<bool> SetMuteAsync(string channel, string? mix, bool muted, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            if (!Running || !_channels.TryGetValue(channel, out var c))
            {
                return Task.FromResult(false);
            }

            Calls.Add($"mute {channel} {mix ?? "monitoring"} {muted}");
            _channels[channel] = mix == "streaming" ? c with { StreamMuted = muted } : c with { Muted = muted };
            return Task.FromResult(true);
        }
    }

    public Task<bool> SetOutputAsync(string deviceId, string deviceName, CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            if (!Running)
            {
                return Task.FromResult(false);
            }

            Calls.Add($"output {deviceId}");
            OutputDeviceId = deviceId;
            return Task.FromResult(true);
        }
    }
}

internal sealed class FakeMedia : IMediaBackend
{
    public event EventHandler? Changed;

    public MediaInfo? Playing { get; set; }

    public List<MediaAction> Sent { get; } = [];

    public MediaInfo? Current() => Playing;

    public Task<bool> SendAsync(MediaAction action)
    {
        if (Playing is null)
        {
            return Task.FromResult(false);
        }

        Sent.Add(action);
        if (action == MediaAction.PlayPause)
        {
            Playing = Playing with { Playing = !Playing.Playing };
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return Task.FromResult(true);
    }
}
