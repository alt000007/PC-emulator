using System.Text.Json;

namespace PocketPC.Core.Remote.Safety;

/// <summary>
/// safety.json: what phones may do with the PC's mouse and keyboard while streaming, and the ways back. The defaults
/// are the safe ones a reset goes back to. Every value is clamped when read, so a hand-edited or damaged file can't
/// switch a protection off by accident.
/// </summary>
public sealed class SafetySettings
{
    public const int DefaultLocalPauseSeconds = 3;
    public const int MinLocalPauseSeconds = 1;
    public const int MaxLocalPauseSeconds = 30;

    public const int DefaultIdleReleaseSeconds = 5;
    public const int MinIdleReleaseSeconds = 1;
    public const int MaxIdleReleaseSeconds = 60;

    /// <summary>Screens a phone left dark come back after this long without a phone. 0 = never.</summary>
    public const int DefaultDisplayAutoRestoreMinutes = 60;
    public const int MinDisplayAutoRestoreMinutes = 5;
    public const int MaxDisplayAutoRestoreMinutes = 24 * 60;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Phones may control the mouse, keyboard and controllers while streaming.</summary>
    public bool PhoneInput { get; set; } = true;

    /// <summary>Phones may show their on-screen controller (touch gamepad) while streaming.</summary>
    public bool OverlayAllowed { get; set; } = true;

    /// <summary>Touching the PC's own mouse or keyboard pauses the phone's input (and lets go of what it held).</summary>
    public bool LocalInputWins { get; set; } = true;

    /// <summary>How long the phone's input stays paused after the last real mouse or keyboard input.</summary>
    public int LocalPauseSeconds { get; set; } = DefaultLocalPauseSeconds;

    /// <summary>A phone that sends nothing for this long lets go of every key and button it held.</summary>
    public int IdleReleaseSeconds { get; set; } = DefaultIdleReleaseSeconds;

    /// <summary>Minutes after the last phone disconnected with the screens dark before they come back by themselves (0 = never).</summary>
    public int DisplayAutoRestoreMinutes { get; set; } = DefaultDisplayAutoRestoreMinutes;

    /// <summary>
    /// Shutting down, restarting, Peek, the touchpad and turning phone input on ask for the passkey again when the last
    /// unlock is more than 2 minutes old.
    /// </summary>
    public bool RiskyNeedsPasskey { get; set; } = true;

    /// <summary>
    /// PocketPC asks Windows to run it as administrator at start (a UAC prompt on the PC), so the touchpad also reaches
    /// administrator windows. Off by default: see the README for the trade-off.
    /// </summary>
    public bool RunAsAdmin { get; set; }

    /// <summary>Why something was switched off by itself (emergency hotkey, crash), shown once on the PC and the phone.</summary>
    public string? Notice { get; set; }

    /// <summary>Changes with every new notice, so phones show each one once.</summary>
    public string? NoticeId { get; set; }

    /// <summary>Set when safety.json couldn't be read (safe defaults are used; a copy is kept as safety.json.bad).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LoadError { get; private set; }

    public static SafetySettings Load(string path)
    {
        if (!File.Exists(path))
        {
            return new SafetySettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize<SafetySettings>(File.ReadAllText(path), Options) ?? new SafetySettings();
            settings.Clamp();
            return settings;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try
            {
                File.Copy(path, path + ".bad", overwrite: true);
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
                // Keeping the broken copy is a courtesy; the safe defaults are what matters.
            }

            return new SafetySettings { LoadError = e.Message };
        }
    }

    /// <summary>Whether <paramref name="minutes"/> is a valid auto-restore time (0 = never, or 5 minutes to 24 hours).</summary>
    public static bool IsValidAutoRestore(int minutes) =>
        minutes == 0 || minutes is >= MinDisplayAutoRestoreMinutes and <= MaxDisplayAutoRestoreMinutes;

    public SafetySettings Copy() => (SafetySettings)MemberwiseClone();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(this, Options));
    }

    private void Clamp()
    {
        LocalPauseSeconds = Math.Clamp(LocalPauseSeconds, MinLocalPauseSeconds, MaxLocalPauseSeconds);
        IdleReleaseSeconds = Math.Clamp(IdleReleaseSeconds, MinIdleReleaseSeconds, MaxIdleReleaseSeconds);
        if (!IsValidAutoRestore(DisplayAutoRestoreMinutes))
        {
            DisplayAutoRestoreMinutes = DisplayAutoRestoreMinutes < 0
                ? DefaultDisplayAutoRestoreMinutes
                : Math.Clamp(DisplayAutoRestoreMinutes, MinDisplayAutoRestoreMinutes, MaxDisplayAutoRestoreMinutes);
        }
    }
}
