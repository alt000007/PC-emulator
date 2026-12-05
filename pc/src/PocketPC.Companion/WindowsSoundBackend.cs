using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Companion.CoreAudio;
using PocketPC.Core.Remote.Sound;

namespace PocketPC.Companion;

/// <summary>
/// Windows sound through Core Audio: outputs (render endpoints) with their volume and mute, each app's sessions,
/// and the default output. Windows' own notifications (devices, endpoint volume, sessions) raise <see cref="Changed"/>:
/// nothing is polled.
/// <para>
/// Real or virtual: each output's device topology says which driver it ends in. Root-enumerated drivers (Sonar,
/// Voicemeeter, VB-Cable…) are software; anything on a bus (HD Audio, USB, Bluetooth) is hardware the room hears.
/// </para>
/// <para>
/// Threading: Core Audio objects are created and used on MTA threads only (calls from the UI thread hop to the thread
/// pool), and the notification callbacks never take a lock: Windows waits for running callbacks when unregistering.
/// </para>
/// </summary>
internal sealed class WindowsSoundBackend : ISoundBackend, IDisposable
{
    private static readonly TimeSpan RetryInit = TimeSpan.FromSeconds(30);
    private static readonly string[] VirtualNames =
        ["VB-Audio", "Voicemeeter", "CABLE Input", "Virtual", "VAIO", "Steam Streaming", "NVIDIA Broadcast", "Sunshine"];

    private readonly object _lock = new();
    private readonly ILogger _logger;
    private readonly Dictionary<string, Endpoint> _endpoints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TrackedSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _appNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly DeviceNotifications _deviceNotifications;
    private IMMDeviceEnumerator? _enumerator;
    private DateTime _initFailedAt = DateTime.MinValue;
    private string? _defaultId;
    private volatile bool _endpointsDirty = true;
    private volatile bool _defaultDirty = true;
    private bool _disposed;

    public WindowsSoundBackend(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _deviceNotifications = new DeviceNotifications(this);
        Mta(() =>
        {
            lock (_lock)
            {
                EnsureInitialized();
            }

            return 0;
        });
    }

    public event EventHandler? Changed;

    /// <summary>Why Core Audio isn't available (the Windows Audio service is off…), or null.</summary>
    public string? InitError { get; private set; }

    public IReadOnlyList<SoundOutput> Outputs() => Mta(() =>
    {
        lock (_lock)
        {
            if (!Refresh())
            {
                return (IReadOnlyList<SoundOutput>)[];
            }

            var defaultId = DefaultId();
            var outputs = new List<SoundOutput>(_endpoints.Count);
            foreach (var endpoint in _endpoints.Values)
            {
                float volume = 0;
                var muted = false;
                try
                {
                    endpoint.Volume?.GetMasterVolumeLevelScalar(out volume);
                    endpoint.Volume?.GetMute(out muted);
                }
                catch (COMException e)
                {
                    _logger.LogDebug(e, "Reading {Output} failed", endpoint.Name);
                    _endpointsDirty = true;
                }

                outputs.Add(new SoundOutput(endpoint.Id, endpoint.Name, endpoint.Kind, endpoint.Id == defaultId, volume, muted));
            }

            return outputs.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    });

    public IReadOnlyList<SoundSession> Sessions() => Mta(() =>
    {
        lock (_lock)
        {
            return Refresh() ? ReadSessions() : (IReadOnlyList<SoundSession>)[];
        }
    });

    public bool SetVolume(string outputId, float level) => OnEndpoint(outputId, e =>
    {
        var context = Guid.Empty;
        e.Volume!.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context);
    });

    public bool SetMute(string outputId, bool muted) => OnEndpoint(outputId, e =>
    {
        var context = Guid.Empty;
        e.Volume!.SetMute(muted, ref context);
    });

