using System.Globalization;
using System.Net;
using System.Text.Json;
using PocketPC.Core.Net;

namespace PocketPC.Core.Remote.Access;

/// <summary>What Tailscale on this PC reports about itself.</summary>
/// <param name="State">
/// <c>running</c> (connected), <c>starting</c>, <c>stopped</c> (switched off in Tailscale's menu), <c>needs_login</c>
/// (signed out, or its key expired), <c>needs_approval</c> (waiting for an admin in the Tailscale admin console),
/// <c>other_user</c> (another Windows user's Tailscale), <c>not_running</c> (installed, but its service doesn't
/// answer), <c>not_installed</c> or <c>unknown</c>.
/// </param>
/// <param name="Address">The PC's Tailscale IPv4 address (100.64.0.0/10), stable for this PC.</param>
/// <param name="Name">Its MagicDNS name, e.g. <c>gaming-pc.tail1234.ts.net</c>.</param>
/// <param name="KeyExpiry">When its Tailscale key expires; null when key expiry is off (or unknown).</param>
public sealed record TailscaleStatus(string State, string? Address, string? Name, DateTimeOffset? KeyExpiry)
{
    public static readonly TailscaleStatus NotInstalled = new("not_installed", null, null, null);
    public static readonly TailscaleStatus NotRunning = new("not_running", null, null, null);
    public static readonly TailscaleStatus Unknown = new("unknown", null, null, null);

    /// <summary>
    /// Reads the output of <c>tailscale status --json --peers=false</c>. Only the PC's own state, address, name and
    /// key expiry are taken; everything else (the account name, other devices) is ignored and never published.
    /// </summary>
    public static TailscaleStatus Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Unknown;
            }

            var state = Text(root, "BackendState") switch
            {
                "Running" => "running",
                "Starting" => "starting",
                "Stopped" => "stopped",
                "NeedsLogin" => "needs_login",
                "NeedsMachineAuth" => "needs_approval",
                "InUseOtherUser" => "other_user",
                _ => "unknown",
            };

            var self = root.TryGetProperty("Self", out var s) && s.ValueKind == JsonValueKind.Object ? s : (JsonElement?)null;
            var address = (self is { } me ? TailnetAddress(me) : null) ?? TailnetAddress(root);
            var name = self is { } m2 ? Text(m2, "DNSName")?.TrimEnd('.') : null;
            DateTimeOffset? expiry = null;
            if (self is { } m3 && Text(m3, "KeyExpiry") is { } text
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                && parsed.Year > 2000)
            {
                expiry = parsed;
            }

            return new TailscaleStatus(state, address, string.IsNullOrEmpty(name) ? null : name, expiry);
        }
        catch (JsonException)
        {
            return Unknown;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? TailnetAddress(JsonElement element)
    {
        if (!element.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var ip in ips.EnumerateArray())
        {
            if (ip.ValueKind == JsonValueKind.String && IPAddress.TryParse(ip.GetString(), out var parsed) && HostAddresses.IsTailnet(parsed))
            {
                return parsed.ToString();
            }
        }

        return null;
    }
}

/// <summary>Asks Tailscale on this PC how it is doing.</summary>
public interface ITailscaleProbe
{
    /// <summary>Raised when the PC's network addresses change (Tailscale connecting or disconnecting does that).</summary>
    event EventHandler? Changed;

    /// <summary>Asks Tailscale; can take a few seconds. Never throws.</summary>
    TailscaleStatus Read();
}
