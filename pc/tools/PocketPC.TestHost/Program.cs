using Microsoft.Extensions.Logging;
using PocketPC.Core;
using PocketPC.Core.Devices;
using PocketPC.Core.Net;
using PocketPC.Core.Pairing;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Desktop;
using PocketPC.Core.Remote.Input;
using PocketPC.Core.Remote.Safety;
using PocketPC.Core.Security;
using PocketPC.Core.Server;
using PocketPC.Core.Sunshine;
using PocketPC.TestHost;

// Usage: PocketPC.TestHost [--port 47880] [--uri-file path] [--host 127.0.0.1]
// Prints "PAIRING_URI=pocketpc://pair?..." and keeps a pairing window open (re-opened after each pairing).
// Remote API: besides the built-in actions it has "test.publish", which publishes its args as the "test"
// section, so interop tests can watch a live update arrive. The real companion has no such action.
// The "input" section and its commands (input.set, confirm.keep/revert, settings.reset/backups/restore) are the real
// ones; with no screens, sound or power here, the emergency stop only ends streams on the simulated Sunshine.
// The touchpad (/v1/remote/input) and the passkey lock are the real ones too; the touchpad's mouse and keyboard are a
// recorder. Test-only actions: "test.input" (what the recorder holds, and {"block": "admin_window" | "secure_desktop" |
// "none"} to answer like a PC with that in front), "test.realInput" (the person at the PC moves the mouse) and
// "test.emergency" (Ctrl+Alt+Shift+P).
// The desktop commands (clipboard, windows, quick launcher, pointer size) work on a desktop in memory; "test.desktop" shows
// it and sets its clipboard and the program in front.

var port = IntArg("--port") ?? CompanionSettings.DefaultPort;
var uriFile = StringArg("--uri-file");
var hostOverride = StringArg("--host");

using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
var log = loggerFactory.CreateLogger("TestHost");

var dataDir = Path.Combine(Path.GetTempPath(), "pocketpc-testhost-" + Environment.ProcessId);
var paths = new CompanionPaths(dataDir);
var protector = new EphemeralSecretProtector();
using var certificate = ServerCertificate.LoadOrCreate(paths.ServerCertificate, protector, Environment.MachineName);
var settings = CompanionSettings.LoadOrCreate(paths.Settings);
var devices = new DeviceStore(paths.Devices);

var commandLog = new CommandLog(paths.CommandLog);
commandLog.LineWritten += (_, line) => log.LogInformation("command: {Line}", line);
using var remote = new RemoteControl(devices, commandLog, loggerFactory);
remote.RefusedLog.LineWritten += (_, line) => log.LogInformation("refused: {Line}", line);
remote.Commands.Register("test.publish", call =>
{
    remote.State.Publish("test", call.Args);
    return Task.FromResult(RemoteReply.Ok(new { published = true }));
});

var sunshine = new SimulatedSunshine { SupportsPendingList = false, AutoCreatePendingRequests = true };
var localInput = new SimulatedLocalInput();
using var safety = new SafetyController(
    remote,
    paths.Safety,
    new CompanionSafetyActions(null, null, null, null, sunshine, paths.SunshineReenable, loggerFactory.CreateLogger<CompanionSafetyActions>()),
    new SafetyStartup { SettingsFolder = paths.Root, Paths = paths },
    localInput: localInput,
    backups: new SettingsBackups(paths),
    logger: loggerFactory.CreateLogger<SafetyController>());