    public bool SetSessionVolume(string sessionId, float level) => OnSession(sessionId, s =>
    {
        var context = Guid.Empty;
        s.Volume.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref context);
    });

    public bool SetSessionMute(string sessionId, bool muted) => OnSession(sessionId, s =>
    {
        var context = Guid.Empty;
        s.Volume.SetMute(muted, ref context);
    });

    public bool SetDefaultOutput(string outputId) => Mta(() =>
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClientComObject();
            try
            {
                // All three roles, like the Windows sound settings do.
                var ok = policy.SetDefaultEndpoint(outputId, ERole.Console) >= 0;
                ok &= policy.SetDefaultEndpoint(outputId, ERole.Multimedia) >= 0;
                ok &= policy.SetDefaultEndpoint(outputId, ERole.Communications) >= 0;
                return ok;
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            _logger.LogWarning(e, "Changing the default output failed");
            return false;
        }
    });

    /// <summary>For the diagnostics report: each output's device and the driver it ends in.</summary>
    public IReadOnlyList<object> Describe() => Mta(() =>
    {
        lock (_lock)
        {
            Refresh();
            return (IReadOnlyList<object>)_endpoints.Values
                .Select(e => (object)new { e.Id, e.Name, Kind = e.Kind.ToString(), e.ConnectedTo, VolumeControl = e.Volume is not null, Sessions = e.SessionManager is not null })
                .ToList();
        }
    });

    public void Dispose() => Mta(() =>
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return 0;
            }

            _disposed = true;
            foreach (var session in _sessions.Values)
            {
                session.Dispose();
            }

            _sessions.Clear();
            foreach (var endpoint in _endpoints.Values)
            {
                endpoint.Dispose();
            }

            _endpoints.Clear();
            if (_enumerator is not null)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_deviceNotifications);
                }
                catch (COMException)
                {
                }

                Marshal.ReleaseComObject(_enumerator);
                _enumerator = null;
            }
        }

        return 0;
    });

    // ---- Notifications (never take _lock here) ----

    internal void OnDevicesChanged()
    {
        _endpointsDirty = true;
        _defaultDirty = true;
        Raise();
    }

    internal void OnDefaultChanged()
    {
        _defaultDirty = true;
        Raise();
    }

    internal void Raise()
    {
        if (!_disposed)
        {
            ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(this, EventArgs.Empty));
        }
    }

    // ---- Internals (call with _lock held, on an MTA thread) ----

    /// <summary>Runs Core Audio work on an MTA thread: inline when already on one, else on the thread pool.</summary>
    private static T Mta<T>(Func<T> work) =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA ? work() : Task.Run(work).GetAwaiter().GetResult();

    private bool EnsureInitialized()
    {
        if (_enumerator is not null)
        {
            return true;
        }

        if (_disposed || DateTime.UtcNow - _initFailedAt < RetryInit)
        {
            return false;
        }

        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(_deviceNotifications);
            InitError = null;
            _endpointsDirty = true;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            _initFailedAt = DateTime.UtcNow;
            InitError = e.Message;
            _logger.LogWarning(e, "Windows sound isn't available (is the Windows Audio service running?)");
            _enumerator = null;
            return false;
        }
    }

    /// <summary>Re-lists outputs after a device change. False when Core Audio isn't available.</summary>
    private bool Refresh()
    {
        if (!EnsureInitialized())
        {
            return false;
        }

        if (!_endpointsDirty)
        {
            return true;
        }

        _endpointsDirty = false;
        var found = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            _enumerator!.EnumAudioEndpoints(EDataFlow.Render, CoreAudioNative.DeviceStateActive, out var collection);
            try
            {
                collection.GetCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    collection.Item(i, out var device);
                    device.GetId(out var id);
                    found.Add(id);
                    if (_endpoints.ContainsKey(id))
                    {
                        Marshal.ReleaseComObject(device);
                        continue;
                    }

                    _endpoints[id] = Open(id, device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(collection);
            }
        }
        catch (COMException e)
        {
            _logger.LogWarning(e, "Listing sound outputs failed");
            _endpointsDirty = true;
        }

        foreach (var gone in _endpoints.Keys.Where(id => !found.Contains(id)).ToList())
        {
            foreach (var session in _sessions.Where(s => s.Value.OutputId == gone).ToList())
            {
                session.Value.Dispose();
                _sessions.Remove(session.Key);
            }

            _endpoints[gone].Dispose();
            _endpoints.Remove(gone);
        }

        return true;
    }

    private Endpoint Open(string id, IMMDevice device)
    {
        var name = FriendlyName(device) ?? id;
        var connectedTo = ConnectedDeviceId(device);
        var endpoint = new Endpoint(id, name, Classify(name, connectedTo), connectedTo, device, this);

        try
        {
            var iid = CoreAudioNative.AudioEndpointVolume;
            device.Activate(ref iid, CoreAudioNative.ClsctxAll, IntPtr.Zero, out var volume);
            endpoint.Volume = (IAudioEndpointVolume)volume;
            endpoint.Volume.RegisterControlChangeNotify(endpoint.VolumeCallback);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            _logger.LogWarning(e, "{Output}: no volume control", name);
            endpoint.Volume = null;
        }

        try
        {
            var iid = CoreAudioNative.AudioSessionManager2;
            device.Activate(ref iid, CoreAudioNative.ClsctxAll, IntPtr.Zero, out var manager);
            endpoint.SessionManager = (IAudioSessionManager2)manager;

            // Session notifications only start after the first enumeration.
            endpoint.SessionManager.GetSessionEnumerator(out var sessions);
            Marshal.ReleaseComObject(sessions);
            endpoint.SessionManager.RegisterSessionNotification(endpoint.SessionCallback);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            _logger.LogWarning(e, "{Output}: apps' volumes not available", name);
            endpoint.SessionManager = null;
        }

        _logger.LogInformation("Sound output: {Output} ({Kind}; {ConnectedTo})", name, endpoint.Kind, connectedTo ?? "topology unknown");
        return endpoint;
    }

    private static OutputKind Classify(string name, string? connectedTo)
    {
        if (name.Contains("SteelSeries Sonar", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.Sonar;
        }

        // e.g. {2}.\\?\root#media#0000#{...} for a software driver, {2}.\\?\hdaudio#func_01&ven_10ec... for hardware.
        if (connectedTo is not null && connectedTo.Contains(@"\\?\root#", StringComparison.OrdinalIgnoreCase))
        {
            return OutputKind.Virtual;
        }

        return VirtualNames.Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase)) ? OutputKind.Virtual : OutputKind.Physical;
    }

    private string? FriendlyName(IMMDevice device)
    {
        try
        {
            device.OpenPropertyStore(CoreAudioNative.StgmRead, out var store);
            try
            {
                var key = CoreAudioNative.FriendlyName;
                store.GetValue(ref key, out var value);
                try
                {
                    return value.VarType == CoreAudioNative.VtLpwstr ? Marshal.PtrToStringUni(value.Value) : null;
                }
                finally
                {
                    CoreAudioNative.PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch (COMException e)
        {
            _logger.LogDebug(e, "Reading an output's name failed");
            return null;
        }
    }

    private static string? ConnectedDeviceId(IMMDevice device)
    {
        object? topologyObject = null;
        IConnector? connector = null;
        try
        {
            var iid = CoreAudioNative.DeviceTopology;
            device.Activate(ref iid, CoreAudioNative.ClsctxAll, IntPtr.Zero, out topologyObject);
            var topology = (IDeviceTopology)topologyObject;
            topology.GetConnector(0, out connector);
            connector.GetDeviceIdConnectedTo(out var id);
            return id;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (connector is not null)
            {
                Marshal.ReleaseComObject(connector);
            }

            if (topologyObject is not null)
            {
                Marshal.ReleaseComObject(topologyObject);
            }
        }
    }

    private string? DefaultId()
    {
        if (!_defaultDirty)
        {
            return _defaultId;
        }

        _defaultDirty = false;
        try
        {
            _enumerator!.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var device);
            try
            {
                device.GetId(out var id);
                _defaultId = id;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch (COMException)
        {
            _defaultId = null; // no output at all
        }

        return _defaultId;
    }

    private List<SoundSession> ReadSessions()
    {
        var list = new List<SoundSession>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in _endpoints.Values)
        {
            if (endpoint.SessionManager is null)
            {
                continue;
            }

            try
            {
                endpoint.SessionManager.GetSessionEnumerator(out var enumerator);
                try
                {
                    enumerator.GetCount(out var count);
                    for (var i = 0; i < count; i++)
                    {
                        enumerator.GetSession(i, out var control);
                        if (Read(endpoint, control, seen) is { } session)
                        {
                            list.Add(session);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            catch (COMException e)
            {
                _logger.LogDebug(e, "Listing apps on {Output} failed", endpoint.Name);
            }
        }

        foreach (var gone in _sessions.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _sessions[gone].Dispose();
            _sessions.Remove(gone);
        }

        // Forget names of apps that are gone, so the cache can't grow with every process that ever played a sound.
        var live = _sessions.Values
            .Select(s => s.ProcessId != 0 ? "p" + s.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "a" + s.Executable)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _appNames.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _appNames.Remove(name);
        }

        return list;
    }

    private SoundSession? Read(Endpoint endpoint, IAudioSessionControl2 control, HashSet<string> seen)
    {
        var keep = false;
        try
        {
            control.GetState(out var state);
            if (state == AudioSessionState.Expired)
            {
                return null;
            }

            control.GetSessionInstanceIdentifier(out var instance);
            var key = endpoint.Id + "|" + instance;
            if (!_sessions.TryGetValue(key, out var tracked))
            {
                // A session shared by several processes (some browsers and launchers) reports process 0: its session
                // identifier still names the program, so it is listed under that program instead of being dropped.
                control.GetProcessId(out var pid);
                var system = control.IsSystemSoundsSession() == 0;
                var exe = system ? null : ExecutableOf(control);
                if (pid == 0 && !system && exe is null)
                {
                    return null;
                }

                var appId = system ? "system" : exe?.ToLowerInvariant();
                tracked = new TrackedSession(
                    key,
                    endpoint.Id,
                    (int)pid,
                    system,
                    AppName(control, (int)pid, system, exe),
                    appId,
                    control,
                    (ISimpleAudioVolume)control,
                    this);
                control.RegisterAudioSessionNotification(tracked.Events);
                _sessions[key] = tracked;
                keep = true;
            }

            seen.Add(key);
            tracked.Volume.GetMasterVolume(out var volume);
            tracked.Volume.GetMute(out var muted);
            return new SoundSession(
                key,
                tracked.ProcessId,
                tracked.AppName,
                tracked.IsSystemSounds,
                endpoint.Id,
                volume,
                muted,
                state == AudioSessionState.Active,
                tracked.AppId);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            _logger.LogDebug(e, "Reading an app's sound failed");
            return null;
        }
        finally
        {
            if (!keep)
            {
                Marshal.ReleaseComObject(control);
            }
        }
    }

    /// <summary>
    /// The program's file name from the session identifier, e.g. "firefox.exe" from
    /// "{0.0.0.00000000}.{…}|\Device\HarddiskVolume3\Program Files\Mozilla Firefox\firefox.exe%b{…}". Null when absent.
    /// </summary>
    internal static string? ExecutableFromSessionId(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        var start = sessionId.IndexOf('|', StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var end = sessionId.IndexOf("%b", start + 1, StringComparison.Ordinal);
        var path = end < 0 ? sessionId[(start + 1)..] : sessionId[(start + 1)..end];
        var slash = path.LastIndexOf('\\');
        var file = slash < 0 ? path : path[(slash + 1)..];
        return file.Length == 0 || file == "#" ? null : file;
    }

    private static string? ExecutableOf(IAudioSessionControl2 control)
    {
        try
        {
            control.GetSessionIdentifier(out var id);
            return ExecutableFromSessionId(id);
        }
        catch (COMException)
        {
            return null;
        }
    }

    private string AppName(IAudioSessionControl2 control, int pid, bool system, string? exe)
    {
        if (system)
        {
            return "System sounds";
        }

        var cacheKey = pid != 0 ? "p" + pid.ToString(System.Globalization.CultureInfo.InvariantCulture) : "a" + exe;
        if (_appNames.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        string? name = null;
        try
        {
            control.GetDisplayName(out var display);
            if (!string.IsNullOrWhiteSpace(display) && !display.StartsWith('@'))
            {
                name = display;
            }
        }
        catch (COMException)
        {
        }

        if (name is null && pid != 0)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                try
                {
                    name = process.MainModule?.FileVersionInfo.FileDescription;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException)
                {
                    // Elevated or protected process: its file name will do.
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    name = process.ProcessName;
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                name = null;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = exe is not null ? Path.GetFileNameWithoutExtension(exe) : $"App {pid}";
        }

        _appNames[cacheKey] = name;
        return name;
    }

    private bool OnEndpoint(string outputId, Action<Endpoint> change) => Mta(() =>
    {
        lock (_lock)
        {
            if (!Refresh() || !_endpoints.TryGetValue(outputId, out var endpoint) || endpoint.Volume is null)
            {
                return false;
            }

            try
            {
                change(endpoint);
                return true;
            }
            catch (COMException e)
            {
                _logger.LogWarning(e, "Changing {Output} failed", endpoint.Name);
                _endpointsDirty = true;
                return false;
            }
        }
    });

    private bool OnSession(string sessionId, Action<TrackedSession> change) => Mta(() =>
    {
        lock (_lock)
        {
            if (!Refresh())
            {
                return false;
            }

            if (!_sessions.ContainsKey(sessionId))
            {
                ReadSessions();
            }

            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                return false;
            }

            try
            {
                change(session);
                return true;
            }
            catch (COMException e)
            {
                _logger.LogWarning(e, "Changing {App}'s volume failed", session.AppName);
                return false;
            }
        }
    });

    private sealed class Endpoint(string id, string name, OutputKind kind, string? connectedTo, IMMDevice device, WindowsSoundBackend owner) : IDisposable
    {
        public string Id { get; } = id;

        public string Name { get; } = name;

        public OutputKind Kind { get; } = kind;

        public string? ConnectedTo { get; } = connectedTo;

        public IAudioEndpointVolume? Volume { get; set; }

        public IAudioSessionManager2? SessionManager { get; set; }

        public EndpointVolumeNotifications VolumeCallback { get; } = new(owner);

        public SessionCreatedNotifications SessionCallback { get; } = new(owner);

        public void Dispose()
        {
            if (Volume is not null)
            {
                try
                {
                    Volume.UnregisterControlChangeNotify(VolumeCallback);
                }
                catch (COMException)
                {
                }

                Marshal.ReleaseComObject(Volume);
            }

            if (SessionManager is not null)
            {
                try
                {
                    SessionManager.UnregisterSessionNotification(SessionCallback);
                }
                catch (COMException)
                {
                }

                Marshal.ReleaseComObject(SessionManager);
            }

            Marshal.ReleaseComObject(device);
        }
    }

    private sealed class TrackedSession(
        string id,
        string outputId,
        int processId,
        bool isSystemSounds,
        string appName,
        string? appId,
        IAudioSessionControl2 control,
        ISimpleAudioVolume volume,
        WindowsSoundBackend owner) : IDisposable
    {
        public string Id { get; } = id;

        public string OutputId { get; } = outputId;

        public int ProcessId { get; } = processId;

        public bool IsSystemSounds { get; } = isSystemSounds;

        public string AppName { get; } = appName;

        /// <summary>The program's file name, lower case ("discord.exe"), or "system"; null when unknown.</summary>
        public string? AppId { get; } = appId;

        /// <summary>The program's file name for the name cache.</summary>
        public string? Executable => AppId;

        public ISimpleAudioVolume Volume { get; } = volume;

        public SessionEventNotifications Events { get; } = new(owner);

        public void Dispose()
        {
            try
            {
                control.UnregisterAudioSessionNotification(Events);
            }
            catch (COMException)
            {
            }

            Marshal.ReleaseComObject(control);
        }
    }
}

// COM calls these from Windows' own threads. They only flag and queue: no locks, no Core Audio calls.

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class DeviceNotifications : IMMNotificationClient
{
    private readonly WindowsSoundBackend _owner;

    internal DeviceNotifications(WindowsSoundBackend owner) => _owner = owner;

    public int OnDeviceStateChanged(string deviceId, uint newState)
    {
        _owner.OnDevicesChanged();
        return 0;
    }

    public int OnDeviceAdded(string deviceId)
    {
        _owner.OnDevicesChanged();
        return 0;
    }

    public int OnDeviceRemoved(string deviceId)
    {
        _owner.OnDevicesChanged();
        return 0;
    }

    public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
    {
        if (flow == EDataFlow.Render)
        {
            _owner.OnDefaultChanged();
        }

        return 0;
    }

    public int OnPropertyValueChanged(string deviceId, PropertyKey key) => 0; // some drivers send these constantly
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class EndpointVolumeNotifications : IAudioEndpointVolumeCallback
{
    private readonly WindowsSoundBackend _owner;

    internal EndpointVolumeNotifications(WindowsSoundBackend owner) => _owner = owner;

    public int OnNotify(IntPtr notifyData)
    {
        _owner.Raise();
        return 0;
    }
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class SessionCreatedNotifications : IAudioSessionNotification
{
    private readonly WindowsSoundBackend _owner;

    internal SessionCreatedNotifications(WindowsSoundBackend owner) => _owner = owner;

    public int OnSessionCreated(IntPtr newSession)
    {
        _owner.Raise();
        return 0;
    }
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class SessionEventNotifications : IAudioSessionEvents
{
    private readonly WindowsSoundBackend _owner;

    internal SessionEventNotifications(WindowsSoundBackend owner) => _owner = owner;

    public int OnDisplayNameChanged(string name, ref Guid eventContext) => 0;

    public int OnIconPathChanged(string path, ref Guid eventContext) => 0;

    public int OnSimpleVolumeChanged(float volume, bool muted, ref Guid eventContext)
    {
        _owner.Raise();
        return 0;
    }

    public int OnChannelVolumeChanged(uint channelCount, IntPtr volumes, uint changedChannel, ref Guid eventContext) => 0;

    public int OnGroupingParamChanged(ref Guid grouping, ref Guid eventContext) => 0;

    public int OnStateChanged(AudioSessionState state)
    {
        _owner.Raise();
        return 0;
    }

    public int OnSessionDisconnected(AudioSessionDisconnectReason reason)
    {
        _owner.Raise();
        return 0;
    }
}
