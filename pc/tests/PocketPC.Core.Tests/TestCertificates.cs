using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PocketPC.Core.Security;

namespace PocketPC.Core.Tests;

internal static class TestCertificates
{
    /// <summary>A phone-like identity: self-signed P-256 client certificate.</summary>
    public static X509Certificate2 CreateClient(string name = "Test Phone")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        using var ephemeral = request.CreateSelfSigned(now, now.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>An HttpClient that behaves like the phone app: pins the PC fingerprint, presents its certificate.</summary>
    public static HttpClient PhoneClient(int port, string pinnedServerFingerprint, X509Certificate2? clientCertificate)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert is not null && Fingerprint.Matches(Fingerprint.Of(cert.GetRawCertData()), pinnedServerFingerprint),
                ClientCertificates = clientCertificate is null ? null : new X509CertificateCollection { clientCertificate },
                LocalCertificateSelectionCallback = clientCertificate is null ? null : (_, _, _, _, _) => clientCertificate,
            },
        };

        return new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{port}/") };
    }

    public static async Task<T> ReadJson<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>())!;
}

/// <summary>A phone's passkey in tests: a software P-256 key (the real one lives in the phone's secure hardware).</summary>
internal sealed class TestPasskey : IDisposable
{
    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public string PublicKey => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    public string Sign(string purpose, string deviceId, string challenge) =>
        Convert.ToBase64String(Key.SignData(
            PocketPC.Core.Security.SessionAuthority.SignedData(purpose, deviceId, challenge),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));

    /// <summary>Registers this passkey for the paired phone behind <paramref name="client"/> and sends the session token from then on.</summary>
    public async Task<string> RegisterAsync(HttpClient client, string deviceId)
    {
        var challenge = await Challenge(client);
        var response = await client.PostAsJsonAsync("v1/auth/register", new { publicKey = PublicKey, challenge, signature = Sign("register", deviceId, challenge) });
        response.EnsureSuccessStatusCode();
        return UseToken(client, (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("token").GetString()!);
    }

    /// <summary>Unlocks again (a fresh unlock) and sends the new token from then on.</summary>
    public async Task<string> UnlockAsync(HttpClient client, string deviceId)
    {
        var challenge = await Challenge(client);
        var response = await client.PostAsJsonAsync("v1/auth/unlock", new { challenge, signature = Sign("unlock", deviceId, challenge) });
        response.EnsureSuccessStatusCode();
        return UseToken(client, (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("token").GetString()!);
    }

    public static async Task<string> Challenge(HttpClient client)
    {
        var response = await client.PostAsync("v1/auth/challenge", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("challenge").GetString()!;
    }

    public static string UseToken(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Remove(PocketPC.Core.Security.SessionAuthority.HeaderName);
        client.DefaultRequestHeaders.Add(PocketPC.Core.Security.SessionAuthority.HeaderName, token);
        return token;
    }

    public void Dispose() => Key.Dispose();
}
