using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Sound;
using Windows.Media.Control;

namespace PocketPC.Companion;

/// <summary>
/// What's playing and the media keys, through Windows' own media sessions (the ones the volume flyout shows: Spotify,
/// browsers, the Media Player…). Event-driven: Windows says when the app, track or play state changes.
/// </summary>
internal sealed class WindowsMediaBackend : IMediaBackend, IDisposable
{
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly Task _ready;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private volatile MediaInfo? _current;
    private bool _disposed;

    public WindowsMediaBackend(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _ready = Task.Run(InitAsync);
    }

    public event EventHandler? Changed;

    /// <summary>Why media sessions aren't available, or null.</summary>
    public string? InitError { get; private set; }

    /// <summary>Waits (up to <paramref name="timeout"/>) for the first read (diagnostics).</summary>
    public Task WaitReadyAsync(TimeSpan timeout) => Task.WhenAny(_ready, Task.Delay(timeout));

    public MediaInfo? Current() => _current;

    public async Task<bool> SendAsync(MediaAction action)
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_lock)
        {
            session = _session;
        }

        if (session is null)
        {
            return false;
        }

        try
        {
            return action switch
            {
                MediaAction.Next => await session.TrySkipNextAsync(),
                MediaAction.Previous => await session.TrySkipPreviousAsync(),
                _ => await session.TryTogglePlayPauseAsync(),
            };
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Media key {Action} failed", action);
            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            if (_manager is not null)
            {
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            }

            Detach();
        }
    }

    private async Task InitAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _manager = manager;
                _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            }

            await SwitchAsync();
        }
        catch (Exception e)
        {
            InitError = e.Message;
            _logger.LogWarning(e, "Windows media sessions aren't available; play/pause from the phone won't work");
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) =>
        _ = SwitchAsync();

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        _ = RefreshAsync();

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        _ = RefreshAsync();

    private async Task SwitchAsync()
    {
        lock (_lock)
        {
            if (_disposed || _manager is null)
            {
                return;
            }

            Detach();
            try
            {
                _session = _manager.GetCurrentSession();
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Reading the current media session failed");
                _session = null;
            }

            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            }
        }

        await RefreshAsync();
    }

    private void Detach()
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            _session = null;
        }
    }

    private async Task RefreshAsync()
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_lock)
        {
            session = _session;
        }

        MediaInfo? info = null;
        if (session is not null)
        {
            try
            {
                var properties = await session.TryGetMediaPropertiesAsync();
                var playback = session.GetPlaybackInfo();
                info = new MediaInfo(
                    FriendlyApp(session.SourceAppUserModelId),
                    string.IsNullOrWhiteSpace(properties?.Title) ? null : properties.Title,
                    string.IsNullOrWhiteSpace(properties?.Artist) ? null : properties.Artist,
                    playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    playback.Controls.IsPreviousEnabled,
                    playback.Controls.IsNextEnabled);
            }
            catch (Exception e)
            {
                // The app closed meanwhile; the next session change brings the new state.
                _logger.LogDebug(e, "Reading the media session failed");
            }
        }

        _current = info;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"Spotify.exe" → "Spotify"; "SpotifyAB.SpotifyMusic_zpt5…!Spotify" → "Spotify"; Firefox's hash id → "Browser".</summary>
    internal static string FriendlyApp(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return "Media";
        }

        var name = appId.Contains('!') ? appId[(appId.LastIndexOf('!') + 1)..] : appId;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        if (name.Length >= 12 && name.All(Uri.IsHexDigit))
        {
            return "Browser";
        }

        return name.Length == 0 ? "Media" : name;
    }
}
