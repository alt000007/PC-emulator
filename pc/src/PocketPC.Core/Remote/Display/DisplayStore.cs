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
    /// Windows dimming: with the display in SDR, the graphics card's colour table (gamma ramp) scaled down. Works with
    /// any monitor, but only makes the picture darker (never brighter than the monitor's own setting), only as far as
    /// Windows allows, and the backlight stays as it is. Screen capture still sees the normal picture.
    /// With Windows HDR on (which ignores the colour table), Windows' own "SDR content brightness" instead.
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

/// <summary>How Windows dimming changes a screen: depends on whether Windows HDR is on for it.</summary>
public enum DimmingWay
{
    /// <summary>The graphics card's colour table (SDR). Applied after screen capture: the stream stays normal.</summary>
    ColorTable,

    /// <summary>Windows' "SDR content brightness" (HDR on). Screen capture of the HDR desktop may get darker too.</summary>
    SdrWhite,
}

/// <summary>
/// Windows dimming on one monitor, as saved: the level and what it scales (the colour table at 100 %, and Windows'
/// SDR content brightness at 100 % when it was dimmed with HDR on), so both can be put back exactly.
/// </summary>
public sealed class SavedDimming
{
    /// <summary>0 … 1 (1 = not dimmed).</summary>
    public double Level { get; set; } = 1;

    /// <summary>The colour table at 100 % (base64, <see cref="Privacy.GammaRamp.ToBase64"/>), so it can be put back exactly.</summary>
    public string? Base { get; set; }

    /// <summary>
    /// The level the colour table was last written at by PocketPC (null: PocketPC hasn't dimmed the table). A table
    /// that doesn't match it was changed by something else (Night light, a colour tool) and is left alone.
    /// </summary>
    public double? TableLevel { get; set; }

    /// <summary>Windows' SDR content brightness (nits) at 100 %, when this screen was dimmed with HDR on.</summary>
    public int? SdrWhiteBase { get; set; }

    /// <summary>The SDR content brightness PocketPC last set (null: not changed by PocketPC).</summary>
    public int? SdrWhiteSet { get; set; }

    /// <summary>Whether there's anything saved to put back.</summary>
    public bool HasBase => Privacy.GammaRamp.FromBase64(Base) is not null || SdrWhiteBase is > 0;
}

/// <summary>An SDR content brightness to put back once HDR is on again.</summary>
public sealed class PendingSdrWhite
{
    public string Gdi { get; set; } = "";

    /// <summary>What to put back (nits).</summary>
    public int Nits { get; set; }

    /// <summary>What PocketPC had set (nits): only that is put back, not a value someone chose since.</summary>
    public int Set { get; set; }
}

/// <summary>Windows HDR switched off by PocketPC on one screen, and who needs it off ("stream", "privacy").</summary>
public sealed class HdrHold
{
    /// <summary>Windows' name for the display (<c>\\.\DISPLAYn</c>), to switch HDR back on even before a scan.</summary>
    public string Gdi { get; set; } = "";

    public List<string> Owners { get; set; } = [];
}

/// <summary>
/// display.json: each monitor's brightness method, monitors found to ignore brightness over DDC/CI, the lowest
/// Windows dimming Windows accepted, the Windows dimming in use (with the colour table and SDR content brightness to
/// put back), what you said when asked whether dimming showed on the screen, and screens where PocketPC switched
/// Windows HDR off (so it's switched back on even after a crash). Written atomically; a broken file is kept as
/// display.json.bad and the companion starts with defaults.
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
                if (dimming is not null && dimming.HasBase && dimming.Level is >= 0 and < 1)
                {
                    // Files from before HDR-aware dimming: the table was written at the saved level.
                    if (dimming.TableLevel is null && Privacy.GammaRamp.FromBase64(dimming.Base) is not null && dimming.SdrWhiteBase is null)
                    {
                        dimming.TableLevel = dimming.Level;
                    }

                    Dimming[id] = dimming;
                }
            }

            foreach (var (id, pending) in data.SdrWhiteRestore)
            {
                if (pending is { Gdi.Length: > 0, Nits: > 0 })
                {
                    SdrWhiteRestore[id] = pending;
                }
            }

            foreach (var (key, worked) in data.DimmingSeen)
            {
                DimmingSeen[key] = worked;
            }

            foreach (var (id, hold) in data.HdrOff)
            {
                if (hold is { Gdi.Length: > 0 })
                {
                    HdrOff[id] = new HdrHold { Gdi = hold.Gdi, Owners = [.. hold.Owners.Where(o => !string.IsNullOrEmpty(o)).Distinct(StringComparer.Ordinal)] };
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

    /// <summary>
    /// Asked "did the screen get darker?": the answer per monitor and way (<see cref="SeenKey"/>). The PC can't see its
    /// own screen, so for Windows dimming this is the only proof it shows.
    /// </summary>
    public Dictionary<string, bool> DimmingSeen { get; } = new(StringComparer.Ordinal);

    /// <summary>Screens where PocketPC switched Windows HDR off, and for whom.</summary>
    public Dictionary<string, HdrHold> HdrOff { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// An SDR content brightness PocketPC lowered and couldn't put back while HDR was off: put back the next time
    /// HDR is on (if it's still what PocketPC set).
    /// </summary>
    public Dictionary<string, PendingSdrWhite> SdrWhiteRestore { get; } = new(StringComparer.Ordinal);

    public static string SeenKey(string monitorId, DimmingWay way) =>
        monitorId + "|" + (way == DimmingWay.SdrWhite ? "sdrWhite" : "colorTable");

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
                Dimming = Dimming.ToDictionary(
                    d => d.Key,
                    d => (SavedDimming?)new SavedDimming
                    {
                        Level = d.Value.Level,
                        Base = d.Value.Base,
                        TableLevel = d.Value.TableLevel,
                        SdrWhiteBase = d.Value.SdrWhiteBase,
                        SdrWhiteSet = d.Value.SdrWhiteSet,
                    },
                    StringComparer.Ordinal),
                SdrWhiteRestore = SdrWhiteRestore.ToDictionary(
                    r => r.Key, r => (PendingSdrWhite?)new PendingSdrWhite { Gdi = r.Value.Gdi, Nits = r.Value.Nits, Set = r.Value.Set }, StringComparer.Ordinal),
                DimmingSeen = new Dictionary<string, bool>(DimmingSeen, StringComparer.Ordinal),
                HdrOff = HdrOff.ToDictionary(
                    h => h.Key,
                    h => (HdrHold?)new HdrHold { Gdi = h.Value.Gdi, Owners = [.. h.Value.Owners] },
                    StringComparer.Ordinal),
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

        public Dictionary<string, bool> DimmingSeen { get; set; } = [];

        public Dictionary<string, HdrHold?> HdrOff { get; set; } = [];

        public Dictionary<string, PendingSdrWhite?> SdrWhiteRestore { get; set; } = [];
    }
}
