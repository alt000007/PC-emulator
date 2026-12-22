using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Devices;

namespace PocketPC.Core.Security;

/// <summary>What the PC answers a phone's session token.</summary>
public enum SessionCheck
{
    Ok,

    /// <summary>The phone never registered a passkey (or the PC reset it): <c>passkey_not_registered</c>.</summary>
    NotRegistered,

    /// <summary>No token sent: <c>session_required</c>.</summary>
    Missing,

    /// <summary>Unknown, locked, idle too long or too old: <c>session_expired</c>.</summary>
    Expired,
}

/// <summary>A new session: the token the phone sends with every request, and when it ends at the latest.</summary>
public sealed record SessionGrant(string Token, DateTimeOffset ExpiresAt, TimeSpan IdleTimeout);

/// <summary>
/// The passkey lock, PC side. After pairing, the phone registers a passkey: the public half of a key its secure
/// hardware only uses after the phone's fingerprint, face or screen lock. To unlock, the phone signs a one-time challenge
/// from the PC with it and gets a short-lived session token. Remote commands, the live connection and the touchpad need
/// a valid token, on top of the paired phone's certificate. So a stolen phone with the app open in the background still
/// needs the owner's fingerprint once the token runs out or the app locks.
/// <list type="bullet">
/// <item>Tokens live in memory only, stored as SHA-256 hashes: nothing to steal from the disk, and a restart of PocketPC
/// locks every phone.</item>
/// <item>A token ends after <see cref="IdleTimeout"/> without a request, after <see cref="MaxLifetime"/> in any case,
/// when the phone locks (<see cref="Lock"/>), and when the PC resets the passkey or forgets the phone.</item>
/// <item>A passkey is registered once; only the PC can reset it (<see cref="ResetPasskey"/>, tray menu), never the
/// phone alone.</item>
/// <item>Riskier actions (shut down, restart, the touchpad, Peek, phone input on) can ask for a fresh unlock: one within
/// <see cref="FreshWindow"/>.</item>
/// </list>
/// </summary>
public sealed class SessionAuthority
{
    public const string HeaderName = "X-PocketPC-Session";

    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan FreshWindow = TimeSpan.FromMinutes(2);

    private const int MaxChallengesPerDevice = 4;
    private const int MaxSessionsPerDevice = 4;

    private readonly DeviceStore _devices;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<Challenge>> _challenges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    public SessionAuthority(DeviceStore devices, ILogger? logger = null, TimeProvider? time = null)
    {
        _devices = devices;
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        devices.Changed += (_, _) => DropForgottenDevices();
    }

    /// <summary>Raised when a phone's passkey was registered or reset (the tray's phone list shows it).</summary>
    public event EventHandler? Changed;

    /// <summary>The text a phone signs: purpose, device and challenge, so a signature can't be used for anything else.</summary>
    public static byte[] SignedData(string purpose, string deviceId, string challenge) =>
        Encoding.UTF8.GetBytes($"pocketpc-session-v1\n{purpose}\n{deviceId}\n{challenge}");

    /// <summary>A one-time challenge for this phone to sign (valid for <see cref="ChallengeLifetime"/>).</summary>
    public string NewChallenge(PairedDevice device)
    {
        var challenge = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (!_challenges.TryGetValue(device.Id, out var list))
            {
                list = [];
                _challenges[device.Id] = list;
            }

            list.RemoveAll(c => c.ExpiresAt <= now);
            if (list.Count >= MaxChallengesPerDevice)
            {
                list.RemoveAt(0);
            }

            list.Add(new Challenge(challenge, now + ChallengeLifetime));
        }

