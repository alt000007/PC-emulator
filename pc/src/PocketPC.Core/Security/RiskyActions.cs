using System.Text.Json;

namespace PocketPC.Core.Security;

/// <summary>
/// Remote actions that ask for a fresh passkey unlock (within <see cref="SessionAuthority.FreshWindow"/>) when the PC's
/// "Ask for the passkey again for risky actions" is on (the default): shutting down or restarting the PC, Peek
/// (a screenshot), taking over the mouse and keyboard (the touchpad, phone input on), running as administrator,
/// switching this protection off, restoring a settings backup (a backup can hold weaker settings than the current
/// ones) and a reset that forgets every paired phone. The ways out (emergency stop, normal resets, privacy off) never
/// ask. Reading the PC's clipboard, its window titles and pinning something to the quick launcher ask too, unless the
/// phone has the touchpad open (which asked already: <see cref="CoveredByTouchpad"/>). A phone's restore also never weakens the protections in <see cref="Remote.Safety.SettingsBackups.Protections"/>.
/// </summary>
public static class RiskyActions
{
    public const string Touchpad = "the touchpad (mouse and keyboard)";

    /// <summary>
    /// Commands that show or do no more than the open touchpad can: a phone that confirmed the passkey for it isn't asked again.
    /// </summary>
    public static bool CoveredByTouchpad(string? action) => action is "clipboard.get" or "windows.list" or "launcher.add";

    /// <summary>What makes the command risky (shown on the phone), or null.</summary>
    public static string? Describe(string? action, JsonElement? args)
    {
        switch (action)
        {
            case "power.action":
                return Text(args, "action") switch
                {
                    "shutdown" => "shut down the PC",
                    "restart" => "restart the PC",
                    "sleep" => "put the PC to sleep",
                    _ => null,
                };
            case "status.peek":
                return "Peek (a screenshot of the PC)";
            case "input.set":
                if (Bool(args, "phoneInput") == true)
                {
                    return "phone input on";
                }

                if (Bool(args, "overlayAllowed") == true)
                {
                    return "the on-screen controller";
                }

                if (Bool(args, "localInputWins") == false)
                {
                    return "real mouse and keyboard no longer pausing the phone";
                }

                if (Bool(args, "riskyNeedsPasskey") == false)
                {
                    return "risky actions without the passkey";
                }

                return null;
            case "clipboard.get":
                return "reading the PC's clipboard";
            case "windows.list":
                return "the PC's open windows";
            case "launcher.add":
                return "pinning something to the quick launcher";
            case "input.adminMode":
                return Bool(args, "enabled") == true ? "running PocketPC as administrator" : null;
            case "settings.restore":
                return "restoring a settings backup";
            case "settings.reset":
                // A normal reset (input or everything, pairing kept) is a way out and never asks.
                return Bool(args, "forgetPairing") == true ? "forgetting every paired phone" : null;
            default:
                return null;
        }
    }

    private static string? Text(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool? Bool(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : null;
}
