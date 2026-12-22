using PocketPC.Core.Security;

namespace PocketPC.Core.Sunshine;

/// <summary>
/// Which certificate Sunshine's admin page (on 127.0.0.1) must present. PocketPC sends the Sunshine admin password
/// there, so another program on this PC listening on that port must not get it.
/// <list type="bullet">
/// <item>Sunshine's certificate file is readable: that one, and it's remembered.</item>
/// <item>It isn't (Sunshine's folder can be closed to normal users): the one remembered from before, or else the first
/// one seen, which is then remembered (in <c>sunshine-certificate.txt</c>). Never "any certificate", as before.</item>
/// </list>
/// A different certificate later is refused (<see cref="Mismatch"/>) until the person at the PC trusts it
/// (<see cref="Forget"/>, the PC window's "Trust the new certificate…"), e.g. after reinstalling Sunshine.
/// </summary>
public sealed class SunshineCertificatePin
{
    private readonly object _lock = new();
    private readonly string? _memoryPath;
    private string? _expected;

    private SunshineCertificatePin(string? expected, string? memoryPath, bool fromFile)
    {
        _expected = expected;
        _memoryPath = memoryPath;
        FromFile = fromFile;
    }

    /// <summary>Sunshine's certificate file was read: pin it, and remember it for when it can't be read.</summary>
    public static SunshineCertificatePin Known(string fingerprint, string? memoryPath)
    {
        var pin = new SunshineCertificatePin(fingerprint.ToLowerInvariant(), memoryPath, fromFile: true);
        if (memoryPath is not null && !string.Equals(Read(memoryPath), pin._expected, StringComparison.Ordinal))
        {
            Write(memoryPath, pin._expected!);
        }

        return pin;
    }

    /// <summary>The certificate file couldn't be read: the remembered certificate, or the first one seen.</summary>
    public static SunshineCertificatePin Remembered(string? memoryPath) =>
        new(memoryPath is null ? null : Read(memoryPath), memoryPath, fromFile: false);

    /// <summary>The fingerprint expected now; null until the first certificate is seen.</summary>
    public string? Expected
    {
        get
        {
            lock (_lock)
            {
                return _expected;
            }
        }
    }

    /// <summary>Whether it came from Sunshine's certificate file (else remembered or learned).</summary>
    public bool FromFile { get; }

    /// <summary>A certificate other than the expected one was presented (and refused).</summary>
    public bool Mismatch { get; private set; }

    /// <summary>Checks a presented certificate; the first one is learned when nothing is known yet.</summary>
    public bool Accept(string fingerprint)
    {
        lock (_lock)
        {
            if (_expected is null)
            {
                _expected = fingerprint.ToLowerInvariant();
                if (_memoryPath is not null)
                {
                    Write(_memoryPath, _expected);
                }

                return true;
            }

            var ok = Fingerprint.Matches(fingerprint, _expected);
            Mismatch = !ok;
            return ok;
        }
    }

    /// <summary>
    /// The person at the PC trusts whatever certificate Sunshine presents next (after reinstalling it). Only from the
    /// PC window, never from a phone.
    /// </summary>
    public void Forget()
    {
        lock (_lock)
        {
            if (FromFile)
            {
                return; // the file is the truth
            }

            _expected = null;
            Mismatch = false;
            if (_memoryPath is not null && File.Exists(_memoryPath))
            {
                File.Delete(_memoryPath);
            }
        }
    }

    private static string? Read(string path)
    {
        try
        {
            var text = File.Exists(path) ? File.ReadAllText(path).Trim().ToLowerInvariant() : null;
            return text is { Length: 64 } && text.All(Uri.IsHexDigit) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Write(string path, string fingerprint)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            AtomicFile.WriteAllText(path, fingerprint + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still pinned for this run; remembered next time it can be written.
        }
    }
}
