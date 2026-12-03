namespace PocketPC.Core.Remote.Power;

/// <summary>What the phone can ask the PC to do after a countdown.</summary>
public enum PowerAction
{
    Lock,
    Sleep,
    Restart,
    Shutdown,
}

/// <summary>Windows power and system settings.</summary>
public interface IPowerBackend
{
    /// <summary>Keeps the PC from sleeping (a power request; the screens may still turn off). Idempotent.</summary>
    void SetKeepAwake(bool on);

    /// <summary>Locks, sleeps, restarts or shuts down now. False when Windows refused.</summary>
    bool Execute(PowerAction action);

    /// <summary>Night light on or off; null when this Windows doesn't have it (or its layout is unknown).</summary>
    bool? NightLight();

    bool SetNightLight(bool on);

    /// <summary>Whether Windows' notifications are switched off (Do Not Disturb); null when unknown.</summary>
    bool? NotificationsOff();

    bool SetNotificationsOff(bool off);
}
