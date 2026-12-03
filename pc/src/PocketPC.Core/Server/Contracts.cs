using System.Text.Json;

namespace PocketPC.Core.Server;

// JSON contracts of the phone ↔ companion API (camelCase on the wire). See docs/PAIRING.md and docs/REMOTE-API.md.

public sealed record HelloResponse(int ApiVersion, string PcId, string PcName, bool PairingOpen);

public sealed record PairRequest(string? DeviceName, string? DeviceModel, string? Proof);

public sealed record PairResponse(
    string DeviceId,
    string PcId,
    string PcName,
    string ServerProof,
    SunshineInfo Sunshine);

public sealed record SunshineInfo(bool Installed, int HttpPort, string? CertificateFingerprint);

public sealed record SunshinePairRequest(string? Pin);

public sealed record SunshinePairResponse(bool Paired, string? Error);

public sealed record StatusResponse(string PcId, string PcName, string DeviceId, string DeviceName, SunshineInfo Sunshine);

public sealed record ErrorResponse(string Error);

// Remote tab (/v1/remote/*)

/// <summary>Every section the Remote tab can show right now; a feature the PC doesn't offer has no section.</summary>
public sealed record RemoteStateResponse(int RemoteApi, IReadOnlyDictionary<string, JsonElement> Sections);

public sealed record RemoteCommandRequest(string? Action, JsonElement? Args);

public sealed record RemoteCommandResponse(bool Ok, JsonElement? Result);

public sealed record RemoteErrorResponse(string Error, string? Detail);
