namespace PocketPC.Core.Remote.Privacy;

/// <summary>
/// What privacy mode needs from RGB lighting: switch it off and keep it off, then hand it back. Nothing is saved or
/// changed in the lighting apps' own settings, so handing it back is an exact restore: each app shows your own
/// lighting again.
/// </summary>
public interface IRoomLighting
{
    /// <summary>The lighting apps PocketPC can switch off on this PC, e.g. "SteelSeries GG". Empty when none is installed.</summary>
    IReadOnlyList<string> Apps { get; }

    /// <summary>Whether the lighting is being kept off.</summary>
    bool Holding { get; }

    /// <summary>Installed apps that didn't switch off at the last try (not running, or they refused). Empty when all did.</summary>
    IReadOnlyList<string> Failed { get; }

    /// <summary>Raised (on any thread) when <see cref="Failed"/> changes, e.g. an app that wasn't running started.</summary>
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
    /// Makes every light the app controls black. Called again every few seconds while held (apps give lighting back
    /// when they stop hearing from us, and an app that wasn't running may have started). False when it couldn't.
    /// </summary>
    Task<bool> TurnOffAsync(CancellationToken cancellation);

    /// <summary>Lets the app show its own lighting again.</summary>
    Task ReleaseAsync(CancellationToken cancellation);
}
