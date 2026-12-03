using System.Text.Json;

namespace PocketPC.Core.Remote.Sound;

/// <summary>An output privacy mode muted, and whether it was muted already (then it stays muted afterwards).</summary>
public sealed class HeldOutput
{
    public string Name { get; set; } = "";

    public bool WasMuted { get; set; }
}

/// <summary>
/// sound.json: the volume cap, which outputs count as "the room", and the room outputs privacy mode is keeping muted
/// (with what to put back). Saved on every change, atomically.
/// </summary>
public sealed class SoundSettings
{
    public const int DefaultCap = 40;
    public const int MinCap = 5;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>When on, the room's outputs never go above <see cref="CapPercent"/>.</summary>
    public bool CapEnabled { get; set; }

    public int CapPercent { get; set; } = DefaultCap;

    /// <summary>Per-output answer to "does the room hear this?", when it differs from the automatic guess.</summary>
    public Dictionary<string, bool> Room { get; set; } = new(StringComparer.Ordinal);

    /// <summary>While privacy mode keeps the room muted: each muted output and its mute state before. Null otherwise.</summary>
    public Dictionary<string, HeldOutput>? Hold { get; set; }

    /// <summary>Set when sound.json couldn't be read (defaults are used; the next save replaces it).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LoadError { get; private set; }

    public static SoundSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var settings = JsonSerializer.Deserialize<SoundSettings>(File.ReadAllText(path), Options) ?? new SoundSettings();
                settings.CapPercent = Math.Clamp(settings.CapPercent, MinCap, 100);
                settings.Room = new Dictionary<string, bool>(settings.Room ?? [], StringComparer.Ordinal);
                if (settings.Hold is not null)
                {
                    settings.Hold = new Dictionary<string, HeldOutput>(settings.Hold, StringComparer.Ordinal);
                }

                return settings;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new SoundSettings { LoadError = e.Message };
        }

        return new SoundSettings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, path, overwrite: true);
    }
}
