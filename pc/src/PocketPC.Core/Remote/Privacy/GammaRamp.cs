namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// Software dimming through a display's gamma ramp (what <c>SetDeviceGammaRamp</c> takes): 3 × 256 16-bit values,
/// red then green then blue. The ramp is applied by the graphics card on the way to the monitor, after screen capture,
/// so OBS, Sunshine and screenshots still see the normal desktop.
/// <para>
/// Windows refuses ramps that stray too far from normal (unless an administrator changed a registry limit), so
/// privacy mode tries <see cref="Levels"/> from the darkest up and keeps the first one Windows accepts.
/// </para>
/// </summary>
public static class GammaRamp
{
    public const int Length = 3 * 256;

    /// <summary>Levels tried, darkest first (1 = normal brightness).</summary>
    public static IReadOnlyList<double> Levels { get; } = [0.0, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.35, 0.4, 0.45, 0.5, 0.6, 0.7, 0.8];

    /// <summary>The ramp that changes nothing.</summary>
    public static ushort[] Identity()
    {
        var ramp = new ushort[Length];
        for (var i = 0; i < 256; i++)
        {
            var v = (ushort)(i * 257); // 0 … 65535
            ramp[i] = ramp[256 + i] = ramp[512 + i] = v;
        }

        return ramp;
    }

    /// <summary><paramref name="original"/> with every value scaled by <paramref name="level"/> (0 … 1).</summary>
    public static ushort[] Scale(ushort[] original, double level)
    {
        if (original.Length != Length)
        {
            throw new ArgumentException("A gamma ramp has 768 values", nameof(original));
        }

        level = Math.Clamp(level, 0, 1);
        var ramp = new ushort[Length];
        for (var i = 0; i < Length; i++)
        {
            ramp[i] = (ushort)Math.Round(original[i] * level);
        }

        return ramp;
    }

    /// <summary>
    /// Whether two ramps are the same, allowing for the rounding drivers do (they keep 8–12 bits per value).
    /// </summary>
    public static bool Matches(ushort[]? a, ushort[]? b, int tolerance = 1024)
    {
        if (a is null || b is null || a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) > tolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>How bright a ramp is compared to <paramref name="original"/> (1 = same), from the middle and top values.</summary>
    public static double LevelOf(ushort[] ramp, ushort[] original)
    {
        double sum = 0, reference = 0;
        foreach (var channel in new[] { 0, 256, 512 })
        {
            foreach (var i in new[] { 128, 192, 255 })
            {
                sum += ramp[channel + i];
                reference += original[channel + i];
            }
        }

        return reference <= 0 ? 1 : Math.Round(sum / reference, 3);
    }

    public static string ToBase64(ushort[] ramp)
    {
        var bytes = new byte[ramp.Length * 2];
        for (var i = 0; i < ramp.Length; i++)
        {
            bytes[i * 2] = (byte)(ramp[i] & 0xFF);
            bytes[(i * 2) + 1] = (byte)(ramp[i] >> 8);
        }

        return Convert.ToBase64String(bytes);
    }

    /// <summary>Null when the text isn't a saved ramp.</summary>
    public static ushort[]? FromBase64(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(text);
            if (bytes.Length != Length * 2)
            {
                return null;
            }

            var ramp = new ushort[Length];
            for (var i = 0; i < Length; i++)
            {
                ramp[i] = (ushort)(bytes[i * 2] | (bytes[(i * 2) + 1] << 8));
            }

            return ramp;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
