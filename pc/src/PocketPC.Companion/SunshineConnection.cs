using PocketPC.Core.Sunshine;

namespace PocketPC.Companion;

/// <summary>
/// The current Sunshine install and API client. Re-detected on demand, so installing Sunshine
/// (or changing its port) while the companion runs only needs a "Refresh".
/// </summary>
internal sealed class SunshineConnection : ISunshineApi, IDisposable
{
    private readonly SunshineLoginStore _logins;
    private readonly string _certificateMemory;
    private SunshineApiClient? _client;
    private int _clientPort;

    /// <param name="certificateMemory">Where Sunshine's certificate is remembered (<see cref="SunshineCertificatePin"/>).</param>
    public SunshineConnection(SunshineLoginStore logins, string certificateMemory)
    {
        _logins = logins;
        _certificateMemory = certificateMemory;
        Reload();
    }

    public SunshineInstallation? Installation { get; private set; }

    public string? CertificateFingerprint { get; private set; }

    public int BasePort => Installation?.BasePort ?? SunshineInstallation.DefaultBasePort;

    /// <summary>Re-detects Sunshine; the API client is only replaced if its port or certificate changed.</summary>
    public void Reload()
    {
        Installation = SunshineInstallation.Detect(SunshineInstallation.DefaultWindowsCandidates());
        var fingerprint = Installation?.TryReadCertificateFingerprint();
        var port = Installation?.WebUiPort ?? SunshineInstallation.DefaultBasePort + 1;
        if (_client is not null && port == _clientPort && fingerprint == CertificateFingerprint)
        {
            return;
        }

        CertificateFingerprint = fingerprint;
        _clientPort = port;

        // The old client is not disposed: a pairing request may still be using it (they last up to a
        // minute). This only happens when Sunshine is (re)installed, so the small leak is fine.
        var pin = fingerprint is not null
            ? SunshineCertificatePin.Known(fingerprint, _certificateMemory)
            : SunshineCertificatePin.Remembered(_certificateMemory);
        _client = new SunshineApiClient(port, _logins.Load, pin);
    }

    /// <summary>
    /// Trust the certificate Sunshine presents next (after reinstalling Sunshine, when its certificate file can't be
    /// read). Only from the PC window.
    /// </summary>
    public void TrustNewCertificate() => _client?.Pin.Forget();

    public Uri WebUi => new($"https://localhost:{Installation?.WebUiPort ?? SunshineInstallation.DefaultBasePort + 1}/");

    public Task<SunshineAccess> CheckAccessAsync(CancellationToken ct = default) => _client!.CheckAccessAsync(ct);

    public Task<IReadOnlyList<SunshinePendingPairing>?> GetPendingPairingsAsync(CancellationToken ct = default) =>
        _client!.GetPendingPairingsAsync(ct);

    public Task<bool> SubmitPinAsync(string? pairingId, string pin, string clientName, CancellationToken ct = default) =>
        _client!.SubmitPinAsync(pairingId, pin, clientName, ct);

    public Task<IReadOnlyList<SunshineClient>> ListClientsAsync(CancellationToken ct = default) => _client!.ListClientsAsync(ct);

    public Task<bool?> SetClientEnabledAsync(string uuid, bool enabled, CancellationToken ct = default) =>
        _client!.SetClientEnabledAsync(uuid, enabled, ct);

    public Task<bool> UnpairAsync(string uuid, CancellationToken ct = default) => _client!.UnpairAsync(uuid, ct);

    public Task CloseRunningAppAsync(CancellationToken ct = default) => _client!.CloseRunningAppAsync(ct);

    public Task<bool> CreateInitialLoginAsync(SunshineLogin login, CancellationToken ct = default) =>
        _client!.CreateInitialLoginAsync(login, ct);

    public Task<string?> GetVersionAsync(CancellationToken ct = default) => _client!.GetVersionAsync(ct);

    /// <summary>
    /// Is Sunshine new enough? Asks the running Sunshine first (needs the login), then reads the installed version
    /// (Windows' uninstall entry, sunshine.exe's version resource) so a stopped or not-yet-set-up Sunshine is checked too.
    /// </summary>
    public async Task<SunshineVersionCheck> CheckVersionAsync(CancellationToken ct = default)
    {
        var running = await GetVersionAsync(ct);
        return SunshineVersionPolicy.CheckFirst(running, SunshineInstalledVersion.Read(Installation));
    }

    public void Dispose() => _client?.Dispose();
}
