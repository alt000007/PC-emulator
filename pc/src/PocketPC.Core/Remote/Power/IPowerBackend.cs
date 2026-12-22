namespace PocketPC.Core.Remote.Power;

/// <summary>What the phone can ask the PC to do after a countdown.</summary>
public enum PowerAction
{
    Lock,
    Sleep,
    Restart,
    Shutdown,
}

/// <summary>
/// What Windows did with PocketPC's own keep-awake request: <see cref="Active"/> only when Windows accepted it (the
/// request is held by PocketPC, so this needs no administrator); <see cref="Problem"/> says why not.
/// </summary>
public sealed record KeepAwakeStatus(bool Requested, bool Active, string? Problem);

/// <summary>Windows power and system settings.</summary>
public interface IPowerBackend
{
    /// <summary>Keeps the PC from sleeping (a power request; the screens may still turn off). Idempotent.</summary>
    void SetKeepAwake(bool on);

    /// <summary>PocketPC's own keep-awake request as Windows took it; null when this backend can't tell.</summary>
    KeepAwakeStatus? KeepAwake => null;

    /// <summary>Locks, sleeps, restarts or shuts down now. False when Windows refused.</summary>
    bool Execute(PowerAction action);

    /// <summary>
    /// Whether PocketPC's Windows session is locked right now (the lock screen is up); null when this backend can't tell.
    /// Used to check that a lock really happened: Windows' lock call only starts it.
    /// </summary>
    bool? IsLocked() => null;

    /// <summary>Night light on or off; null when this Windows doesn't have it (or its layout is unknown).</summary>
    bool? NightLight();

    bool SetNightLight(bool on);

    /// <summary>Whether Windows' notifications are switched off (Do Not Disturb); null when unknown.</summary>
    bool? NotificationsOff();

    bool SetNotificationsOff(bool off);
}
