using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Input;

/// <summary>
/// One phone's touchpad connection (docs/REMOTE-API.md, "Touchpad"). Turns the phone's messages into mouse and keyboard
/// input on the PC and tells the phone, at once, when its input can't reach the PC and why.
/// <list type="bullet">
/// <item>Only mouse buttons can stay held (dragging). Keys and shortcuts are pressed and let go of in one go.</item>
/// <item>The phone's sticky modifiers (Ctrl, Shift, Alt, Win) come with each message (<c>m</c>) and are held only around
/// that key, click, drag or scroll, never while nothing happens. A locked one (<c>keep</c>) stays down a moment longer
/// (<see cref="ModifierLinger"/>), so Alt locked and Tab, Tab, Tab walks through the windows.</item>
/// <item>Everything this connection holds is let go of when it ends, when the phone goes quiet
/// (<see cref="QuietRelease"/>), when someone uses the PC's own mouse or keyboard, and on the emergency stop.</item>
/// <item>Every click, button, key and shortcut goes to the command log with its result; pointer movement and scrolling
/// are counted and logged when the connection ends. Typed text is logged by length only, never its content.</item>
/// </list>
/// Not thread-safe by itself: the endpoint calls it from one loop, and <see cref="Poll"/> under the same lock.
/// </summary>
public sealed class TouchpadSession
{
    public const int ProtocolVersion = 1;

    /// <summary>The phone pings every 500 ms; silence this long means the connection is gone: let go of what's held.</summary>
    public static readonly TimeSpan QuietRelease = TimeSpan.FromSeconds(2);

    /// <summary>The window-in-front check is reused for this long (it's called for every event).</summary>
    public static readonly TimeSpan ProbeReuse = TimeSpan.FromMilliseconds(200);

    public const int MaxMove = 4000;
    public const int MaxWheel = 2400;
    public const int MaxText = 500;
    public const int MaxNudge = 50;

    /// <summary>What this PC can do beyond the first version; the phone hides what's missing.</summary>
    public static readonly IReadOnlyList<string> Features = ["modifiers", "char", "nudge", "app"];

    /// <summary>A locked modifier is let go of this long after the last key, click or scroll with it.</summary>
    public static readonly TimeSpan ModifierLinger = TimeSpan.FromMilliseconds(1200);

    /// <summary>Events a second before pointer movement is dropped (phones send 60–120 a second at most).</summary>
    public const int MaxEventsPerSecond = 400;

    private readonly IInputInjector _injector;
    private readonly Func<string?> _gate;
    private readonly Action<string, string> _log;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly PendingReleases _releases;
    private readonly HashSet<PointerButton> _held = [];

    /// <summary>Modifiers held for the phone now, in the order they were pressed.</summary>
    private readonly List<ushort> _modifiers = [];
    private long _modifiersUsed;
    private bool _keyPressedWithModifiers;
    private readonly Counts _counts = new();
    private InputProbe _probe = InputProbe.Clear;
    private long _probedAt = long.MinValue;
    private long _lastMessage;
    private long _windowStart;
    private int _windowEvents;
    private string? _sentState;
    private bool _debug;
    private long _injected;

    /// <param name="gate">The PC's own reasons to refuse phone input now (<c>phone_input_off</c>, <c>safe_mode</c>, <c>local_input</c>), or null.</param>
    /// <param name="log">Writes one command log line: what, result.</param>
    /// <param name="releases">Shared by the PC's connections, so a release Windows dropped is retried after this one ended.</param>
    public TouchpadSession(IInputInjector injector, Func<string?> gate, Action<string, string> log, ILogger? logger = null,
        TimeProvider? time = null, PendingReleases? releases = null)
    {
        _injector = injector;
        _gate = gate;
        _log = log;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _releases = releases ?? new PendingReleases(injector, _time);
        _lastMessage = _time.GetTimestamp();
        _windowStart = _lastMessage;
    }

