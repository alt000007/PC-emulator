namespace PocketPC.Core;

/// <summary>Where the companion keeps its files (default: %LOCALAPPDATA%\PocketPC).</summary>
public sealed class CompanionPaths(string root)
{
    public static CompanionPaths Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketPC"));

    public string Root { get; } = root;

    public string Settings => Path.Combine(Root, "settings.json");

    public string Devices => Path.Combine(Root, "devices.json");

    /// <summary>Encrypted (DPAPI) PKCS#12 with the companion's TLS key.</summary>
    public string ServerCertificate => Path.Combine(Root, "server-identity.bin");

    /// <summary>Encrypted (DPAPI) Sunshine admin login.</summary>
    public string SunshineCredentials => Path.Combine(Root, "sunshine-login.bin");

    public string Log => Path.Combine(Root, "companion.log");

    /// <summary>Every Remote command a phone sent (time, phone, action, result). Rotated, 5 × 1 MB.</summary>
    public string CommandLog => Path.Combine(Root, "commands.log");

    /// <summary>Privacy mode: per-monitor method choices and, while it's on, the values to restore.</summary>
    public string Privacy => Path.Combine(Root, "privacy.json");

    /// <summary>Sound: the volume cap, which outputs the room hears and, while privacy mode mutes them, what to unmute.</summary>
    public string Sound => Path.Combine(Root, "sound.json");

    /// <summary>Power: keep awake and when its timer ends.</summary>
    public string Power => Path.Combine(Root, "power.json");

    /// <summary>Presets (Away, Night, Normal), schedules and the last preset applied.</summary>
    public string Presets => Path.Combine(Root, "presets.json");

    /// <summary>Status panel settings: whether Peek is allowed (off by default).</summary>
    public string Status => Path.Combine(Root, "status.json");
}
