using System.Diagnostics;
using Microsoft.Win32;
using PocketPC.Core.Sunshine;

namespace PocketPC.Companion;

/// <summary>
/// The installed Sunshine's version without asking Sunshine itself (it may be stopped or not set up yet): Windows'
/// uninstall entry first (what winget and the installer write), then sunshine.exe's version resource.
/// </summary>
internal static class SunshineInstalledVersion
{
    private static readonly string[] UninstallKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    ];

    /// <summary>The version text found, or null.</summary>
    public static string? Read(SunshineInstallation? installation)
    {
        try
        {
            foreach (var path in UninstallKeys)
            {
                using var root = Registry.LocalMachine.OpenSubKey(path);
                if (root is null)
                {
                    continue;
                }

                foreach (var name in root.GetSubKeyNames())
                {
                    using var entry = root.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is string displayName
                        && displayName.StartsWith("Sunshine", StringComparison.OrdinalIgnoreCase)
                        && entry.GetValue("DisplayVersion") is string version
                        && SunshineVersionPolicy.TryParse(version) is not null)
                    {
                        return version;
                    }
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Fall back to the file.
        }

        if (installation is null)
        {
            return null;
        }

        try
        {
            var exe = Path.Combine(installation.InstallDirectory, "sunshine.exe");
            if (!File.Exists(exe))
            {
                return null;
            }

            var info = FileVersionInfo.GetVersionInfo(exe);
            return new[] { info.ProductVersion, info.FileVersion }.FirstOrDefault(v => SunshineVersionPolicy.TryParse(v) is not null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
