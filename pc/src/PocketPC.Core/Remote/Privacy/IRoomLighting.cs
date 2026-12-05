namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// What a lighting app did with "lights off". "Verify, never assume": only <see cref="Confirmed"/> means the lights
/// are known to be off. The lighting APIs PocketPC uses (Logitech's LED SDK, SteelSeries GameSense) can't read the
/// lighting back, so the best they can say is <see cref="SentNotConfirmed"/>.
/// </summary>
public enum LightingState
{
    /// <summary>The app reported the lights as off (read back).</summary>
    Confirmed,

    /// <summary>The app accepted the command but can't report what the lights show.</summary>
    SentNotConfirmed,

    /// <summary>Something has to be set up or switched on first (<see cref="LightingResult.Fix"/> says what).</summary>
    NeedsSetup,

    /// <summary>Not possible on this PC (<see cref="LightingResult.Reason"/> says why), e.g. no device connected.</summary>
    Unavailable,

    /// <summary>The app was asked and refused or didn't answer.</summary>
    Failed,

    /// <summary>Nothing sent yet (privacy mode isn't keeping the lights off) and nothing known to be in the way.</summary>
    Ready,
}

/// <summary>One lighting app's answer, with the reason and the one step that fixes it (when there is one).</summary>
public sealed record LightingResult(LightingState State, string? Reason = null, string? Fix = null)
{
    /// <summary>The command reached the app (confirmed or not).</summary>
    public bool Sent => State is LightingState.Confirmed or LightingState.SentNotConfirmed;

    /// <summary>Sent; <paramref name="fix"/> is what to try if the lights didn't change.</summary>
    public static LightingResult SentUnconfirmed(string? reason = null, string? fix = null) => new(LightingState.SentNotConfirmed, reason, fix);

    public static LightingResult NeedsSetup(string reason, string fix) => new(LightingState.NeedsSetup, reason, fix);

    public static LightingResult Unavailable(string reason, string? fix = null) => new(LightingState.Unavailable, reason, fix);

    public static LightingResult Failed(string reason, string? fix = null) => new(LightingState.Failed, reason, fix);

    public static LightingResult Ready { get; } = new(LightingState.Ready);

    /// <summary>"confirmed", "sent_not_confirmed", "needs_setup", "unavailable", "failed" or "ready" (for the phone).</summary>
    public string StateName => State switch
    {
        LightingState.Confirmed => "confirmed",
        LightingState.SentNotConfirmed => "sent_not_confirmed",
        LightingState.NeedsSetup => "needs_setup",
        LightingState.Unavailable => "unavailable",
        LightingState.Ready => "ready",
        _ => "failed",
    };
}

/// <summary>One app's state in privacy mode's lighting list.</summary>
public sealed record LightingAppStatus(string Name, LightingResult Result);

/// <summary>
/// What privacy mode needs from RGB lighting: switch it off and keep it off, then hand it back. Nothing is saved or
/// changed in the lighting apps' own settings, so handing it back is an exact restore: each app shows your own
/// lighting again.
/// </summary>
public interface IRoomLighting
{
    /// <summary>
    /// The lighting apps PocketPC offers on this PC, e.g. "SteelSeries GG": installed and with something to light
    /// (an app whose devices aren't connected isn't offered). Empty when none.
    /// </summary>
    IReadOnlyList<string> Apps { get; }

    /// <summary>Whether the lighting is being kept off.</summary>
    bool Holding { get; }

    /// <summary>
    /// Offered apps that didn't take the command at the last try (not running, needs setup, refused). Empty when all
    /// did. An app that took it but can't confirm it isn't listed here; see <see cref="Status"/>.
    /// </summary>
    IReadOnlyList<string> Failed { get; }

    /// <summary>
    /// Every installed app with its state: the last answer while held, else whether it's ready (needs setup,
    /// unavailable and why). Never says "confirmed" unless the app read the lights back.
    /// </summary>
    IReadOnlyList<LightingAppStatus> Status { get; }

    /// <summary>Raised (on any thread) when <see cref="Failed"/> or <see cref="Status"/> changes.</summary>
    event EventHandler? Changed;

    /// <summary>Switches the lighting off and keeps it off (trying again now and then) until <see cref="ReleaseAsync"/>.</summary>
    Task HoldOffAsync();

    /// <summary>Hands the lighting back to each app. No-op when not holding.</summary>
    Task ReleaseAsync();
}

/// <summary>One lighting app (SteelSeries GG, Logitech G HUB…).</summary>
public interface ILightingApp
{
    /// <summary>How the app is shown to you, e.g. "SteelSeries GG".</summary>
    string Name { get; }

    /// <summary>Whether the app is installed (cheap: no connection is made).</summary>
    bool Installed { get; }

    /// <summary>
    /// Cheap check before anything is sent (no connection): why this app can't be used right now, or null when it
    /// can be tried. Unavailable results (e.g. no SteelSeries device connected) mean the app isn't offered at all.
    /// </summary>
    LightingResult? Check() => null;

    /// <summary>
    /// Makes every light the app controls black. Called again every few seconds while held (apps give lighting back
    /// when they stop hearing from us, and an app that wasn't running may have started).
    /// </summary>
    Task<LightingResult> TurnOffAsync(CancellationToken cancellation);

    /// <summary>Lets the app show its own lighting again.</summary>
    Task ReleaseAsync(CancellationToken cancellation);
}
