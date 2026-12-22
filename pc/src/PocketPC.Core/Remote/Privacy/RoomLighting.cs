using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// RGB off for privacy mode, across every installed lighting app.
/// <list type="bullet">
/// <item>While held, each app is told again every <see cref="KeepAliveInterval"/>: lighting APIs give the lighting
/// back when they stop hearing from the program that set it, and an app that wasn't running may have started. That
/// timer only exists while privacy mode keeps the lighting off.</item>
/// <item>Releasing hands the lighting back to each app that was switched off; nothing in the apps' own settings was
/// changed.</item>
/// <item>One app failing (not running, refusing, crashing) never stops the others.</item>
/// <item>Verify, never assume: each app's last answer is kept (<see cref="Status"/>). An app that accepted the command
/// but can't read the lights back is "sent, not confirmed", never "off".</item>
/// <item>An app whose <see cref="ILightingApp.Check"/> says it's unavailable (e.g. no SteelSeries device connected)
/// isn't offered and nothing is sent to it.</item>
/// </list>
/// </summary>
public sealed class RoomLighting : IRoomLighting, IDisposable
{
    /// <summary>How often the lighting is switched off again while held (SteelSeries gives it back after 15 s of silence).</summary>
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private readonly IReadOnlyList<ILightingApp> _apps;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly HashSet<ILightingApp> _switchedOff = [];
    private readonly Dictionary<string, LightingResult> _results = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _failed = [];
    private ITimer? _keepAlive;
    private bool _holding;
    private bool _disposed;

    public RoomLighting(IEnumerable<ILightingApp> apps, ILogger? logger = null, TimeProvider? time = null)
    {
        _apps = apps.ToList();
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<string> Apps => _apps.Where(a => IsInstalled(a) && Check(a)?.State != LightingState.Unavailable).Select(a => a.Name).ToList();

    public bool Holding
    {
        get
        {
            lock (_lock)
            {
                return _holding;
            }
        }
    }

    public IReadOnlyList<string> Failed
    {
        get
        {
            lock (_lock)
            {
                return _failed;
            }
        }
    }

    public IReadOnlyList<LightingAppStatus> Status
    {
        get
        {
            var list = new List<LightingAppStatus>();
            foreach (var app in _apps.Where(IsInstalled))
            {
                LightingResult? last;
                bool holding;
                lock (_lock)
                {
                    holding = _holding;
                    last = _results.GetValueOrDefault(app.Name);
                }

                // While held: the last answer. Otherwise: what's in the way, if anything.
                list.Add(new LightingAppStatus(app.Name, holding && last is not null ? last : Check(app) ?? LightingResult.Ready));
            }

            return list;
        }
    }

    public async Task HoldOffAsync()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _holding = true; // set before the first await: a release right after this call always wins
            _keepAlive ??= _time.CreateTimer(_ => _ = KeepAliveAsync(), null, KeepAliveInterval, KeepAliveInterval);
        }

        await ApplyAsync(wait: true);
    }

    public async Task ReleaseAsync()
    {
        lock (_lock)
        {
            if (!_holding)
            {
                return;
            }

            _holding = false;
            _keepAlive?.Dispose();
            _keepAlive = null;
        }

        await _busy.WaitAsync();
        try
        {
            List<ILightingApp> apps;
            lock (_lock)
            {
                apps = [.. _switchedOff];
                _switchedOff.Clear();
            }

            foreach (var app in apps)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(CallTimeout);
                    await app.ReleaseAsync(timeout.Token).WaitAsync(timeout.Token);
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "Handing the lighting back to {App} failed", app.Name);
                }
            }
        }
        finally
        {
            _busy.Release();
        }

        lock (_lock)
        {
            _results.Clear();
        }

        SetFailed([], force: true);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _holding = false;
            _keepAlive?.Dispose();
            _keepAlive = null;
        }
    }

    /// <summary>One keep-alive round now (tests; the timer calls this every few seconds while held).</summary>
    internal Task KeepAliveNowAsync() => ApplyAsync(wait: false);

    private async Task KeepAliveAsync()
    {
        try
        {
            await ApplyAsync(wait: false);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Keeping the lighting off failed");
        }
    }

    /// <summary>
    /// Switches every offered app off; one round at a time, and never after a release. A keep-alive round
    /// (<paramref name="wait"/> false) is skipped while another is still running (an app is slow), so they never pile up.
    /// </summary>
    private async Task ApplyAsync(bool wait)
    {
        if (wait)
        {
            await _busy.WaitAsync();
        }
        else if (!await _busy.WaitAsync(0))
        {
            return;
        }

        try
        {
            var failed = new List<string>();
            var changed = false;
            foreach (var app in _apps)
            {
                if (!Holding)
                {
                    return; // released meanwhile: don't switch anything off again
                }

                if (!IsInstalled(app))
                {
                    continue;
                }

                LightingResult result;
                if (Check(app) is { } blocked)
                {
                    // Nothing is sent: unavailable apps aren't offered at all; one that needs setup is reported.
                    result = blocked;
                    if (blocked.State != LightingState.Unavailable)
                    {
                        failed.Add(app.Name);
                    }
                }
                else
                {
                    lock (_lock)
                    {
                        _switchedOff.Add(app); // released even if this call fails halfway
                    }

                    try
                    {
                        using var timeout = new CancellationTokenSource(CallTimeout);
                        result = await app.TurnOffAsync(timeout.Token).WaitAsync(timeout.Token); // a hung app can't hold up privacy mode
                    }
                    catch (Exception e)
                    {
                        _logger.LogWarning(e, "Switching {App} lighting off failed", app.Name);
                        result = LightingResult.Failed(e is TimeoutException or OperationCanceledException ? "no answer within 10 s" : e.Message);
                    }

                    if (!result.Sent)
                    {
                        failed.Add(app.Name);
                    }
                }

                lock (_lock)
                {
                    if (!_results.TryGetValue(app.Name, out var before) || before != result)
                    {
                        _results[app.Name] = result;
                        changed = true;
                    }
                }
            }

            if (Holding)
            {
                SetFailed(failed, force: changed);
            }
        }
        finally
        {
            _busy.Release();
        }
    }

    private void SetFailed(List<string> failed, bool force)
    {
        lock (_lock)
        {
            if (_failed.SequenceEqual(failed) && !force)
            {
                return;
            }

            _failed = failed;
        }

        if (failed.Count > 0)
        {
            _logger.LogInformation("Lighting not switched off: {Apps}", string.Join(", ", failed));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool IsInstalled(ILightingApp app)
    {
        try
        {
            return app.Installed;
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Couldn't tell whether {App} is installed", app.Name);
            return false;
        }
    }

    private LightingResult? Check(ILightingApp app)
    {
        try
        {
            return app.Check();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Checking {App} failed", app.Name);
            return null; // try it; its own answer will say what's wrong
        }
    }
}
