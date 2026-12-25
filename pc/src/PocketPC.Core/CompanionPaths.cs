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

    /// <summary>
    /// Requests refused before they reached a command (unpaired devices, no session…), limited per address so they can
    /// never push commands out of <see cref="CommandLog"/>. Rotated, 5 × 1 MB.
    /// </summary>
    public string RefusedLog => Path.Combine(Root, Remote.RefusedRequestLog.FileName);

    /// <summary>
    /// Sunshine's certificate fingerprint, remembered so Sunshine's admin password is only ever sent to that
    /// certificate, also when Sunshine's certificate file can't be read (<see cref="Sunshine.SunshineCertificatePin"/>).
    /// </summary>
    public string SunshineCertificate => Path.Combine(Root, "sunshine-certificate.txt");

    /// <summary>Privacy mode: per-monitor method choices and, while it's on, the values to restore.</summary>
    public string Privacy => Path.Combine(Root, "privacy.json");

    /// <summary>
    /// Screens: each monitor's brightness method, the Windows dimming in use (with the colour table and SDR content
    /// brightness to put back), and where PocketPC switched Windows HDR off (so it's switched back on after a crash).
    /// </summary>
    public string Display => Path.Combine(Root, "display.json");

    /// <summary>When PocketPC allowed darker Windows dimming (to tell whether Windows has restarted since).</summary>
    public string GammaRangeChanged => Path.Combine(Root, "darker-dimming-allowed.txt");

    /// <summary>Sound: the volume cap, which outputs the room hears and, while privacy mode mutes them, what to unmute.</summary>
    public string Sound => Path.Combine(Root, "sound.json");

    /// <summary>Power: keep awake and when its timer ends.</summary>
    public string Power => Path.Combine(Root, "power.json");

    /// <summary>Presets (Away, Night, Normal), schedules and the last preset applied.</summary>
    public string Presets => Path.Combine(Root, "presets.json");

    /// <summary>Status panel settings: whether Peek is allowed (off by default).</summary>
    public string Status => Path.Combine(Root, "status.json");

    /// <summary>The phone's quick launcher: the apps, files and websites pinned to it.</summary>
    public string Launcher => Path.Combine(Root, "launcher.json");

    /// <summary>The person's own mouse pointer size, while a phone uses a bigger one (put back at the next start after a crash).</summary>
    public string PointerSize => Path.Combine(Root, "pointer-size.txt");

    /// <summary>Phone input and safety: whether phones may control the mouse and keyboard, the on-screen controller, and the auto-restore.</summary>
    public string Safety => Path.Combine(Root, "safety.json");

    /// <summary>Written while PocketPC runs: tells the next start whether this one ended normally (crash and lockout detection).</summary>
    public string Session => Path.Combine(Root, "session.json");

    /// <summary>The last few versions of the settings files, one folder each.</summary>
    public string Backups => Path.Combine(Root, "backups");

    /// <summary>Sunshine clients the emergency stop disabled for a moment; enabled again at the next start if PocketPC stopped meanwhile.</summary>
    public string SunshineReenable => Path.Combine(Root, "sunshine-reenable.json");

    /// <summary>A reset or restore asked for just before a restart; done before anything is loaded.</summary>
    public string PendingChange => Path.Combine(Root, "pending-change.json");

    /// <summary>
    /// The settings files: backed up, restored and reset. Never the pairing keys (devices.json, server-identity.bin),
    /// the Sunshine login or the logs.
    /// </summary>
    public IReadOnlyList<string> SettingsFiles => [Settings, Safety, Privacy, Display, Sound, Power, Presets, Status, Launcher];
}
