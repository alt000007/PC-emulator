using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Desktop;

/// <summary>
/// A bigger mouse pointer on the PC while a phone controls it, so it's easy to see on the stream. The person's own size
/// is written to a file before the first change and put back when the last phone stopped controlling the PC, on the
/// emergency stop, when PocketPC closes and, after a crash, at the next start.
/// </summary>
public sealed class PointerSizeKeeper : IDisposable
{
    /// <summary>A reconnecting phone (Wi-Fi to mobile data) shouldn't make the pointer jump between sizes.</summary>
    public static readonly TimeSpan RestoreAfter = TimeSpan.FromSeconds(8);

    /// <summary>Windows' own pointer size slider goes from 1 (32 pixels) to 15 (256 pixels).</summary>
    public const int MaxStep = 15;

    private readonly IDesktopBackend _backend;
    private readonly string _path;
    private readonly Func<bool> _controlled;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private ITimer? _timer;
    private int? _original;

    /// <param name="controlled">Whether a phone streams or has the touchpad open now.</param>
    public PointerSizeKeeper(IDesktopBackend backend, string path, Func<bool> controlled, ILogger? logger = null, TimeProvider? time = null)
    {
        _backend = backend;
        _path = path;
        _controlled = controlled;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        if (ReadSaved() is { } left)
        {
            _original = left;
            Restore("PocketPC stopped while the pointer was bigger");
        }
    }

    /// <summary>The pointer is bigger because of a phone now.</summary>
    public bool Active
    {
        get
        {
            lock (_lock)
            {
                return _original is not null;
            }
        }
    }

    public static int Pixels(int step) => 32 + ((Math.Clamp(step, 1, MaxStep) - 1) * 16);

    /// <summary>Sets the pointer to a step of Windows' slider (2 to 15); 1 puts the person's own size back.</summary>
    public bool Set(int step)
    {
        if (step <= 1)
        {
            Restore("switched off on the phone");
            return true;
        }

        lock (_lock)
        {
            if (_original is null)
            {
                if (_backend.PointerSize is not { } now)
                {
                    return false; // can't be read, so it couldn't be put back either
                }

                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                AtomicFile.WriteAllText(_path, now.ToString(CultureInfo.InvariantCulture));
                _original = now;
            }

            // Never smaller than what the person already uses.
            return _backend.SetPointerSize(Math.Max(Pixels(step), _original.Value));
        }
    }

    /// <summary>A phone started or stopped controlling the PC.</summary>
    public void Update()
    {
        lock (_lock)
        {
            if (_original is null || _controlled())
            {
                _timer?.Dispose();
                _timer = null;
                return;
            }

            _timer ??= _time.CreateTimer(_ => RestoreIfUnused(), null, RestoreAfter, Timeout.InfiniteTimeSpan);
        }
    }

    public void Restore(string why)
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            if (_original is not { } size)
            {
                return;
            }

            if (!_backend.SetPointerSize(size))
            {
                _logger.LogWarning("Couldn't put the mouse pointer back to {Size} pixels; trying again at the next start", size);
                _original = null;
                return; // the file stays
            }

            _logger.LogInformation("Mouse pointer back to {Size} pixels ({Why})", size, why);
            _original = null;
            File.Delete(_path);
        }
    }

    public void Dispose() => Restore("PocketPC closed");

    private void RestoreIfUnused()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
        }

        if (!_controlled())
        {
            Restore("no phone controls the PC any more");
        }
    }

    private int? ReadSaved()
    {
        try
        {
            return File.Exists(_path) && int.TryParse(File.ReadAllText(_path), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                && size is >= 32 and <= 256 ? size : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