        return challenge;
    }

    /// <summary>
    /// Registers the phone's passkey (once after pairing, or after the PC reset it) and starts a session. The phone signs
    /// a challenge with the new key, which proves it holds it and that its owner just unlocked it.
    /// </summary>
    /// <returns>The session, or an error: <c>passkey_already_registered</c>, <c>invalid_key</c>, <c>invalid_challenge</c>, <c>bad_signature</c>.</returns>
    public (SessionGrant? Grant, string? Error) Register(PairedDevice device, string? publicKey, string? challenge, string? signature)
    {
        var current = _devices.FindById(device.Id);
        if (current is null)
        {
            return (null, "not_paired");
        }

        if (current.PasskeyPublicKey is not null)
        {
            return (null, "passkey_already_registered");
        }

        if (!TryImportKey(publicKey, out var key))
        {
            return (null, "invalid_key");
        }

        using (key)
        {
            var error = Verify(key!, "register", device.Id, challenge, signature);
            if (error is not null)
            {
                return (null, error);
            }
        }

        var now = _time.GetUtcNow();
        var updated = _devices.Update(device.Id, d => d.PasskeyPublicKey is null
            ? d with { PasskeyPublicKey = publicKey, PasskeyRegisteredAt = now }
            : d);
        if (updated?.PasskeyPublicKey != publicKey)
        {
            return (null, "passkey_already_registered");
        }

        _logger.LogInformation("Passkey registered for {Device}", device.LogLabel);
        RaiseChanged();
        return (Start(device.Id, now), null);
    }

    /// <summary>Unlocks: checks the phone's signature over a challenge with its registered passkey and starts a session.</summary>
    /// <returns>The session, or an error: <c>passkey_not_registered</c>, <c>invalid_challenge</c>, <c>bad_signature</c>.</returns>
    public (SessionGrant? Grant, string? Error) Unlock(PairedDevice device, string? challenge, string? signature)
    {
        var current = _devices.FindById(device.Id);
        if (current?.PasskeyPublicKey is not { } stored)
        {
            return (null, "passkey_not_registered");
        }

        if (!TryImportKey(stored, out var key))
        {
            _logger.LogError("The stored passkey of {Device} can't be read; reset it from the tray", device.LogLabel);
            return (null, "passkey_not_registered");
        }

        using (key)
        {
            var error = Verify(key!, "unlock", device.Id, challenge, signature);
            if (error is not null)
            {
                return (null, error);
            }
        }

        return (Start(device.Id, _time.GetUtcNow()), null);
    }

    /// <summary>Checks a request's token and keeps a good one alive (it's idle-timed).</summary>
    public SessionCheck Check(PairedDevice device, string? token)
    {
        if (_devices.FindById(device.Id)?.PasskeyPublicKey is null)
        {
            return SessionCheck.NotRegistered;
        }

        if (string.IsNullOrEmpty(token))
        {
            return SessionCheck.Missing;
        }

        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (!_sessions.TryGetValue(Hash(token), out var session) || session.DeviceId != device.Id)
            {
                return SessionCheck.Expired;
            }

            if (now - session.LastUsed >= IdleTimeout || now >= session.ExpiresAt)
            {
                _sessions.Remove(Hash(token));
                return SessionCheck.Expired;
            }

            session.LastUsed = now;
            return SessionCheck.Ok;
        }
    }

    /// <summary>Whether this token's unlock was recent enough for a riskier action.</summary>
    public bool IsFresh(PairedDevice device, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        lock (_lock)
        {
            return _sessions.TryGetValue(Hash(token), out var session) && session.DeviceId == device.Id
                && _time.GetUtcNow() - session.UnlockedAt < FreshWindow;
        }
    }

    /// <summary>Ends every session of this phone (the app locked, or the PC forgot it).</summary>
    public int Lock(string deviceId)
    {
        lock (_lock)
        {
            var ended = _sessions.Where(s => s.Value.DeviceId == deviceId).Select(s => s.Key).ToList();
            foreach (var key in ended)
            {
                _sessions.Remove(key);
            }

            _challenges.Remove(deviceId);
            return ended.Count;
        }
    }

    /// <summary>
    /// PC only (tray menu): forgets the phone's passkey and ends its sessions. The phone asks its owner to register a
    /// new one the next time the app opens; it stays paired.
    /// </summary>
    public bool ResetPasskey(string deviceId)
    {
        var updated = _devices.Update(deviceId, d => d with { PasskeyPublicKey = null, PasskeyRegisteredAt = null });
        Lock(deviceId);
        if (updated is null)
        {
            return false;
        }

        _logger.LogInformation("Passkey reset for {Device}", updated.LogLabel);
        RaiseChanged();
        return true;
    }

    /// <summary>Open sessions per phone (for the tray and the self-check).</summary>
    public int SessionCount(string deviceId)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            return _sessions.Values.Count(s => s.DeviceId == deviceId && now - s.LastUsed < IdleTimeout && now < s.ExpiresAt);
        }
    }

    private static bool TryImportKey(string? publicKey, out ECDsa? key)
    {
        key = null;
        if (publicKey is not { Length: > 0 and < 1024 })
        {
            return false;
        }

        try
        {
            var candidate = ECDsa.Create();
            candidate.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (candidate.KeySize != 256)
            {
                candidate.Dispose();
                return false;
            }

            key = candidate;
            return true;
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return false;
        }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string? Verify(ECDsa key, string purpose, string deviceId, string? challenge, string? signature)
    {
        if (challenge is not { Length: > 0 and < 100 } || !TakeChallenge(deviceId, challenge))
        {
            return "invalid_challenge";
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(signature ?? "");
        }
        catch (FormatException)
        {
            return "bad_signature";
        }

        var data = SignedData(purpose, deviceId, challenge);
        try
        {
            // Android's SHA256withECDSA gives DER signatures; accept the raw r|s form too.
            var ok = key.VerifyData(data, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
                || (signatureBytes.Length == 64 && key.VerifyData(data, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            return ok ? null : "bad_signature";
        }
        catch (CryptographicException)
        {
            return "bad_signature";
        }
    }

    /// <summary>Each challenge works once, for the phone it was made for, until it expires.</summary>
    private bool TakeChallenge(string deviceId, string challenge)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (!_challenges.TryGetValue(deviceId, out var list))
            {
                return false;
            }

            var index = list.FindIndex(c => CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(c.Value), Encoding.UTF8.GetBytes(challenge)));
            if (index < 0)
            {
                return false;
            }

            var found = list[index];
            list.RemoveAt(index);
            return found.ExpiresAt > now;
        }
    }

    private SessionGrant Start(string deviceId, DateTimeOffset now)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var session = new Session(deviceId, now, now + MaxLifetime) { LastUsed = now };
        lock (_lock)
        {
            // Old sessions of the phone end once it has a few (a phone only needs one at a time).
            var mine = _sessions.Where(s => s.Value.DeviceId == deviceId).OrderBy(s => s.Value.UnlockedAt).ToList();
            foreach (var old in mine.Take(Math.Max(0, mine.Count - MaxSessionsPerDevice + 1)))
            {
                _sessions.Remove(old.Key);
            }

            _sessions[Hash(token)] = session;
        }

        return new SessionGrant(token, session.ExpiresAt, IdleTimeout);
    }

    private void DropForgottenDevices()
    {
        var known = _devices.All.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var key in _sessions.Where(s => !known.Contains(s.Value.DeviceId)).Select(s => s.Key).ToList())
            {
                _sessions.Remove(key);
            }

            foreach (var id in _challenges.Keys.Where(id => !known.Contains(id)).ToList())
            {
                _challenges.Remove(id);
            }
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Passkey change handler failed");
        }
    }

    private sealed record Challenge(string Value, DateTimeOffset ExpiresAt);

    private sealed class Session(string deviceId, DateTimeOffset unlockedAt, DateTimeOffset expiresAt)
    {
        public string DeviceId { get; } = deviceId;

        public DateTimeOffset UnlockedAt { get; } = unlockedAt;

        public DateTimeOffset ExpiresAt { get; } = expiresAt;

        public DateTimeOffset LastUsed { get; set; }
    }
}