    /// <summary>Mouse buttons held by this connection now.</summary>
    public IReadOnlyCollection<PointerButton> Held => _held.ToList();

    /// <summary>Modifier keys held by this connection now.</summary>
    public IReadOnlyCollection<ushort> HeldModifiers => _modifiers.ToList();

    public long Injected => _injected;

    /// <summary>What the PC sends first.</summary>
    public IReadOnlyList<object> Start()
    {
        var screen = _injector.Screen;
        return
        [
            new { t = "hello", v = ProtocolVersion, screen = new { w = screen.Width, h = screen.Height }, elevated = _injector.Elevated, features = Features },
            StatusMessage(Evaluate(force: true)),
        ];
    }

    /// <summary>Handles one message from the phone; returns what to send back.</summary>
    public IReadOnlyList<object> Handle(string text)
    {
        var received = _time.GetUtcNow();
        _lastMessage = _time.GetTimestamp();
        var replies = new List<object>();
        JsonElement message;
        try
        {
            using var document = JsonDocument.Parse(text);
            message = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            replies.Add(Error("invalid", "not JSON"));
            return replies;
        }

        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("t", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
        {
            replies.Add(Error("invalid", "no type"));
            return replies;
        }

        var type = typeElement.GetString()!;
        long? seq = message.TryGetProperty("i", out var i) && i.TryGetInt64(out var n) ? n : null;
        if (type == "ping")
        {
            var status = Evaluate(force: false);
            replies.AddRange(StatusIfChanged(status));
            replies.Add(new { t = "pong", i = seq, injected = _injected, state = status.Reason is null ? "ok" : "blocked", reason = status.Reason });
            return replies;
        }

        if (type == "hello")
        {
            _debug = message.TryGetProperty("debug", out var d) && d.ValueKind == JsonValueKind.True;
            _logger.LogInformation("Touchpad: debug trace {State}", _debug ? "on" : "off");
            return replies;
        }

        if (!TakeEventBudget(type))
        {
            return replies;
        }

        string result;
        try
        {
            result = Apply(type, message, replies);
        }
        catch (FormatException e)
        {
            replies.Add(Error("invalid", e.Message));
            result = "invalid";
        }

        if (_debug)
        {
            var done = _time.GetUtcNow();
            _logger.LogDebug("Touchpad trace {Seq}: {Type} received {Received:HH:mm:ss.fff}, done {Done:HH:mm:ss.fff}: {Result}",
                seq, type, received.ToLocalTime(), done.ToLocalTime(), result);
            replies.Add(new
            {
                t = "trace",
                i = seq,
                type,
                rx = received.ToUnixTimeMilliseconds(),
                done = done.ToUnixTimeMilliseconds(),
                result,
                window = _probe.Window,
            });
        }

        replies.AddRange(StatusIfChanged(Evaluate(force: false)));
        return replies;
    }

    /// <summary>
    /// Called a few times a second: lets go of held buttons when the phone went quiet or the PC started refusing input
    /// (real mouse used, emergency stop), and reports a changed status.
    /// </summary>
    public IReadOnlyList<object> Poll()
    {
        var replies = new List<object>();
        LetGoOfIdleModifiers();
        if (_held.Count + _modifiers.Count > 0 && _time.GetElapsedTime(_lastMessage) >= QuietRelease)
        {
            var released = ReleaseAll("phone went quiet");
            replies.Add(new { t = "released", what = released, why = "quiet" });
        }

        replies.AddRange(StatusIfChanged(Evaluate(force: false)));
        return replies;
    }

    /// <summary>Lets go of every button and modifier key this connection holds. Returns what was let go of.</summary>
    public IReadOnlyList<string> ReleaseAll(string why)
    {
        if (_held.Count + _modifiers.Count == 0)
        {
            return [];
        }

        var released = new List<string>();
        foreach (var button in _held.ToList())
        {
            _releases.Release(button);
            released.Add(Name(button) + " button");
        }

        _held.Clear();
        released.AddRange(_modifiers.Select(m => KeyCombos.ModifierName(m) + " key"));
        ReleaseModifiers();
        _log("input.release", why + ": let go of " + string.Join(", ", released));
        _logger.LogInformation("Touchpad: {Why}; let go of {Released}", why, string.Join(", ", released));
        return released;
    }

    /// <summary>For the command log when the connection ends.</summary>
    public string Summary() => _counts.ToString();

    private string Apply(string type, JsonElement message, List<object> replies)
    {
        switch (type)
        {
            case "move":
            {
                var dx = Int(message, "dx", -MaxMove, MaxMove);
                var dy = Int(message, "dy", -MaxMove, MaxMove);
                _counts.Moves++;
                return Inject(() => _injector.Move(dx, dy), null);
            }

            case "abs":
            {
                var x = Fraction(message, "x");
                var y = Fraction(message, "y");
                _counts.Moves++;
                return Inject(() => _injector.MoveTo(x, y), null);
            }

            case "scroll":
            {
                var v = message.TryGetProperty("v", out _) ? Int(message, "v", -MaxWheel, MaxWheel) : 0;
                var h = message.TryGetProperty("h", out _) ? Int(message, "h", -MaxWheel, MaxWheel) : 0;
                _counts.Scrolls++;
                return v == 0 && h == 0 ? "ok" : Inject(() => _injector.Wheel(v, h), null, Modifiers(message));
            }

            case "nudge":
            {
                var dx = Int(message, "dx", -MaxNudge, MaxNudge);
                var dy = Int(message, "dy", -MaxNudge, MaxNudge);
                _counts.Moves++;
                return Inject(() => _injector.Nudge(dx, dy), null);
            }

            case "button":
            {
                var button = Button(message);
                var down = message.TryGetProperty("down", out var d) && d.ValueKind == JsonValueKind.True;
                _counts.Clicks++;
                if (down)
                {
                    if (_held.Contains(button))
                    {
                        return "ok";
                    }

                    // The modifiers stay down for the whole drag (Ctrl+drag copies where it is dropped).
                    var result = Inject(
                        () =>
                        {
                            _releases.Forget(button);
                            var pressed = _injector.Button(button, true);
                            if (pressed)
                            {
                                _held.Add(button);
                            }

                            return pressed;
                        },
                        "input.button " + With(message) + Name(button) + " down",
                        Modifiers(message));
                    return result;
                }

                if (!_held.Remove(button))
                {
                    return "ok";
                }

                // Letting go is always sent, blocked or not: never leave a button held.
                var ok = _releases.Release(button);
                if (_held.Count == 0 && !Modifiers(message).Keep)
                {
                    ReleaseModifiers();
                }

                _log($"input.button {Name(button)} up", ok ? "ok" : "failed");
                return ok ? "ok" : "failed";
            }

            case "click":
            {
                var button = Button(message);
                var count = message.TryGetProperty("n", out _) ? Int(message, "n", 1, 3) : 1;
                _counts.Clicks++;
                return Inject(
                    () =>
                    {
                        var ok = true;
                        for (var c = 0; c < count; c++)
                        {
                            ok &= _injector.Button(button, true);
                            ok &= _injector.Button(button, false);
                        }

                        return ok;
                    },
                    "input.click " + With(message) + (count == 1 ? Name(button) : $"{Name(button)} ×{count}"),
                    Modifiers(message));
            }

            case "key":
            {
                var name = message.TryGetProperty("k", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                if (!KeyCombos.TryParse(name, out var keys, out var error))
                {
                    replies.Add(error == "ctrl_alt_del"
                        ? Error("ctrl_alt_del", "Windows only accepts Ctrl+Alt+Del from a real keyboard. Use ctrl+shift+esc for Task Manager.")
                        : Error("unknown_key", name));
                    _log("input.key " + Clean(name), "refused: " + error);
                    return "refused: " + error;
                }

                var modifiers = Modifiers(message);
                if (IsCtrlAltDel(keys, modifiers.Keys))
                {
                    replies.Add(Error("ctrl_alt_del", "Windows only accepts Ctrl+Alt+Del from a real keyboard. Use ctrl+shift+esc for Task Manager."));
                    _log("input.key " + With(message) + Clean(name), "refused: ctrl_alt_del");
                    return "refused: ctrl_alt_del";
                }

                _counts.Keys++;
                return Inject(() => PressCombo(keys), "input.key " + With(message) + name!.ToLowerInvariant(), modifiers);
            }

            // A letter typed on the phone's keyboard while a modifier is on: the key for it on this PC's keyboard layout,
            // so Ctrl+Z is undo wherever Z sits. Logged without the character: with only Shift on it is typed text.
            case "char":
            {
                var raw = message.TryGetProperty("c", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
                if (raw.Length != 1 || char.IsControl(raw[0]))
                {
                    throw new FormatException("c");
                }

                var modifiers = Modifiers(message);
                _counts.Keys++;
                return Inject(() => PressCharacter(raw[0]), "input.key " + With(message) + "(typed)", modifiers);
            }

            case "text":
            {
                var raw = message.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                if (raw.Length is 0 or > MaxText)
                {
                    throw new FormatException("s");
                }

                _counts.TextMessages++;
                _counts.Characters += raw.Length;

                // Typed text is never logged, only its length (it may be a password).
                return Inject(() => TypeText(raw), $"input.text ({raw.Length} characters)", NoModifiers);
            }

            case "release":
            {
                var released = ReleaseAll("phone asked");
                replies.Add(new { t = "released", what = released, why = "asked" });
                return "ok";
            }

            default:
                replies.Add(Error("unknown_type", type));
                return "unknown_type";
        }
    }

    private bool PressCombo(IReadOnlyList<ushort> keys)
    {
        var ok = true;
        var press = keys.Where(k => !_modifiers.Contains(k)).ToList(); // a sticky modifier is down already
        foreach (var key in press)
        {
            _releases.Forget(key);
            ok &= _injector.Key(key, true);
        }

        for (var k = press.Count - 1; k >= 0; k--)
        {
            ok &= _releases.Release(press[k]);
        }

        _keyPressedWithModifiers = true;
        return ok;
    }

    private bool PressCharacter(char character)
    {
        // The phone's keyboard may send a capital at the start of a sentence: Ctrl+Z must not become Ctrl+Shift+Z.
        if (_injector.KeyFor(char.ToLowerInvariant(character)) is not { } stroke)
        {
            return _injector.Text(character.ToString()); // no key for it here (an emoji): type it as it is
        }

        var keys = new List<ushort>();
        if (stroke.AltGr)
        {
            keys.Add(KeyCombos.Control);
            keys.Add(KeyCombos.Alt);
        }

        if (stroke.Shift)
        {
            keys.Add(KeyCombos.Shift);
        }

        keys.Add(stroke.Key);
        return PressCombo(keys);
    }

    // ---- Sticky modifiers ----

    private static readonly (IReadOnlyList<ushort> Keys, bool Keep) NoModifiers = ([], false);

    /// <summary>The message's modifiers (<c>"m": ["ctrl", "shift"]</c>) and whether they are locked on the phone (<c>keep</c>).</summary>
    private static (IReadOnlyList<ushort> Keys, bool Keep) Modifiers(JsonElement message)
    {
        if (!message.TryGetProperty("m", out var list) || list.ValueKind == JsonValueKind.Null)
        {
            return NoModifiers;
        }

        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 4)
        {
            throw new FormatException("m");
        }

        var keys = new List<ushort>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !KeyCombos.TryParseModifier(item.GetString(), out var key))
            {
                throw new FormatException("m");
            }

            if (!keys.Contains(key))
            {
                keys.Add(key);
            }
        }

        return (keys, message.TryGetProperty("keep", out var keep) && keep.ValueKind == JsonValueKind.True);
    }

