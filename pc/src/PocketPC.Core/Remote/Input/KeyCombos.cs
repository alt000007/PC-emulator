namespace PocketPC.Core.Remote.Input;

/// <summary>
/// The keys and shortcuts the phone's touchpad screen can send, by name: <c>enter</c>, <c>alt+tab</c>,
/// <c>ctrl+shift+esc</c>. A shortcut is pressed and let go of in one go on the PC, so nothing stays held if the
/// connection drops halfway. Ctrl+Alt+Del can't be sent by any program (Windows reserves it for the keyboard itself).
/// </summary>
public static class KeyCombos
{
    public const ushort Shift = 0x10;
    public const ushort Control = 0x11;
    public const ushort Alt = 0x12;
    public const ushort Win = 0x5B;

    public const int MaxNameLength = 40;

    private static readonly Dictionary<string, ushort> Modifiers = new(StringComparer.Ordinal)
    {
        ["ctrl"] = Control,
        ["alt"] = Alt,
        ["shift"] = Shift,
        ["win"] = Win,
    };

    private static readonly Dictionary<string, ushort> Keys = BuildKeys();

    /// <summary>Keys Windows needs flagged as "extended" (the arrows and the block above them, the Windows and menu keys).</summary>
    public static bool IsExtended(ushort vk) => vk is >= 0x21 and <= 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90;

    /// <summary>
    /// Parses a key or shortcut name. Returns the modifiers (in press order) and the key, or an error: <c>ctrl_alt_del</c>
    /// for Ctrl+Alt+Del, <c>unknown_key</c> otherwise.
    /// </summary>
    public static bool TryParse(string? name, out IReadOnlyList<ushort> keys, out string? error)
    {
        keys = [];
        error = "unknown_key";
        if (name is not { Length: > 0 and <= MaxNameLength })
        {
            return false;
        }

        var parts = name.ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries);
        var modifiers = new List<ushort>();
        ushort? key = null;
        foreach (var part in parts)
        {
            if (Modifiers.TryGetValue(part, out var modifier))
            {
                if (modifiers.Contains(modifier))
                {
                    return false;
                }

                modifiers.Add(modifier);
            }
            else if (key is null && Keys.TryGetValue(part, out var k))
            {
                key = k;
            }
            else
            {
                return false;
            }
        }

        if (modifiers.Contains(Control) && modifiers.Contains(Alt) && key is 0x2E)
        {
            error = "ctrl_alt_del";
            return false;
        }

        // A modifier alone is only useful for Windows (opens Start).
        if (key is null)
        {
            if (modifiers is [Win])
            {
                keys = [Win];
                error = null;
                return true;
            }

            return false;
        }

        modifiers.Add(key.Value);
        keys = modifiers;
        error = null;
        return true;
    }

    private static Dictionary<string, ushort> BuildKeys()
    {
        var keys = new Dictionary<string, ushort>(StringComparer.Ordinal)
        {
            ["esc"] = 0x1B,
            ["escape"] = 0x1B,
            ["enter"] = 0x0D,
            ["tab"] = 0x09,
            ["backspace"] = 0x08,
            ["delete"] = 0x2E,
            ["del"] = 0x2E,
            ["insert"] = 0x2D,
            ["space"] = 0x20,
            ["up"] = 0x26,
            ["down"] = 0x28,
            ["left"] = 0x25,
            ["right"] = 0x27,
            ["home"] = 0x24,
            ["end"] = 0x23,
            ["pageup"] = 0x21,
            ["pagedown"] = 0x22,
            ["printscreen"] = 0x2C,
            ["menu"] = 0x5D,
        };

        for (var i = 1; i <= 12; i++)
        {
            keys["f" + i] = (ushort)(0x70 + i - 1);
        }

        for (var c = 'a'; c <= 'z'; c++)
        {
            keys[c.ToString()] = (ushort)char.ToUpperInvariant(c);
        }

        for (var d = '0'; d <= '9'; d++)
        {
            keys[d.ToString()] = d;
        }

        return keys;
    }
}