var injector = new RecordingInputInjector();
remote.Touchpad = new TouchpadService(remote, injector, safety, loggerFactory);
safety.SetEnvironment(new InputEnvironment { TouchpadSupported = true, GamepadDriver = "unknown" });
remote.Commands.Register("test.input", call =>
{
    if (call.Has("block"))
    {
        injector.Block = call.GetString("block", 30) switch
        {
            "admin_window" => new InputProbe("admin_window", "Task Manager (test)"),
            "secure_desktop" => new InputProbe("secure_desktop", null),
            _ => InputProbe.Clear,
        };
    }

    if (call.Has("clear") && call.GetBool("clear"))
    {
        injector.Clear();
    }

    var (x, y) = injector.Position;
    return Task.FromResult(RemoteReply.Ok(new
    {
        x,
        y,
        screen = new { w = injector.Screen.Width, h = injector.Screen.Height },
        heldButtons = injector.HeldButtons.Select(b => b.ToString().ToLowerInvariant()).ToList(),
        heldKeys = injector.HeldKeys.Count,
        wheelVertical = injector.WheelVertical,
        wheelHorizontal = injector.WheelHorizontal,
        typed = injector.Typed,
        events = injector.Events.TakeLast(300).ToList(),
        touchpadOpen = remote.Touchpad.OpenSessions,
    }));
});
remote.Commands.Register("test.realInput", _ => Task.FromResult(RemoteReply.Ok(new { reported = localInput.UseRealMouse() })));
remote.Commands.Register("test.emergency", async _ => RemoteReply.Ok(new { summary = await safety.EmergencyStopAsync("hotkey") }));
var desktop = new SimulatedDesktop();
using var desktopController = new DesktopController(remote, desktop, safety.TouchpadBlocked, paths.Launcher, paths.PointerSize,
    loggerFactory.CreateLogger<DesktopController>());
var foreground = new SimulatedForegroundApp();
remote.Touchpad.ForegroundApp = new ForegroundAppWatcher(remote.State, foreground, loggerFactory.CreateLogger<ForegroundAppWatcher>());
remote.Commands.Register("test.desktop", call =>
{
    if (call.Has("clipboard"))
    {
        desktop.Clipboard = call.GetString("clipboard") is "(private)" ? new ClipboardContent("private") : new ClipboardContent("text", call.GetString("clipboard"));
    }

    if (call.Has("app"))
    {
        foreground.App = ForegroundApp.From(call.GetString("app"), call.GetString("name"));
    }

    return Task.FromResult(RemoteReply.Ok(new { clipboard = desktop.Clipboard.Text, opened = desktop.Opened.ToList(), pointer = desktop.PointerSize }));
});
var pairing = new PairingWindow();
var server = new CompanionServer(
    new CompanionServerOptions
    {
        Certificate = certificate,
        // Every test phone comes from 127.0.0.1 and leaves idle connections behind for a few seconds; real phones each have
        // their own address and the normal limits (tested in SecurityFixesTests).
        Connections = new ConnectionLimits { PerAddress = 64, PerPairedAddress = 64, Unknown = 64 },
        PcId = settings.PcId,
        PcName = () => "TestHost " + Environment.MachineName,
        Port = port,
        Sunshine = () => new SunshineInfo(true, SunshineInstallation.DefaultBasePort, null),
        LiveHeartbeat = TimeSpan.FromSeconds(2),
        RiskyNeedsPasskey = () => safety.Settings.RiskyNeedsPasskey,
    },
    devices,
    pairing,
    new SunshinePairing(sunshine, devices, loggerFactory.CreateLogger<SunshinePairing>()),
    new DeviceRevoker(devices, sunshine, loggerFactory.CreateLogger<DeviceRevoker>()),
    remote,
    loggerFactory);

await server.StartAsync();

void Announce()
{
    var session = pairing.Open(TimeSpan.FromHours(1));
    var hosts = hostOverride is not null ? [hostOverride] : HostAddresses.Discover().DefaultIfEmpty("127.0.0.1").ToList();
    var uri = new PairingUri(settings.PcId, "TestHost", hosts, server.BoundPort, server.ServerFingerprint, session.Code).ToString();
    Console.WriteLine($"PAIRING_CODE={PairingCode.Format(session.Code)}");
    Console.WriteLine($"PAIRING_URI={uri}");
    if (uriFile is not null)
    {
        File.WriteAllText(uriFile, uri);
    }
}

server.DevicePaired += (_, device) =>
{
    log.LogInformation("Paired {Name} ({Id}); opening a new pairing window", device.Name, device.Id);
    Announce();
};

Announce();

var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.TrySetResult();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult();
await stop.Task;
await server.DisposeAsync();
Directory.Delete(dataDir, recursive: true);

string? StringArg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

int? IntArg(string name) => StringArg(name) is { } s && int.TryParse(s, out var v) ? v : null;

/// <summary>The program in front, as the tests say.</summary>
internal sealed class SimulatedForegroundApp : IForegroundAppProbe
{
    public ForegroundApp? App { get; set; } = ForegroundApp.From("chrome", "Google Chrome");

    public ForegroundApp? Current() => App;
}
