using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPC.Core.Remote.Display;

/// <summary>How a monitor's brightness slider changes the screen. <see cref="Auto"/> is a choice only.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BrightnessMethod>))]
public enum BrightnessMethod
{
    /// <summary>The monitor's own brightness (DDC/CI) when it takes it, otherwise Windows dimming.</summary>
    [JsonStringEnumMemberName("auto")]
    Auto,

    /// <summary>The monitor's own backlight brightness over DDC/CI (VCP 10): the full range, darker and brighter.</summary>
    [JsonStringEnumMemberName("monitor")]
    Monitor,

    /// <summary>
    /// Windows dimming: the graphics card's colour table (gamma ramp) scaled down. Works with any monitor, but only
    /// makes the picture darker (never brighter than the monitor's own setting), only as far as Windows allows, and
    /// the backlight stays as it is. Screen capture still sees the normal picture.
    /// </summary>
    [JsonStringEnumMemberName("windows")]
    Windows,
}

/// <summary>
/// Reads and writes a display's colour table (gamma ramp, see <see cref="Privacy.GammaRamp"/>). The Windows side is
/// the same one privacy mode uses; tests use a fake.
/// </summary>
public interface IGammaControl
{
    /// <summary>Whether colour tables can be read and written on this PC at all.</summary>
    bool GammaSupported { get; }

    /// <summary>The display's colour table, read back from the driver; null when it can't be read.</summary>
    ushort[]? ReadGamma(string gdiDevice);

    /// <summary>Sets the display's colour table. False when Windows or the driver refuses it.</summary>
    bool WriteGamma(string gdiDevice, ushort[] ramp);
}

/// <summary>Windows dimming on one monitor, as saved: the level and the colour table it scales.</summary>
public sealed class SavedDimming
{
    /// <summary>0 … 1 (1 = not dimmed).</summary>
    public double Level { get; set; } = 1;

    /// <summary>The colour table at 100 % (base64, <see cref="Privacy.GammaRamp.ToBase64"/>), so it can be put back exactly.</summary>
    public string? Base { get; set; }
}

/// <summary>
/// display.json: each monitor's brightness method, monitors found to ignore brightness over DDC/CI, the lowest
/// Windows dimming Windows accepted, and the Windows dimming in use (with the colour table to put back). Written
/// atomically; a broken file is kept as display.json.bad and the companion starts with defaults.
/// </summary>
public sealed class DisplayStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string? _path;
    private readonly object _lock = new();

    /// <param name="path">Null: kept in memory only (tests, diagnostics).</param>
    public DisplayStore(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path))
        {
            return;
        }

        try
        {
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Options) ?? new Data();
            foreach (var (id, method) in data.Methods)
            {
                if (method != BrightnessMethod.Auto)
                {
                    Methods[id] = method;
                }
            }

            IgnoresBrightness.UnionWith(data.IgnoresBrightness);
            foreach (var (id, floor) in data.WindowsFloor)
            {
                WindowsFloor[id] = Math.Clamp(floor, 0, 1);
            }

            foreach (var (id, dimming) in data.Dimming)
            {
                if (dimming is not null && Privacy.GammaRamp.FromBase64(dimming.Base) is not null && dimming.Level is >= 0 and < 1)
                {
                    Dimming[id] = dimming;
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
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

    /// <summary>Set when display.json couldn't be read.</summary>
    public string? LoadError { get; }

    /// <summary>Choices other than <see cref="BrightnessMethod.Auto"/>, per monitor id.</summary>
    public Dictionary<string, BrightnessMethod> Methods { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Monitors that refused or ignored brightness over DDC/CI twice in a row: "auto" uses Windows dimming for them
    /// until "Find screens again" or a new choice.
    /// </summary>
    public HashSet<string> IgnoresBrightness { get; } = new(StringComparer.Ordinal);

    /// <summary>The lowest Windows dimming level Windows accepted on a monitor (it refused anything darker).</summary>
    public Dictionary<string, double> WindowsFloor { get; } = new(StringComparer.Ordinal);

    /// <summary>Monitors dimmed through Windows right now (level below 1).</summary>
    public Dictionary<string, SavedDimming> Dimming { get; } = new(StringComparer.Ordinal);

    public BrightnessMethod ChoiceFor(string monitorId) =>
        Methods.TryGetValue(monitorId, out var method) ? method : BrightnessMethod.Auto;

    public void Save()
    {
        if (_path is null)
        {
            return;
        }

        lock (_lock)
        {
            var data = new Data
            {
                Methods = new Dictionary<string, BrightnessMethod>(Methods, StringComparer.Ordinal),
                IgnoresBrightness = [.. IgnoresBrightness.Order(StringComparer.Ordinal)],
                WindowsFloor = new Dictionary<string, double>(WindowsFloor, StringComparer.Ordinal),
                Dimming = Dimming.ToDictionary(d => d.Key, d => (SavedDimming?)new SavedDimming { Level = d.Value.Level, Base = d.Value.Base }, StringComparer.Ordinal),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Options));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private sealed class Data
    {
        public int Version { get; set; } = 1;

        public Dictionary<string, BrightnessMethod> Methods { get; set; } = [];

        public List<string> IgnoresBrightness { get; set; } = [];

        public Dictionary<string, double> WindowsFloor { get; set; } = [];

        public Dictionary<string, SavedDimming?> Dimming { get; set; } = [];
    }
}
