using System.Text.RegularExpressions;

namespace PocketPC.Core.Sunshine;

/// <summary>What PocketPC knows about the installed Sunshine's version.</summary>
public enum SunshineVersionState
{
    /// <summary>The version couldn't be read (not installed, no login yet, an unusual build).</summary>
    Unknown,

    /// <summary>Older than <see cref="SunshineVersionPolicy.Minimum"/>: has known security holes.</summary>
    TooOld,

    /// <summary><see cref="SunshineVersionPolicy.Minimum"/> or newer.</summary>
    Ok,
}

/// <summary>The outcome of a version check, with the text the PC window, the tray and the self-check show.</summary>
public sealed record SunshineVersionCheck(SunshineVersionState State, string? Version, string Message)
{
    public bool TooOld => State == SunshineVersionState.TooOld;
}

/// <summary>
/// The oldest Sunshine PocketPC accepts. Older versions have known holes:
/// <list type="bullet">
/// <item>CVE-2026-32253 (GHSA-ph75-mgxh-mv57): an unpaired device could start a stream and send input. Fixed in
/// 2026.516.143833.</item>
/// <item>CVE-2026-111044 (GHSA-6jvv-jqr7-m6m3): a phone that was disabled could get back in. Fixed in
/// 2026.906.222525.</item>
/// </list>
/// Sunshine versions are <c>year.monthday.hhmmss</c> (e.g. 2026.906.222525); releases before 2025 used 0.x.y, which
/// compare as older. scripts/install-pc.ps1 uses the same minimum.
/// </summary>
public static partial class SunshineVersionPolicy
{
    public const string MinimumText = "2026.906.222525";

    public const string DownloadPage = "https://github.com/LizardByte/Sunshine/releases";

    public static readonly Version Minimum = new(2026, 906, 222525);

    /// <summary>
    /// Reads "2026.906.222525", "v2026.906.222525", "2026.906.222525-abcdef" or "Sunshine 2026.906.222525"; null when
    /// there's no major.minor.patch in it.
    /// </summary>
    public static Version? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = VersionPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        return int.TryParse(match.Groups[1].ValueSpan, out var major)
            && int.TryParse(match.Groups[2].ValueSpan, out var minor)
            && int.TryParse(match.Groups[3].ValueSpan, out var patch)
                ? new Version(major, minor, patch)
                : null;
    }

    /// <summary>Checks a version text (from Sunshine's API, its uninstall entry or sunshine.exe).</summary>
    public static SunshineVersionCheck Check(string? versionText)
    {
        var version = TryParse(versionText);
        if (version is null)
        {
            return new SunshineVersionCheck(SunshineVersionState.Unknown, versionText,
                $"PocketPC couldn't read Sunshine's version. Make sure it's {MinimumText} or newer: older versions let " +
                "unpaired or disabled devices in (Sunshine's web page shows the version).");
        }

        var shown = $"{version.Major}.{version.Minor}.{version.Build}";
        return version < Minimum
            ? new SunshineVersionCheck(SunshineVersionState.TooOld, shown,
                $"Sunshine {shown} is too old and has known security holes: an unpaired device could start a stream and " +
                $"send input, and a disabled phone could get back in. Update to {MinimumText} or newer: run " +
                $"install-pc.ps1 again, or download Sunshine from {DownloadPage}.")
            : new SunshineVersionCheck(SunshineVersionState.Ok, shown, $"Sunshine {shown} ({MinimumText} or newer).");
    }

    /// <summary>The first version text that parses, in the order given (API first, then the installed files).</summary>
    public static SunshineVersionCheck CheckFirst(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (TryParse(candidate) is not null)
            {
                return Check(candidate);
            }
        }

        return Check(null);
    }

    [GeneratedRegex(@"(\d{1,9})\.(\d{1,9})\.(\d{1,9})", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