    /// <summary>"ctrl+shift+", for the log.</summary>
    private static string With(JsonElement message) =>
        string.Concat(Modifiers(message).Keys.Select(k => KeyCombos.ModifierName(k) + "+"));

    private static bool IsCtrlAltDel(IReadOnlyList<ushort> keys, IReadOnlyList<ushort> modifiers)
    {
        var all = keys.Concat(modifiers).ToHashSet();
        return all.Contains(KeyCombos.Control) && all.Contains(KeyCombos.Alt) && all.Contains(0x2E);
    }

    /// <summary>Holds exactly these modifiers: lets go of the others, presses what's missing.</summary>
    private void HoldModifiers(IReadOnlyList<ushort> wanted)
    {
        if (_modifiers.Any(m => !wanted.Contains(m)))
        {
            ReleaseModifiers(wanted);
        }

        foreach (var key in wanted.Where(k => !_modifiers.Contains(k)))
        {
            if (_modifiers.Count == 0)
            {
                _keyPressedWithModifiers = false;
            }

            _releases.Forget(key);
            _modifiers.Add(key); // before pressing: whatever happens next, it is let go of
            _injector.Key(key, true);
        }
    }

    private void ReleaseModifiers(IReadOnlyList<ushort>? except = null)
    {
        if (_modifiers.Count == 0)
        {
            return;
        }

        if (!_keyPressedWithModifiers && (_modifiers.Contains(KeyCombos.Alt) || _modifiers.Contains(KeyCombos.Win)))
        {
            // Only clicked or scrolled with Alt or Win: without this, letting go would open the menu bar or Start.
            _injector.Key(KeyCombos.Unassigned, true);
            _injector.Key(KeyCombos.Unassigned, false);
            _keyPressedWithModifiers = true;
        }

        for (var i = _modifiers.Count - 1; i >= 0; i--)
        {
            if (except?.Contains(_modifiers[i]) != true)
            {
                _releases.Release(_modifiers[i]);
                _modifiers.RemoveAt(i);
            }
        }
    }

