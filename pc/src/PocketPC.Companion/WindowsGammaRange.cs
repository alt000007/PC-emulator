using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using PocketPC.Core.Remote.Display;

namespace PocketPC.Companion;

/// <summary>
/// Windows' limit on how far a colour table may dim a screen: the registry value
/// <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM\GdiIcmGammaRange</c>. Without it Windows refuses (quietly)
/// tables darker than about half; 256 lifts the limit (the value f.lux and other dimming tools document). It needs
/// administrator rights to write, so PocketPC asks Windows to start a copy of itself as administrator
/// (<c>--allow-darker-dimming</c>; you answer Windows' prompt on the PC), and it counts from the next restart.
/// <c>--default-dimming-limit</c> removes it again.
/// </summary>
internal sealed class WindowsGammaRange : IGammaRangeSetting
{
    public const string KeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM";
    public const string ValueName = "GdiIcmGammaRange";
    public const int FullRange = 256;
    public const string AllowFlag = "--allow-darker-dimming";
    public const string DefaultFlag = "--default-dimming-limit";

    private readonly string _markerFile;
    private readonly ILogger _logger;

    /// <param name="markerFile">Remembers when PocketPC changed the value, to tell whether a restart has happened since.</param>
    public WindowsGammaRange(string markerFile, ILogger? logger = null)
    {
        _markerFile = markerFile;
        _logger = logger ?? NullLogger.Instance;
    }

    public int? Current => Read();

    /// <summary>True when PocketPC changed the value and Windows hasn't restarted since.</summary>
    public bool RestartNeeded
    {
        get
        {
            try
            {
                return File.Exists(_markerFile)
                    && DateTime.TryParse(File.ReadAllText(_markerFile).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var changedAt)
                    && changedAt.ToUniversalTime() > BootTime();
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    public async Task<bool> AllowFullRangeAsync()
    {
        if (Read() >= FullRange)
        {
            return true;
        }

        if (IsElevated())
        {
            var ok = Write(FullRange);
            if (ok)
            {
                MarkChanged();
            }

            return ok;
        }

        // Windows asks the person at the PC (UAC). Declined, or nobody there: nothing changes.
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath ?? "PocketPC.exe", AllowFlag)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var process = Process.Start(start);
            if (process is null)
            {
                return false;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Win32Exception e)
        {
            _logger.LogInformation("Windows' permission prompt for darker dimming was declined ({Message})", e.Message);
            return false;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Windows' permission prompt for darker dimming wasn't answered in time");
            return false;
        }

        var done = Read() >= FullRange;
        if (done)
        {
            MarkChanged();
        }

        return done;
    }

    /// <summary>The administrator copy (<c>--allow-darker-dimming</c> / <c>--default-dimming-limit</c>): 0 when done.</summary>
    public static int RunElevated(bool allow)
    {
        if (!IsElevated())
        {
            return 2;
        }

        return (allow ? Write(FullRange) : Remove()) ? 0 : 1;
    }

    public static int? Read()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) is int value ? value : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Write(int value)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(KeyPath, writable: true);
            key.SetValue(ValueName, value, RegistryValueKind.DWord);
            return Read() == value; // verify, never assume
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Remove()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return Read() is null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void MarkChanged()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_markerFile)!);
            File.WriteAllText(_markerFile, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (IOException e)
        {
            _logger.LogDebug(e, "Couldn't note when darker dimming was allowed");
        }
    }

    private static DateTime BootTime() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
