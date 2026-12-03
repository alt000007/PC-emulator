using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPC.Core.Remote.Presets;

/// <summary>
/// What a preset changes. Every field is optional: <c>null</c> leaves that setting as it is.
/// </summary>
public sealed class PresetSettings
{
    /// <summary>Privacy mode on or off.</summary>
    public bool? Privacy { get; set; }

    /// <summary>Brightness of every monitor that can, 0–100.</summary>
    public int? Brightness { get; set; }

    /// <summary>Brightness per monitor id (from "Save current as Normal"); applied after <see cref="Brightness"/>.</summary>
    public Dictionary<string, int>? Monitors { get; set; }

    /// <summary>Volume of the output you hear, 0–100 (the cap still applies).</summary>
    public int? Volume { get; set; }

    /// <summary>Volume cap on or off.</summary>
    public bool? Cap { get; set; }

    /// <summary>The cap's level, 5–100.</summary>
    public int? CapMax { get; set; }

    public bool? KeepAwake { get; set; }

    public bool? NightLight { get; set; }

    public bool? DoNotDisturb { get; set; }

    [JsonIgnore]
    public bool IsEmpty =>
        Privacy is null && Brightness is null && (Monitors is null || Monitors.Count == 0) && Volume is null && Cap is null
        && CapMax is null && KeepAwake is null && NightLight is null && DoNotDisturb is null;

    /// <summary>The built-in presets from the research report: Away, Night and Normal.</summary>
    public static PresetSettings Default(string preset) => preset switch
    {
        PresetStore.Away => new PresetSettings { Privacy = true, Cap = true, CapMax = 20, KeepAwake = true },
        PresetStore.Night => new PresetSettings { Brightness = 30, Cap = true, CapMax = 30, NightLight = true },
        _ => new PresetSettings { Privacy = false, Cap = false, KeepAwake = false, NightLight = false },
    };

    /// <summary>A copy without values out of range (an edited file).</summary>
    internal PresetSettings Sanitized()
    {
        static int? Range(int? value, int min, int max) => value is { } v && v >= min && v <= max ? v : null;
        return new PresetSettings
        {
            Privacy = Privacy,
            Brightness = Range(Brightness, 0, 100),
            Monitors = Monitors?.Where(m => m.Key.Length is > 0 and <= 64 && m.Value is >= 0 and <= 100)
                .Take(PresetStore.MaxMonitors)
                .ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal) is { Count: > 0 } monitors ? monitors : null,
            Volume = Range(Volume, 0, 100),
            Cap = Cap,
            CapMax = Range(CapMax, Sound.SoundSettings.MinCap, 100),
            KeepAwake = KeepAwake,
            NightLight = NightLight,
            DoNotDisturb = DoNotDisturb,
        };
    }

    internal bool SameAs(PresetSettings other) =>
        JsonSerializer.Serialize(this, PresetStore.Compact) == JsonSerializer.Serialize(other, PresetStore.Compact);
}

/// <summary>"Night at 23:00 every day": applies a preset at a time of day on chosen days (PC time).</summary>
public sealed class PresetSchedule
{
    public string Id { get; set; } = "";

    public string Preset { get; set; } = "";

    /// <summary>"HH:mm", 24-hour, in the PC's time zone.</summary>
    public string Time { get; set; } = "23:00";

    /// <summary>Days of the week, 0 = Sunday … 6 = Saturday.</summary>
    public List<int> Days { get; set; } = [0, 1, 2, 3, 4, 5, 6];

    public bool Enabled { get; set; }

    [JsonIgnore]
    public TimeSpan TimeOfDay => TryParseTime(Time, out var time) ? time : TimeSpan.Zero;

    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        return text is { Length: 5 }
            && TimeSpan.TryParseExact(text, @"hh\:mm", CultureInfo.InvariantCulture, out time)
            && time < TimeSpan.FromDays(1);
    }
}

/// <summary>The last preset applied, for the phone ("Night, at 23:00 by the schedule").</summary>
public sealed class AppliedPreset
{
    public string Preset { get; set; } = "";

    public DateTimeOffset At { get; set; }

    public string By { get; set; } = "";

    /// <summary>What couldn't be applied, as "what: error" (e.g. "brightness: privacy_on").</summary>
    public List<string> Skipped { get; set; } = [];
}

/// <summary>presets.json: the three presets, the schedules and the last preset applied. Saved atomically.</summary>
public sealed class PresetStore
{
    public const string Away = "away";
    public const string Night = "night";
    public const string Normal = "normal";
    public const int MaxSchedules = 20;
    public const int MaxMonitors = 16;

    public static readonly IReadOnlyList<string> Ids = [Away, Night, Normal];

    internal static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public Dictionary<string, PresetSettings> Presets { get; set; } = new(StringComparer.Ordinal);

    public List<PresetSchedule> Schedules { get; set; } = [];

    public AppliedPreset? Last { get; set; }

    /// <summary>Set when presets.json couldn't be read (defaults are used; the next save replaces it).</summary>
    [JsonIgnore]
    public string? LoadError { get; private set; }

    /// <summary>
    /// Schedules shipped switched off, so they're easy to find: Night at 23:00 and Normal at 08:00, every day.
    /// </summary>
    public static List<PresetSchedule> DefaultSchedules() =>
    [
        new PresetSchedule { Id = "night", Preset = Night, Time = "23:00", Enabled = false },
        new PresetSchedule { Id = "morning", Preset = Normal, Time = "08:00", Enabled = false },
    ];

    public static PresetStore Load(string path)
    {
        PresetStore store;
        string? error = null;
        try
        {
            store = File.Exists(path)
                ? JsonSerializer.Deserialize<PresetStore>(File.ReadAllText(path), Options) ?? new PresetStore()
                : new PresetStore { Schedules = DefaultSchedules() };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            store = new PresetStore { Schedules = DefaultSchedules() };
            error = e.Message;
        }

        store.Normalize();
        store.LoadError = error;
        return store;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, path, overwrite: true);
    }

    public PresetSettings Get(string preset) => Presets.TryGetValue(preset, out var settings) ? settings : PresetSettings.Default(preset);

    /// <summary>Fills in missing presets, drops unknown ones and broken schedules (an edited or older file).</summary>
    private void Normalize()
    {
        var presets = new Dictionary<string, PresetSettings>(StringComparer.Ordinal);
        foreach (var id in Ids)
        {
            presets[id] = Presets?.TryGetValue(id, out var settings) == true && settings is not null
                ? settings.Sanitized()
                : PresetSettings.Default(id);
        }

        Presets = presets;
        Schedules = (Schedules ?? [])
            .Where(s => s is not null && s.Id is { Length: > 0 and <= 32 } && Ids.Contains(s.Preset) && PresetSchedule.TryParseTime(s.Time, out _))
            .DistinctBy(s => s.Id, StringComparer.Ordinal)
            .Take(MaxSchedules)
            .ToList();
        foreach (var schedule in Schedules)
        {
            schedule.Days = (schedule.Days ?? []).Where(d => d is >= 0 and <= 6).Distinct().Order().ToList();
        }
    }
}
