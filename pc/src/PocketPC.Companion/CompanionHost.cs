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
using PocketPC.Core.Remote.Safety;
using PocketPC.Core.Remote.Sound;
using PocketPC.Core.Remote.Status;
using PocketPC.Core.Security;
using PocketPC.Core.Server;
using PocketPC.Core.Sunshine;

namespace PocketPC.Companion;

/// <summary>How PocketPC was started.</summary>
/// <param name="SafeMode">--safe-mode, or Shift held while it started.</param>
/// <param name="SafeModeReason">Why, for the notice: "--safe-mode", "Shift was held".</param>
internal sealed record StartupOptions(bool SafeMode = false, string? SafeModeReason = null);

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

    private readonly WindowsEmergencyHotkey _hotkey;
    private readonly WindowsLocalInput _localInput;

    public CompanionHost(CompanionPaths paths, StartupOptions? options = null)
    {
        Paths = paths;
        Options = options ?? new StartupOptions();
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b =>
            b.AddProvider(new FileLoggerProvider(paths.Log)).SetMinimumLevel(LogLevel.Information));
        Log = LoggerFactory.CreateLogger("Companion");

        // The emergency hotkey first: it works even if something below fails to start.
        _hotkey = new WindowsEmergencyHotkey(LoggerFactory.CreateLogger<WindowsEmergencyHotkey>());

        // Before anything is loaded: a reset or restore asked for before a restart, then how the last run ended.
        Directory.CreateDirectory(paths.Root);
        Backups = new SettingsBackups(paths);
        var settingsChanged = PendingSettingsChange.ApplyAtStartup(paths, Backups);
        Marker = SessionMarker.Begin(paths.Session);
        var unclean = Marker.Previous;
        Backups.Create(unclean is null ? "start" : "start after a crash");
        if (unclean is not null)
        {
            Log.LogWarning("PocketPC didn't close normally last time (streaming: {Streaming}, on-screen controller: {Overlay}); starting safely",
                unclean.Streaming, unclean.Overlay);
        }

        if (Options.SafeMode)
        {
            Log.LogWarning("Safe mode ({Reason}): phone input, the on-screen controller, privacy mode, keep-awake and schedules are off", Options.SafeModeReason);
        }

        // Safe mode or a crash: bring the screens back instead of hiding them again, and keep-awake starts off.
        var restoreReason = Options.SafeMode ? "safe mode" : unclean is not null ? "PocketPC didn't close normally last time" : null;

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
            lighting: Lighting, restoreOnStart: restoreReason);
        _powerBackend = new WindowsPowerBackend(LoggerFactory.CreateLogger<WindowsPowerBackend>());
        Power = new PowerController(
            _powerBackend, Remote, paths.Power, LoggerFactory.CreateLogger<PowerController>(), restoreKeepAwake: restoreReason is null);
        Presets = new PresetController(Remote, paths.Presets, LoggerFactory.CreateLogger<PresetController>(), armSchedules: !Options.SafeMode);
        _statusSampler = new WindowsStatusSampler(LoggerFactory.CreateLogger<WindowsStatusSampler>());
        _obs = new ObsClient(() => ObsClient.ReadSettings(ObsConfigDirectory), logger: LoggerFactory.CreateLogger<ObsClient>());
        Status = new StatusController(
            _statusSampler, _obs, new WindowsPeekSource(LoggerFactory.CreateLogger<WindowsPeekSource>()), Remote, paths.Status,
            LoggerFactory.CreateLogger<StatusController>());

        // Phone input and the ways back: real input wins, nothing left held, the emergency stop, resets, auto-restore.
        _localInput = new WindowsLocalInput(LoggerFactory.CreateLogger<WindowsLocalInput>());
        Safety = new SafetyController(
            Remote,
            paths.Safety,
            new CompanionSafetyActions(Privacy, Display, Sound, Power, Sunshine, paths.SunshineReenable, LoggerFactory.CreateLogger<CompanionSafetyActions>()),
            new SafetyStartup
            {
                SafeMode = Options.SafeMode,
                SafeModeReason = Options.SafeModeReason,
                UncleanExit = unclean,
                SettingsChanged = settingsChanged,
                SettingsFolder = paths.Root,
                Paths = paths,
                Restart = () =>
                {
                    RestartRequested?.Invoke(this, EventArgs.Empty);
                    return Task.CompletedTask;
                },
                ForgetAllPhones = ForgetAllPhonesAsync,
            },
            _localInput,
            Marker,
            Backups,
            LoggerFactory.CreateLogger<SafetyController>());
        Safety.SetHotkeyRegistered(_hotkey.Registered);
        _hotkey.RegisteredChanged += (_, registered) => Safety.SetHotkeyRegistered(registered);
        _hotkey.Pressed += (_, _) => _ = Safety.EmergencyStopAsync("hotkey");

        // Schedules are planned in PC time: plan again when the clock or time zone changes, or the PC wakes up.
        Microsoft.Win32.SystemEvents.TimeChanged += OnClockChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        // Windows signing out or shutting down ends PocketPC normally (privacy mode then stays on, as asked).
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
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

    public StartupOptions Options { get; }

    /// <summary>Tells the next start whether this run ended normally.</summary>
    public SessionMarker Marker { get; }

    /// <summary>The last few versions of the settings files.</summary>
    public SettingsBackups Backups { get; }

    /// <summary>Phone input and the ways back (emergency stop, keep-confirmations, resets, auto-restore).</summary>
    public SafetyController Safety { get; }

    /// <summary>Whether Ctrl+Alt+Shift+P is registered (another program may own it).</summary>
    public bool EmergencyHotkeyRegistered => _hotkey.Registered;

    /// <summary>Raised (on any thread) when a reset or restore needs PocketPC to start again.</summary>
    public event EventHandler? RestartRequested;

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
        // PocketPC stopped, the first scan re-applies it (or restores the screens in safe mode and after a crash).
        _ = Task.Run(Display.StartAsync);

        // Asks Tailscale once now (a few seconds at most, in the background); then again when a phone looks.
        _ = Access.RefreshAsync();

        // An emergency stop interrupted mid-way may have left a phone disabled in Sunshine: enable it again.
        _ = Task.Run(async () =>
        {
            try
            {
                if (await SunshineStreams.RecoverAsync(Sunshine, Paths.SunshineReenable, Log) is > 0 and var count)
                {
                    Log.LogInformation("Enabled {Count} Sunshine client(s) again after an interrupted emergency stop", count);
                }
            }
            catch (Exception e)
            {
                Log.LogWarning(e, "Couldn't check Sunshine clients after an interrupted emergency stop");
            }
        });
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
        await Server.DisposeAsync(); // phones' streams' links close: nothing they held stays held
        Safety.Dispose();
        _localInput.Dispose();
        _hotkey.Dispose();
        Microsoft.Win32.SystemEvents.TimeChanged -= OnClockChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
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
        Marker.End(); // ended normally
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

    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) => Marker.End();

    /// <summary>Reset with "forget pairing": every phone is revoked here and in Sunshine (as if revoked one by one).</summary>
    private async Task ForgetAllPhonesAsync()
    {
        foreach (var device in Devices.All)
        {
            var result = await Revoker.RevokeAsync(device.Id);
            Log.LogInformation("Forgot {Device}: {Outcome}", device.LogLabel, result.Outcome);
        }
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
