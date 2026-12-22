namespace PocketPC.Core.Remote.Safety;

/// <summary>
/// The PC's own mouse and keyboard, as the safety rules need them. On Windows it reads Raw Input passively (no hook,
/// no capture, nothing blocked or changed): input with a device behind it is the person at the PC; input without one is
/// simulated (Sunshine playing the phone's input, or another program). Tests use a fake.
/// </summary>
public interface ILocalInput : IDisposable
{
    /// <summary>
    /// Raised (on any thread, at most a few times a second) when the PC's real mouse, touchpad or keyboard is used
    /// while <see cref="SetWatching"/> is on.
    /// </summary>
    event EventHandler? RealInput;

    /// <summary>Whether the real mouse and keyboard are being watched (only while a phone streams).</summary>
    bool Watching { get; }

    /// <summary>Starts or stops watching. Nothing is read while off.</summary>
    void SetWatching(bool on);

    /// <summary>
    /// When a mouse button or modifier key is held down by simulated input (not by the person's hands): how long it's
    /// been since simulated input last arrived. Null when nothing simulated is held.
    /// </summary>
    TimeSpan? SimulatedHeldQuietFor { get; }

    /// <summary>Lets go of mouse buttons and keys held by simulated input, never what the person holds. Returns what it let go of.</summary>
    IReadOnlyList<string> ReleaseSimulated();

    /// <summary>
    /// Emergency: lets go of every mouse button and Windows key that reads as held, whoever holds it. Ctrl, Alt and
    /// Shift are left to the person (they're holding the hotkey; letting go of them clears them).
    /// </summary>
    IReadOnlyList<string> ReleaseForEmergency();
}
