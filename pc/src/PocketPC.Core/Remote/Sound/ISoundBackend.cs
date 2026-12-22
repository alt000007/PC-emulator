namespace PocketPC.Core.Remote.Sound;

/// <summary>What kind of output a device is. The room hears <see cref="Physical"/> outputs.</summary>
public enum OutputKind
{
    /// <summary>Speakers, headphones, the monitor's HDMI audio, S/PDIF, Bluetooth: something the room can hear.</summary>
    Physical,

    /// <summary>A virtual device (Voicemeeter, VB-Cable…) that passes sound on to another program.</summary>
    Virtual,

    /// <summary>One of SteelSeries Sonar's virtual outputs (Gaming, Chat, Media, Aux, Stream…).</summary>
    Sonar,
}

/// <summary>A Windows sound output (render endpoint). Volume is 0–1.</summary>
public sealed record SoundOutput(string Id, string Name, OutputKind Kind, bool IsDefault, float Volume, bool Muted);

/// <summary>
/// One app's sound on one output (a Windows audio session). Volume is 0–1. <see cref="AppId"/> groups an app's
/// sessions across its processes and outputs (e.g. "discord.exe": its main and voice processes, on the speakers and
/// on a Sonar channel); null means "this process only".
/// </summary>
public sealed record SoundSession(
    string Id,
    int ProcessId,
    string AppName,
    bool IsSystemSounds,
    string OutputId,
    float Volume,
    bool Muted,
    bool Playing,
    string? AppId = null);

/// <summary>
/// Windows sound (Core Audio): outputs with their volume and mute, apps' sessions, and the default output.
/// The Windows implementation raises <see cref="Changed"/> from Windows' own notifications (no polling).
/// </summary>
public interface ISoundBackend
{
    /// <summary>Raised (on any thread) when any output or app volume, mute, default or device list changes.</summary>
    event EventHandler? Changed;

    /// <summary>Active outputs.</summary>
    IReadOnlyList<SoundOutput> Outputs();

    IReadOnlyList<SoundSession> Sessions();

    bool SetVolume(string outputId, float level);

    bool SetMute(string outputId, bool muted);

    bool SetSessionVolume(string sessionId, float level);

    bool SetSessionMute(string sessionId, bool muted);

    /// <summary>Makes an output Windows' default for everything (media, games and calls).</summary>
    bool SetDefaultOutput(string outputId);
}

/// <summary>The current media session (what the volume flyout shows).</summary>
public sealed record MediaInfo(string App, string? Title, string? Artist, bool Playing, bool CanPrevious, bool CanNext);

public enum MediaAction
{
    PlayPause,
    Next,
    Previous,
}

/// <summary>Windows media sessions: what's playing, and play/pause, next, previous.</summary>
public interface IMediaBackend
{
    /// <summary>Raised (on any thread) when the playing app, track or play state changes.</summary>
    event EventHandler? Changed;

    /// <summary>Null when nothing is playing or paused.</summary>
    MediaInfo? Current();

    Task<bool> SendAsync(MediaAction action);
}
