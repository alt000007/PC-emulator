using System.Text.Json.Serialization;

namespace PocketPC.Core.Devices;

/// <summary>
/// A phone that completed pairing. Contains no secrets: the phone proves it is this device
/// by presenting the TLS client certificate whose fingerprint is stored here.
/// </summary>
public sealed record PairedDevice
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Model { get; init; }

    public required string CertificateFingerprint { get; init; }

    public required DateTimeOffset PairedAt { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }

    public string? LastAddress { get; init; }

    /// <summary>The client name we registered in Sunshine, so revoking can find it again.</summary>
    public string? SunshineClientName { get; init; }

    /// <summary>Sunshine's id for this phone's streaming certificate, once Sunshine pairing finished.</summary>
    public string? SunshineClientUuid { get; init; }

    /// <summary>
    /// Whether this phone may use the Remote tab (screens, sound, power). Paired phones start allowed;
    /// the PC can switch it off without unpairing. Older devices.json files don't have it, so they read as allowed.
    /// </summary>
    public bool RemoteAllowed { get; init; } = true;

    /// <summary>
    /// The phone's passkey: the public half (X.509 SubjectPublicKeyInfo, base64) of an ECDSA P-256 key kept in the
    /// phone's secure hardware, usable only after the phone's fingerprint, face or screen lock. Null until the phone
    /// registered it after pairing, or after the PC reset it. Not a secret.
    /// </summary>
    public string? PasskeyPublicKey { get; init; }

    public DateTimeOffset? PasskeyRegisteredAt { get; init; }

    /// <summary>"Pixel 9 [3f9a1c2b]": the name plus the start of the id, for logs.</summary>
    [JsonIgnore]
    public string LogLabel => $"{Name} [{(Id.Length > 8 ? Id[..8] : Id)}]";
}