    /// <summary>A locked modifier with nothing done for a moment is let go of; the next key or click presses it again.</summary>
    private void LetGoOfIdleModifiers()
    {
        if (_modifiers.Count > 0 && _held.Count == 0 && _time.GetElapsedTime(_modifiersUsed) >= ModifierLinger)
        {
            ReleaseModifiers();
        }
    }

    private bool TypeText(string raw)
    {
        var ok = true;
        var chunk = new StringBuilder();
        void Flush()
        {
            if (chunk.Length > 0)
            {
                ok &= _injector.Text(chunk.ToString());
                chunk.Clear();
            }
        }

        foreach (var c in raw)
        {
            if (c == '\n')
            {
                Flush();
                ok &= PressCombo([0x0D]);
            }
            else if (c == '\t')
            {
                Flush();
                ok &= PressCombo([0x09]);
            }
            else if (!char.IsControl(c))
            {
                chunk.Append(c);
            }
        }

        Flush();
        return ok;
    }

    /// <summary>
    /// Sends input unless the PC refuses it now; logs discrete actions. Returns "ok", "blocked: reason" or "failed".
    /// <paramref name="modifiers"/>: held around it (null: pointer movement, which leaves the modifiers as they are).
    /// </summary>
    private string Inject(Func<bool> send, string? logWhat, (IReadOnlyList<ushort> Keys, bool Keep)? modifiers = null)
    {
        var status = Evaluate(force: false);
        string result;
        if (status.Reason is { } reason)
        {
            _counts.Blocked++;
            result = "blocked: " + reason;
        }
        else
        {
            // Something else during a drag (a scroll) keeps the drag's modifiers.
            if (modifiers is { } m && (_held.Count == 0 || m.Keys.Count > 0))
            {
                HoldModifiers(m.Keys);
            }

            if (send())
            {
                _injected++;
                result = "ok";
            }
            else
            {
                _counts.Failed++;
                result = "failed";
            }

            if (modifiers is { } used)
            {
                _modifiersUsed = _time.GetTimestamp();
                if (!used.Keep && _held.Count == 0)
                {
                    ReleaseModifiers();
                }
            }
        }

        if (logWhat is not null)
        {
            _log(logWhat, result);
        }

        return result;
    }

