using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPC.Core.Remote.Privacy;

/// <summary>How privacy mode hides one monitor. <see cref="Auto"/> is a choice only; <see cref="None"/> a result only.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrivacyMethod>))]
public enum PrivacyMethod
{
    /// <summary>Let PocketPC pick the best method for this monitor.</summary>
    [JsonStringEnumMemberName("auto")]
    Auto,

    /// <summary>The monitor's own standby over DDC/CI (D6): black, backlight off.</summary>
    [JsonStringEnumMemberName("off")]
    Off,

    /// <summary>Brightness and contrast 0 over DDC/CI: very dim, never disconnects.</summary>
    [JsonStringEnumMemberName("dim")]
    Dim,

    /// <summary>
    /// A black window that screen capture doesn't see: black, backlight stays on. A fallback that's only used when
    /// chosen for a monitor, never picked by "auto".
    /// </summary>
    [JsonStringEnumMemberName("cover")]
    Cover,

    /// <summary>Dim plus the cover window: content hidden and almost no light. Only when chosen, like <see cref="Cover"/>.</summary>
    [JsonStringEnumMemberName("dimCover")]
    DimCover,

    /// <summary>Nothing can hide this monitor with the methods "auto" may pick (choose the cover window for it).</summary>
    [JsonStringEnumMemberName("none")]
    None,

    /// <summary>
    /// Software dimming: the graphics card's gamma ramp scaled down as far as Windows allows. Screen capture sees the
    /// normal desktop (the ramp is applied after capture), input doesn't undo it, and it works without DDC/CI.
    /// </summary>
    [JsonStringEnumMemberName("gamma")]
    Gamma,

    /// <summary><see cref="Dim"/> plus <see cref="Gamma"/>: the darkest method that keeps the monitor on.</summary>
    [JsonStringEnumMemberName("dimGamma")]
    DimGamma,
}

/// <summary>A monitor as it was just before privacy mode changed it: what to put back, in the monitor's own scale.</summary>
public sealed class SavedMonitor
{
    public string Name { get; set; } = "";

    /// <summary>The method privacy mode used on it.</summary>
    public PrivacyMethod Method { get; set; }

    public uint? Brightness { get; set; }

    public uint? Contrast { get; set; }

    /// <summary>Whether it was on (false: it was already off, so privacy mode leaves it off).</summary>
    public bool? On { get; set; }

    /// <summary>Whether it could be dimmed instead (used if turning it off makes it disconnect).</summary>
    public bool CanDim { get; set; }

    /// <summary>Whether software (gamma) dimming could be used instead.</summary>
    public bool CanGamma { get; set; }

    /// <summary>
    /// The display's gamma ramp before privacy mode (base64 of 768 little-endian 16-bit values: red, green, blue),
    /// so a calibrated ramp is put back exactly. Null when it couldn't be read.
    /// </summary>
    public string? GammaRamp { get; set; }

    /// <summary>The gamma level applied (1 = normal), the darkest Windows accepted. Null until applied.</summary>
    public double? GammaLevel { get; set; }

    public DateTimeOffset AppliedAt { get; set; }
}

/// <summary>One privacy-mode session, saved before anything changes and kept until privacy mode is turned off.</summary>
public sealed class PrivacySession
{
    public DateTimeOffset Since { get; set; }

    /// <summary>Who turned it on: a phone's name, "tray", "hotkey"…</summary>
    public string StartedBy { get; set; } = "";

    public Dictionary<string, SavedMonitor> Monitors { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Whether this session keeps the room muted (the sound module saved what to unmute afterwards).</summary>
    public bool SoundHeld { get; set; }

    /// <summary>Whether this session keeps the RGB lighting off.</summary>
    public bool LightsHeld { get; set; }
}

/// <summary>
/// privacy.json: the per-monitor method choices, monitors known to disconnect when turned off, whether to mute the
/// room and switch the RGB lighting off, and the active session. Written atomically, so a crash or power cut never leaves half a file (and the restore values survive).
/// </summary>
public sealed class PrivacyStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;

    public PrivacyStore(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Options) ?? new Data();
            Methods = new Dictionary<string, PrivacyMethod>(data.Methods, StringComparer.Ordinal);
            DropsWhenOff = new HashSet<string>(data.DropsWhenOff, StringComparer.Ordinal);
            MuteSound = data.MuteSound;
            LightsOff = data.LightsOff;
            Active = data.Active;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Keep the broken file for a look later; start clean rather than refusing to start.
            LoadError = e.Message;
            try
            {
                File.Copy(path, path + ".bad", overwrite: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Set when privacy.json couldn't be read (the companion starts with defaults).</summary>
    public string? LoadError { get; }

    /// <summary>Per-monitor choices other than <see cref="PrivacyMethod.Auto"/>.</summary>
    public Dictionary<string, PrivacyMethod> Methods { get; } = new(StringComparer.Ordinal);

    /// <summary>Monitors that disconnected from Windows when turned off; "auto" dims them instead.</summary>
    public HashSet<string> DropsWhenOff { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether privacy mode also mutes the outputs the room hears (default on).</summary>
    public bool MuteSound { get; set; } = true;

    /// <summary>Whether privacy mode also switches the RGB lighting off (default off).</summary>
    public bool LightsOff { get; set; }

    public PrivacySession? Active { get; set; }

    public PrivacyMethod ChoiceFor(string monitorId) =>
        Methods.TryGetValue(monitorId, out var method) ? method : PrivacyMethod.Auto;

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        var data = new Data { Methods = Methods, DropsWhenOff = [.. DropsWhenOff.Order(StringComparer.Ordinal)], MuteSound = MuteSound, LightsOff = LightsOff, Active = Active };
        File.WriteAllText(temp, JsonSerializer.Serialize(data, Options));
        File.Move(temp, _path, overwrite: true);
    }

    private sealed class Data
    {
        public int Version { get; set; } = 1;

        public Dictionary<string, PrivacyMethod> Methods { get; set; } = [];

        public List<string> DropsWhenOff { get; set; } = [];

        public bool MuteSound { get; set; } = true;

        public bool LightsOff { get; set; }

        public PrivacySession? Active { get; set; }
    }
}
