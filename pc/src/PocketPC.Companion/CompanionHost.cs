using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using PocketPC.Core;
using PocketPC.Core.Devices;
using PocketPC.Core.Logging;
using PocketPC.Core.Net;
using PocketPC.Core.Pairing;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Access;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Power;
using PocketPC.Core.Remote.Presets;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Sound;
using PocketPC.Core.Remote.Status;
using PocketPC.Core.Security;
using PocketPC.Core.Server;
using PocketPC.Core.Sunshine;

namespace PocketPC.Companion;

/// <summary>Owns everything that runs in the background: settings, devices, Sunshine, the Remote tab and the phone API.</summary>
internal sealed class CompanionHost : IAsyncDisposable
{
    private readonly X509Certificate2 _certificate;
    private readonly WindowsDisplayBackend _displayBackend;
    private readonly WindowsPrivacyBackend _privacyBackend;
    private readonly GameSenseLighting _gameSense;
    private readonly WindowsLogitechLighting _logitech;
    private readonly WindowsSoundBackend _soundBackend;
    private readonly WindowsMediaBackend _mediaBackend;
    private readonly SonarClient _sonar;
    private readonly WindowsPowerBackend _powerBackend;
    private readonly WindowsStatusSampler _statusSampler;
    private readonly ObsClient _obs;
    private readonly WindowsTailscaleProbe _tailscale;

    public CompanionHost(CompanionPaths paths)
    {
        Paths = paths;
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b =>
            b.AddProvider(new FileLoggerProvider(paths.Log)).SetMinimumLevel(LogLevel.Information));
        Log = LoggerFactory.CreateLogger("Companion");

        var protector = new DpapiSecretProtector();
        Settings = CompanionSettings.LoadOrCreate(paths.Settings);
        Devices = new DeviceStore(paths.Devices);
        SunshineLogins = new SunshineLoginStore(paths.SunshineCredentials, protector);
        Sunshine = new SunshineConnection(SunshineLogins);
        Pairing = new PairingWindow();
        Revoker = new DeviceRevoker(Devices, Sunshine, LoggerFactory.CreateLogger<DeviceRevoker>());
        Remote = new RemoteControl(Devices, new CommandLog(paths.CommandLog), LoggerFactory);
        _displayBackend = new WindowsDisplayBackend(LoggerFactory.CreateLogger<WindowsDisplayBackend>());
        Display = new DisplayController(_displayBackend, Remote, LoggerFactory.CreateLogger<DisplayController>());
        _soundBackend = new WindowsSoundBackend(LoggerFactory.CreateLogger<WindowsSoundBackend>());
        _mediaBackend = new WindowsMediaBackend(LoggerFactory.CreateLogger<WindowsMediaBackend>());
        _sonar = new SonarClient(logger: LoggerFactory.CreateLogger<SonarClient>());
        Sound = new SoundController(_soundBackend, _mediaBackend, _sonar, Remote, paths.Sound, LoggerFactory.CreateLogger<SoundController>());
        _privacyBackend = new WindowsPrivacyBackend(LoggerFactory.CreateLogger<WindowsPrivacyBackend>());
        // SteelSeries GG is only offered when a SteelSeries device is plugged in (USB vendor 1038): GG itself can't
        // say whether anything it drives has lights. Checked at most every 10 s (it's asked whenever the phone looks).
        _gameSense = new GameSenseLighting(
            logger: LoggerFactory.CreateLogger<GameSenseLighting>(),
            deviceConnected: Cached(TimeSpan.FromSeconds(10), () => UsbDevices.AnyFrom(UsbDevices.SteelSeries)));
        _logitech = new WindowsLogitechLighting(LoggerFactory.CreateLogger<WindowsLogitechLighting>());
        Lighting = new RoomLighting([_gameSense, _logitech], LoggerFactory.CreateLogger<RoomLighting>());
        Privacy = new PrivacyController(
            Display, _privacyBackend, Remote, paths.Privacy, LoggerFactory.CreateLogger<PrivacyController>(), sound: Sound,
            lighting: Lighting);
        _powerBackend = new WindowsPowerBackend(LoggerFactory.CreateLogger<WindowsPowerBackend>());
        Power = new PowerController(_powerBackend, Remote, paths.Power, LoggerFactory.CreateLogger<PowerController>());
        Presets = new PresetController(Remote, paths.Presets, LoggerFactory.CreateLogger<PresetController>());
        _statusSampler = new WindowsStatusSampler(LoggerFactory.CreateLogger<WindowsStatusSampler>());
        _obs = new ObsClient(() => ObsClient.ReadSettings(ObsConfigDirectory), logger: LoggerFactory.CreateLogger<ObsClient>());
        Status = new StatusController(
            _statusSampler, _obs, new WindowsPeekSource(LoggerFactory.CreateLogger<WindowsPeekSource>()), Remote, paths.Status,
            LoggerFactory.CreateLogger<StatusController>());

