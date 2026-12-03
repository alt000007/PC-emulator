namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// What privacy mode needs from sound: keep the outputs the room hears muted, then put them back as they were.
/// Implemented by the sound module, which keeps re-muting a room output that gets unmuted while held.
/// </summary>
public interface IRoomSound
{
    /// <summary>Whether the room is being kept muted.</summary>
    bool Holding { get; }

    /// <summary>
    /// Saves each room output's mute state, mutes them, and keeps them muted (new room outputs too) until
    /// <see cref="Release"/>. Calling it again while holding keeps the saved states.
    /// </summary>
    void HoldMuted();

    /// <summary>Unmutes what was unmuted before. Returns the names of outputs that couldn't be (not connected). No-op when not holding.</summary>
    IReadOnlyList<string> Release();
}
