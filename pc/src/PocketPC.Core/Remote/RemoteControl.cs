using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;
using PocketPC.Core.Remote.Input;

namespace PocketPC.Core.Remote;

/// <summary>
/// Everything behind the phone's Remote tab: the command router (with its audit log) and the live state.
/// Feature modules (display, privacy, sound, power, presets, status) plug into <see cref="Commands"/>
/// and <see cref="State"/>; the companion server exposes them at <c>/v1/remote/*</c>.
/// </summary>
public sealed class RemoteControl : IDisposable
{
    /// <param name="refusedLog">Where refused requests go; by default <c>refused.log</c> next to <paramref name="log"/>.</param>
    public RemoteControl(DeviceStore devices, CommandLog log, ILoggerFactory? loggerFactory = null, TimeProvider? time = null,
        RefusedRequestLog? refusedLog = null)
    {
        var factory = loggerFactory ?? NullLoggerFactory.Instance;
        Log = log;
        RefusedLog = refusedLog ?? new RefusedRequestLog(
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(log.FilePath))!, RefusedRequestLog.FileName), time);
        Commands = new RemoteCommandRouter(log, factory.CreateLogger<RemoteCommandRouter>(), time, RefusedLog);
        State = new RemoteStateHub(devices, factory.CreateLogger<RemoteStateHub>());

        // Connection check for the phone ("is the PC answering and am I allowed?"). Logged like any command.
        Commands.Register("ping", _ => Task.FromResult(RemoteReply.Ok(new { pong = true })));
    }

    public CommandLog Log { get; }

    /// <summary>Requests refused before reaching a command (kept apart from <see cref="Log"/>, limited per address).</summary>
    public RefusedRequestLog RefusedLog { get; }

    public RemoteCommandRouter Commands { get; }

    public RemoteStateHub State { get; }

    /// <summary>The touchpad (<c>/v1/remote/input</c>), when this PC offers one.</summary>
    public TouchpadService? Touchpad { get; set; }

    public void Dispose() => State.Dispose();
}
