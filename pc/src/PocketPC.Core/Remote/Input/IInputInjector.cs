namespace PocketPC.Core.Remote.Input;

/// <summary>Mouse buttons the phone's touchpad can press.</summary>
public enum PointerButton
{
    Left,
    Right,
    Middle,
}

/// <summary>The PC's primary screen in pixels (what the touchpad's absolute mode maps the phone's screen to).</summary>
public sealed record ScreenSize(int Width, int Height);

/// <summary>
/// Whether input sent now would reach the window in front, and if not why.
/// <list type="bullet">
/// <item><c>admin_window</c>: the window in front runs as administrator and PocketPC doesn't. Windows silently drops
/// input sent into it (User Interface Privilege Isolation): no error, nothing happens.</item>
/// <item><c>secure_desktop</c>: a UAC prompt, the lock screen or the Ctrl+Alt+Del screen is showing. No normal
/// program can send input there, administrator or not.</item>
/// </list>
/// </summary>
public sealed record InputProbe(string? BlockedReason, string? Window)
{
    public static readonly InputProbe Clear = new(null, null);
}

/// <summary>The key that types a character on the PC's keyboard layout, and the modifiers it needs (AltGr = Ctrl+Alt).</summary>
public readonly record struct KeyStroke(ushort Key, bool Shift, bool AltGr);

/// <summary>
/// Sends mouse and keyboard input on the PC as if it came from a mouse and keyboard (SendInput on Windows; a recorder
/// in tests and on the test host). Every method returns whether Windows accepted the input; acceptance doesn't mean a
/// window received it (see <see cref="Probe"/>).
/// </summary>
public interface IInputInjector
{
    /// <summary>Whether PocketPC runs as administrator (it can then send input into administrator windows).</summary>
    bool Elevated { get; }

    ScreenSize Screen { get; }

    /// <summary>Where input would go now. Cheap enough to call a few times a second.</summary>
    InputProbe Probe();

    bool Move(int dx, int dy);

    /// <summary>Moves to a point of the primary screen, 0..1 on each axis.</summary>
    bool MoveTo(double x, double y);

    bool Button(PointerButton button, bool down);

    /// <summary>Wheel notches of 120; positive <paramref name="vertical"/> scrolls up, positive <paramref name="horizontal"/> right.</summary>
    bool Wheel(int vertical, int horizontal);

    /// <summary>A Windows virtual-key press or release.</summary>
    bool Key(ushort virtualKey, bool down);

    /// <summary>
    /// The key for a character on the PC's current keyboard layout (for shortcuts typed on the phone's keyboard), or null
    /// when no single key types it.
    /// </summary>
    KeyStroke? KeyFor(char character) => null;

    /// <summary>Moves the pointer by exactly this many pixels (mouse speed and acceleration don't apply).</summary>
    bool Nudge(int dx, int dy) => Move(dx, dy);

    /// <summary>Types text as Unicode characters (whatever the PC's keyboard layout).</summary>
    bool Text(string text);
}
