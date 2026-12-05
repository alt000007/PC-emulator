using System.Globalization;
using System.Text.Json;

namespace PocketPC.Core.Remote.Status;

/// <summary>
/// LibreHardwareMonitor's sensor tree as its "Remote Web Server" serves it (<c>http://127.0.0.1:8085/data.json</c>):
/// nested nodes with <c>Text</c>, <c>Value</c> ("45.0 °C", or "45,0 °C" in languages with a decimal comma),
/// <c>ImageURL</c> (the hardware's icon, e.g. <c>images_icon/cpu.png</c>), and on sensors <c>SensorId</c>
/// (e.g. <c>/amdcpu/0/temperature/2</c>) and <c>Type</c>. Only reading; nothing is sent to LibreHardwareMonitor.
/// </summary>
public static class LhmData
{
    /// <summary>CPU temperature sensor names, best first (AMD, then Intel, then averages).</summary>
    public static readonly IReadOnlyList<string> CpuNames =
        ["Core (Tctl/Tdie)", "CPU Package", "Core (Tdie)", "Core (Tctl)", "Package", "Core Max", "Core Average"];

    /// <summary>What the tree says about the CPU temperature.</summary>
    public sealed record CpuReading(double? Celsius, string? Sensor, bool CpuFound, int TemperatureSensors);

    /// <summary>Finds the CPU's temperature in a data.json tree. Never throws on unexpected content.</summary>
    public static CpuReading CpuTemperature(JsonElement root)
    {
        var cpuFound = false;
        var readings = new List<(string Name, double Value)>();
        Walk(root, inCpu: false, depth: 0);

        if (readings.Count == 0)
        {
            return new CpuReading(null, null, cpuFound, 0);
        }

        foreach (var name in CpuNames)
        {
            var match = readings.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            if (match.Name is not null)
            {
                return new CpuReading(match.Value, match.Name, true, readings.Count);
            }
        }

        var hottest = readings.MaxBy(r => r.Value);
        return new CpuReading(hottest.Value, hottest.Name, true, readings.Count);

        void Walk(JsonElement node, bool inCpu, int depth)
        {
            if (node.ValueKind != JsonValueKind.Object || depth > 12)
            {
                return;
            }

            var image = Text(node, "ImageURL") ?? "";
            var sensorId = Text(node, "SensorId") ?? "";
            var isCpu = inCpu || image.EndsWith("cpu.png", StringComparison.OrdinalIgnoreCase);
            cpuFound |= isCpu;

            var isTemperature = string.Equals(Text(node, "Type"), "Temperature", StringComparison.OrdinalIgnoreCase)
                || sensorId.Contains("/temperature/", StringComparison.OrdinalIgnoreCase);
            var isCpuSensor = isCpu || sensorId.StartsWith("/amdcpu", StringComparison.OrdinalIgnoreCase)
                || sensorId.StartsWith("/intelcpu", StringComparison.OrdinalIgnoreCase);
            if (isTemperature && isCpuSensor && Text(node, "Text") is { } name && Celsius(Text(node, "Value")) is { } value)
            {
                readings.Add((name, value));
            }

            if (node.TryGetProperty("Children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    Walk(child, isCpu, depth + 1);
                }
            }
        }
    }

    /// <summary>"45.0 °C" or "45,0 °C" → 45.0; null when it isn't a plausible temperature.</summary>
    public static double? Celsius(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var number = new string(text.TakeWhile(c => char.IsDigit(c) || c is '.' or ',' or '-' or ' ').ToArray()).Trim().Replace(',', '.');
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is > 0 and < 150
            ? value
            : null;
    }

    private static string? Text(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