    private (string? Reason, string? Detail) Evaluate(bool force)
    {
        var own = _gate();
        if (own is not null)
        {
            if (_held.Count + _modifiers.Count > 0)
            {
                ReleaseAll(own switch
                {
                    "local_input" => "the PC's own mouse or keyboard was used",
                    _ => "phone input switched off on the PC",
                });
            }

            return (own, null);
        }

        var now = _time.GetTimestamp();
        if (force || _time.GetElapsedTime(_probedAt, now) >= ProbeReuse)
        {
            try
            {
                _probe = _injector.Probe();
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Touchpad: couldn't check the window in front");
                _probe = InputProbe.Clear;
            }

            _probedAt = now;
        }

        if (_probe.BlockedReason is not null)
        {
            ReleaseModifiers(); // Windows may drop this now: it is sent again once the window in front takes input
        }

        return (_probe.BlockedReason, _probe.Window);
    }

    private IEnumerable<object> StatusIfChanged((string? Reason, string? Detail) status)
    {
        var key = status.Reason + "|" + status.Detail;
        if (key == _sentState)
        {
            return [];
        }

        return [StatusMessage(status)];
    }

    private object StatusMessage((string? Reason, string? Detail) status)
    {
        _sentState = status.Reason + "|" + status.Detail;
        if (status.Reason is { } reason)
        {
            _logger.LogInformation("Touchpad input blocked: {Reason} {Window}", reason, status.Detail);
        }

