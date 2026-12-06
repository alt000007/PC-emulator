using PocketPC.Core.Remote.Safety;

namespace PocketPC.TestHost;

/// <summary>
/// The test host's "PC mouse and keyboard": nothing real, but <see cref="UseRealMouse"/> lets interop tests play the
/// person at the PC touching the mouse while a phone uses the touchpad ("real input wins").
/// </summary>
public sealed class SimulatedLocalInput : ILocalInput
{
    public event EventHandler? RealInput;

    public bool Watching { get; private set; }

    public TimeSpan? SimulatedHeldQuietFor => null;

    public void SetWatching(bool on) => Watching = on;

    /// <summary>Reports real input, like the real one only while watching. Returns whether it was reported.</summary>
    public bool UseRealMouse()
    {
        if (!Watching)
        {
            return false;
        }

        RealInput?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public IReadOnlyList<string> ReleaseSimulated() => [];

    public IReadOnlyList<string> ReleaseForEmergency() => [];

    public void Dispose()
    {
    }
}