        // Schedules are planned in PC time: plan again when the clock or time zone changes, or the PC wakes up.
        Microsoft.Win32.SystemEvents.TimeChanged += OnClockChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _certificate = ServerCertificate.LoadOrCreate(paths.ServerCertificate, protector, Environment.MachineName);

        Server = new CompanionServer(
            new CompanionServerOptions
            {
                Certificate = _certificate,
                PcId = Settings.PcId,
                PcName = () => Environment.MachineName,
                Port = Settings.Port,
                Sunshine = () => new SunshineInfo(Sunshine.Installation is not null, Sunshine.BasePort, Sunshine.CertificateFingerprint),
            },
            Devices,
            Pairing,
            new SunshinePairing(Sunshine, Devices, LoggerFactory.CreateLogger<SunshinePairing>()),
            Revoker,
            Remote,
            LoggerFactory);

        // After the server: the section names the port it listens on.
        _tailscale = new WindowsTailscaleProbe(LoggerFactory.CreateLogger<WindowsTailscaleProbe>());
        Access = new AccessController(
            _tailscale, Remote, HostAddresses.Discover, () => Server.BoundPort, LoggerFactory.CreateLogger<AccessController>());
    }

    public CompanionPaths Paths { get; }

    public ILoggerFactory LoggerFactory { get; }

    public ILogger Log { get; }

    public CompanionSettings Settings { get; }

    public DeviceStore Devices { get; }

    public SunshineLoginStore SunshineLogins { get; }

    public SunshineConnection Sunshine { get; }

    public PairingWindow Pairing { get; }

    public DeviceRevoker Revoker { get; }

    /// <summary>The phone's Remote tab: commands (all logged to commands.log) and live state.</summary>
    public RemoteControl Remote { get; }

    /// <summary>Screens: brightness, contrast, on/off over DDC/CI.</summary>
    public DisplayController Display { get; }

    /// <summary>Sound: volumes, the cap, apps, output switch, Sonar channels and media keys.</summary>
    public SoundController Sound { get; }

    /// <summary>Privacy mode: screens hidden and the room muted, PC still working and visible to screen capture.</summary>
    public PrivacyController Privacy { get; }

    /// <summary>RGB off for privacy mode (SteelSeries GG, Logitech G HUB).</summary>
    public RoomLighting Lighting { get; }

    /// <summary>Logitech G HUB's lighting, for the self-check (which can restart G HUB on request).</summary>
    public WindowsLogitechLighting Logitech => _logitech;

    /// <summary>The Windows side of privacy mode (gamma dimming), for the self-check.</summary>
    public WindowsPrivacyBackend PrivacyBackend => _privacyBackend;

    /// <summary>Keep-awake as Windows took it, for the self-check.</summary>
    public WindowsPowerBackend PowerBackend => _powerBackend;

    /// <summary>The status readings (CPU/GPU), for the self-check.</summary>
    public WindowsStatusSampler StatusSampler => _statusSampler;

    /// <summary>Per-app sound, for the self-check.</summary>
    public WindowsSoundBackend SoundBackend => _soundBackend;

    /// <summary>Power: keep awake, lock/sleep/restart/shut down after a countdown, night light, Do Not Disturb.</summary>
    public PowerController Power { get; }

    /// <summary>Presets (Away, Night, Normal) and their schedules.</summary>
    public PresetController Presets { get; }

    /// <summary>Status panel: load, temperatures, OBS, Peek. Gathered only while a phone watches.</summary>
    public StatusController Status { get; }

    /// <summary>Away from home: whether Tailscale on the PC is connected, its address and key expiry.</summary>
    public AccessController Access { get; }

    /// <summary>OBS's settings folder, where obs-websocket's port and password are: read when connecting, never copied.</summary>
    public static string ObsConfigDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");

    public CompanionServer Server { get; }

    public async Task StartAsync()
    {
        await Server.StartAsync();

        // Talking to monitors takes a few seconds; the tray icon shouldn't wait for it. If privacy mode was on when
        // PocketPC stopped, the first scan re-applies it.
        _ = Task.Run(Display.StartAsync);

        // Asks Tailscale once now (a few seconds at most, in the background); then again when a phone looks.
        _ = Access.RefreshAsync();
    }

    public void SaveSettings() => Settings.Save(Paths.Settings);

    /// <summary>Opens a pairing window and builds the QR link for it.</summary>
    public (PairingSession Session, PairingUri Uri) StartPairing()
    {
        var session = Pairing.Open();
        var hosts = HostAddresses.Discover();
        var uri = new PairingUri(
            Settings.PcId,
            Environment.MachineName,
            hosts.Count > 0 ? hosts : [Environment.MachineName],
            Server.BoundPort,
            Server.ServerFingerprint,
            session.Code);
        return (session, uri);
    }

    /// <summary>Switches "Allow Remote control" for one phone. Saved right away; switching it off also closes its live connection.</summary>
    public void SetRemoteAllowed(string deviceId, bool allowed)
    {
        var updated = Devices.Update(deviceId, d => d with { RemoteAllowed = allowed });
        if (updated is not null)
        {
            Remote.Commands.LogEvent(updated, null, "remote.allowed (changed on the PC)", allowed ? "on" : "off");
        }
    }

    /// <summary>
    /// Quitting from the tray means you're at the PC: privacy mode is turned off first. (A Windows restart or a crash
    /// doesn't come through here, so privacy mode stays on then.)
    /// </summary>
    public void EndPrivacyForQuit()
    {
        try
        {
            if (Privacy.IsOn)
            {
                // Off the UI thread: sound and monitors are driven from background threads.
                Task.Run(() => Privacy.SetFromPcAsync(false, "quit")).Wait(TimeSpan.FromSeconds(10));
            }
        }
        catch (Exception e)
        {
            Log.LogError(e, "Couldn't turn privacy mode off before quitting");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        Microsoft.Win32.SystemEvents.TimeChanged -= OnClockChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Status.Dispose();
        _obs.Dispose();
        _statusSampler.Dispose();
        Access.Dispose();
        _tailscale.Dispose();
        Presets.Dispose();
        Power.Dispose();
        _powerBackend.Dispose();
        Privacy.Dispose();
        _privacyBackend.Dispose();
        Lighting.Dispose();
        _gameSense.Dispose();
        _logitech.Dispose(); // G HUB shows your own lighting again
        Sound.Dispose();
        _mediaBackend.Dispose();
        _soundBackend.Dispose();
        _sonar.Dispose();
        Display.Dispose();
        _displayBackend.Dispose();
        Remote.Dispose();
        Sunshine.Dispose();
        _certificate.Dispose();
        LoggerFactory.Dispose();
    }

    /// <summary>A value worked out at most once per <paramref name="maxAge"/>.</summary>
    private static Func<T> Cached<T>(TimeSpan maxAge, Func<T> read)
    {
        var gate = new object();
        var at = DateTime.MinValue;
        T value = default!;
        return () =>
        {
            lock (gate)
            {
                if (DateTime.UtcNow - at >= maxAge)
                {
                    value = read();
                    at = DateTime.UtcNow;
                }

                return value;
            }
        };
    }

    private void OnClockChanged(object? sender, EventArgs e)
    {
        TimeZoneInfo.ClearCachedData(); // .NET keeps the time zone it read first; a changed one is read again
        Presets.Rearm();
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            TimeZoneInfo.ClearCachedData();
            Presets.Rearm();
        }
    }
}
