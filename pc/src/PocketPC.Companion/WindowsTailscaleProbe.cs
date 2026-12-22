using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Access;

namespace PocketPC.Companion;

/// <summary>
/// Asks Tailscale's own command-line tool (<c>tailscale status --json --peers=false</c>), which comes with Tailscale
/// for Windows. Runs it only when asked (a phone opened the Remote tab, or the network changed while one watches),
/// never on a timer. Windows' network-change notification tells when to ask again.
/// </summary>
internal sealed class WindowsTailscaleProbe : ITailscaleProbe, IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;

    public WindowsTailscaleProbe(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
    }

    public event EventHandler? Changed;

    /// <summary>Where Tailscale's command-line tool is, or null when Tailscale isn't installed.</summary>
    public static string? FindCli()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var root = Environment.GetFolderPath(folder);
            if (root.Length == 0)
            {
                continue;
            }

            var path = Path.Combine(root, "Tailscale", "tailscale.exe");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public TailscaleStatus Read()
    {
        var cli = FindCli();
        if (cli is null)
        {
            return HasAdapter() ? TailscaleStatus.NotRunning : TailscaleStatus.NotInstalled;
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(cli)
                {
                    ArgumentList = { "status", "--json", "--peers=false" },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                },
            };
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(Timeout))
            {
                process.Kill();
                _logger.LogWarning("Tailscale didn't answer within {Seconds} s", Timeout.TotalSeconds);
                return TailscaleStatus.Unknown;
            }

            var json = output.GetAwaiter().GetResult();
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
            {
                // "failed to connect to local tailscaled" when its service isn't running.
                _logger.LogInformation("Tailscale isn't running: {Error}", errors.GetAwaiter().GetResult().Trim());
                return TailscaleStatus.NotRunning;
            }

            return TailscaleStatus.Parse(json);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logger.LogWarning(e, "Couldn't run Tailscale's command-line tool");
            return TailscaleStatus.Unknown;
        }
    }

    public void Dispose() => NetworkChange.NetworkAddressChanged -= OnAddressChanged;

    private static bool HasAdapter() => NetworkInterface.GetAllNetworkInterfaces().Any(nic =>
        nic.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
        nic.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase));

    private void OnAddressChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}
