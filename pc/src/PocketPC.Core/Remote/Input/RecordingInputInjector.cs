namespace PocketPC.Core.Remote.Input;

/// <summary>
/// An <see cref="IInputInjector"/> that records instead of sending (tests, and the test host the phone's interop tests
/// run against). It keeps a pointer position, the buttons and keys held now, and a list of what happened.
/// <see cref="Block"/> makes it answer like a PC with an administrator window or a UAC prompt in front.
/// </summary>
public sealed class RecordingInputInjector : IInputInjector
{
    private readonly object _lock = new();
    private readonly List<string> _events = [];
    private readonly HashSet<PointerButton> _buttons = [];
    private readonly HashSet<ushort> _keys = [];
    private int _x;
    private int _y;

    public RecordingInputInjector(int width = 1920, int height = 1080)
    {
        Screen = new ScreenSize(width, height);
        _x = width / 2;
        _y = height / 2;
    }

    public bool Elevated { get; set; }

    public ScreenSize Screen { get; }

    /// <summary>Set to <c>admin_window</c> or <c>secure_desktop</c> to refuse like Windows would.</summary>
    public InputProbe Block { get; set; } = InputProbe.Clear;

    /// <summary>
    /// Like Windows with an administrator window or a UAC prompt in front (<see cref="Block"/>): input is accepted but
    /// does nothing, releases included.
    /// </summary>
    public bool DropWhileBlocked { get; set; }

    public (int X, int Y) Position
    {
        get
        {
            lock (_lock)
            {
                return (_x, _y);
            }
        }
    }

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_lock)
            {
                return _events.ToList();
            }
        }
    }

    public IReadOnlyCollection<PointerButton> HeldButtons
    {
        get
        {
            lock (_lock)
            {
                return _buttons.ToList();
            }
        }
    }

    public IReadOnlyCollection<ushort> HeldKeys
    {
        get
        {
            lock (_lock)
            {
                return _keys.ToList();
            }
        }
    }

    public int WheelVertical { get; private set; }

    public int WheelHorizontal { get; private set; }

    public string Typed { get; private set; } = "";

    public void Clear()
    {
        lock (_lock)
        {
            _events.Clear();
            WheelVertical = 0;
            WheelHorizontal = 0;
            Typed = "";
        }
    }

    public InputProbe Probe() => Block;

    public bool Move(int dx, int dy)
    {
        lock (_lock)
        {
            _x = Math.Clamp(_x + dx, 0, Screen.Width - 1);
            _y = Math.Clamp(_y + dy, 0, Screen.Height - 1);
            _events.Add($"move {dx} {dy}");
            return true;
        }
    }

    public bool MoveTo(double x, double y)
    {
        lock (_lock)
        {
            _x = (int)Math.Round(x * (Screen.Width - 1));
            _y = (int)Math.Round(y * (Screen.Height - 1));
            _events.Add($"moveTo {_x} {_y}");
            return true;
        }
    }

    public bool Nudge(int dx, int dy)
    {
        lock (_lock)
        {
            _x = Math.Clamp(_x + dx, 0, Screen.Width - 1);
            _y = Math.Clamp(_y + dy, 0, Screen.Height - 1);
            _events.Add($"nudge {dx} {dy}");
            return true;
        }
    }

    /// <summary>A US keyboard's letters, digits and space, plus an Italian keyboard's è and @ (AltGr).</summary>
    public KeyStroke? KeyFor(char character) => character switch
    {
        >= 'a' and <= 'z' => new KeyStroke(char.ToUpperInvariant(character), false, false),
        >= '0' and <= '9' => new KeyStroke(character, false, false),
        ' ' => new KeyStroke(0x20, false, false),
        '!' => new KeyStroke('1', true, false),
        'è' => new KeyStroke(0xBA, false, false),
        '@' => new KeyStroke(0xC0, false, true),
        _ => null,
    };

    public bool Button(PointerButton button, bool down)
    {
        if (Dropped())
        {
            return true;
        }

        lock (_lock)
        {
            if (down)
            {
                _buttons.Add(button);
            }
            else
            {
                _buttons.Remove(button);
            }

            _events.Add($"{button.ToString().ToLowerInvariant()} {(down ? "down" : "up")}");
            return true;
        }
    }

    public bool Wheel(int vertical, int horizontal)
    {
        lock (_lock)
        {
            WheelVertical += vertical;
            WheelHorizontal += horizontal;
            _events.Add($"wheel {vertical} {horizontal}");
            return true;
        }
    }

    public bool Key(ushort virtualKey, bool down)
    {
        if (Dropped())
        {
            return true;
        }

        lock (_lock)
        {
            if (down)
            {
                _keys.Add(virtualKey);
            }
            else
            {
                _keys.Remove(virtualKey);
            }

            _events.Add($"key {virtualKey:X2} {(down ? "down" : "up")}");
            return true;
        }
    }

    public bool Text(string text)
    {
        lock (_lock)
        {
            Typed += text;
            _events.Add($"text {text.Length}");
            return true;
        }
    }

    private bool Dropped() => DropWhileBlocked && Block.BlockedReason is not null;
}
