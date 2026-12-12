using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Display;
using PocketPC.Core.Remote.Power;
using PocketPC.Core.Remote.Privacy;
using PocketPC.Core.Remote.Sound;
using PocketPC.Core.Sunshine;

namespace PocketPC.Core.Remote.Safety;

/// <summary>The ways back the safety rules use: screens, sound, power and streams. Tests use a fake.</summary>
public interface ISafetyActions
{
    /// <summary>Privacy mode is on.</summary>
    bool PrivacyOn { get; }

    /// <summary>Privacy mode is on, or a phone switched a screen off.</summary>
    bool DisplayDark { get; }

    /// <summary>
    /// Turns privacy mode off (screens restored exactly), every screen a phone switched off back on, and Windows
    /// dimming back to 100 %.
    /// </summary>
    Task<string> RestoreDisplayAsync(string source);

    /// <summary>Unmutes what privacy mode muted and lifts the volume cap (which would otherwise push the PC's own volume back down).</summary>
    Task<string> RestoreAudioAsync(string source);

    /// <summary>Keep-awake off and any shutdown/restart/sleep/lock countdown cancelled.</summary>
    string StopPower(string source);

    /// <summary>Ends every running stream in Sunshine, which lets go of everything a phone held (buttons, keys, virtual gamepads).</summary>
    Task<string> EndStreamsAsync(CancellationToken ct);
}

/// <summary>The real ways back, through the companion's own controllers and Sunshine. Any of them may be missing.</summary>
public sealed class CompanionSafetyActions(
    PrivacyController? privacy,
    DisplayController? display,
    SoundController? sound,
    PowerController? power,
    ISunshineApi? sunshine,
    string? sunshineRecoveryFile = null,
    ILogger? logger = null) : ISafetyActions
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public bool PrivacyOn => privacy?.IsOn == true;

    public bool DisplayDark => PrivacyOn || ScreensOff().Count > 0;

    public async Task<string> RestoreDisplayAsync(string source)
    {
        var parts = new List<string>();
        if (privacy is { IsOn: true })
        {
            var outcome = await privacy.SetFromPcAsync(false, source);
            parts.Add(outcome.NotRestored.Count == 0
                ? "privacy mode off"
                : "privacy mode off (not restored: " + string.Join(", ", outcome.NotRestored) + ")");
        }

        if (display is not null)
        {
            var off = ScreensOff();
            foreach (var id in off)
            {
                display.SetPower(id, true);
            }

            // Windows HDR back on wherever PocketPC switched it off (a stream, privacy mode), then the dimming is put
            // back the way that works in the colour mode the screens end up in.
            var hdrOn = 0;
            try
            {
                hdrOn = await display.ReleaseAllHdrAsync();
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Switching Windows HDR back on failed");
            }

            var undimmed = display.ClearWindowsDimming();
            if (off.Count + undimmed > 0)
            {
                await display.FlushAsync();
            }

            if (off.Count > 0)
            {
                parts.Add(off.Count == 1 ? "1 screen on" : $"{off.Count} screens on");
            }

            if (hdrOn > 0)
            {
                parts.Add(hdrOn == 1 ? "HDR back on on 1 screen" : $"HDR back on on {hdrOn} screens");
            }

            if (undimmed > 0)
            {
                parts.Add(undimmed == 1 ? "Windows dimming off on 1 screen" : $"Windows dimming off on {undimmed} screens");
            }
        }

        return parts.Count == 0 ? "screens already on" : string.Join(", ", parts);
    }

    public Task<string> RestoreAudioAsync(string source)
    {
        if (sound is null)
        {
            return Task.FromResult("no sound control");
        }

        var parts = new List<string>();
        if (sound.Holding && !PrivacyOn)
        {
            var notRestored = sound.Release();
            parts.Add(notRestored.Count == 0 ? "room unmuted" : "room unmuted (not restored: " + string.Join(", ", notRestored) + ")");
        }

        if (sound.LiftCap(source))
        {
            parts.Add("volume cap off");
        }

        return Task.FromResult(parts.Count == 0 ? "sound already free" : string.Join(", ", parts));
    }

    public string StopPower(string source)
    {
        if (power is null)
        {
            return "no power control";
        }

        var parts = new List<string>();
        if (power.KeepAwake)
        {
            power.SetKeepAwake(false, null);
            parts.Add("keep-awake off");
        }

        if (power.Pending is { } pending && power.Cancel(source))
        {
            parts.Add(pending.Action.ToString().ToLowerInvariant() + " countdown cancelled");
        }

        return parts.Count == 0 ? "nothing to stop" : string.Join(", ", parts);
    }

    public async Task<string> EndStreamsAsync(CancellationToken ct)
    {
        if (sunshine is null)
        {
            return "no Sunshine";
        }

        try
        {
            return await SunshineStreams.EndAllAsync(sunshine, sunshineRecoveryFile, _logger, ct);
        }
        catch (Exception e) when (e is SunshineApiException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(e, "Couldn't end the streams through Sunshine");
            return "couldn't reach Sunshine to end the stream: " + e.Message;
        }
    }

    private List<string> ScreensOff()
    {
        if (display is null)
        {
            return [];
        }

        return display.Monitors.Where(m => display.CurrentValues(m.Id).On == false).Select(m => m.Id).ToList();
    }
}