        return new
        {
            t = "status",
            state = status.Reason is null ? "ok" : "blocked",
            reason = status.Reason,
            window = status.Detail,
            elevated = _injector.Elevated,
            injected = _injected,
        };
    }

    private bool TakeEventBudget(string type)
    {
        var now = _time.GetTimestamp();
        if (_time.GetElapsedTime(_windowStart, now) >= TimeSpan.FromSeconds(1))
        {
            _windowStart = now;
            _windowEvents = 0;
        }

        _windowEvents++;

        // Over budget: drop pointer movement and scrolling only; buttons and keys always go through.
        return _windowEvents <= MaxEventsPerSecond || type is not ("move" or "abs" or "scroll");
    }

    private static object Error(string error, string? detail) => new { t = "error", error, detail };

    private static PointerButton Button(JsonElement message) =>
        (message.TryGetProperty("b", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : "left") switch
        {
            "left" => PointerButton.Left,
            "right" => PointerButton.Right,
            "middle" => PointerButton.Middle,
            _ => throw new FormatException("b"),
        };

    private static int Int(JsonElement message, string name, int min, int max)
    {
        if (message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            && !double.IsNaN(number))
        {
            return (int)Math.Clamp(Math.Round(number), min, max);
        }

        throw new FormatException(name);
    }

    private static double Fraction(JsonElement message, string name)
    {
        if (message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            && !double.IsNaN(number))
        {
            return Math.Clamp(number, 0, 1);
        }

        throw new FormatException(name);
    }

    private static string Name(PointerButton button) => button.ToString().ToLowerInvariant();

    private static string Clean(string? name) =>
        name is null ? "(none)" : new string(name.Where(c => !char.IsControl(c)).Take(KeyCombos.MaxNameLength).ToArray());

    private sealed class Counts
    {
        public int Moves { get; set; }

        public int Scrolls { get; set; }

        public int Clicks { get; set; }

        public int Keys { get; set; }

        public int TextMessages { get; set; }

        public int Characters { get; set; }

        public int Blocked { get; set; }

        public int Failed { get; set; }

        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{Moves} moves, {Scrolls} scrolls, {Clicks} button events, {Keys} keys, {TextMessages} texts ({Characters} characters), {Blocked} blocked, {Failed} failed");
    }
}
