using System.Globalization;

namespace PocketPC.Core.Remote;

/// <summary>
/// Requests turned away before they reached a command (an unpaired device, no session, no fresh passkey unlock,
/// Remote control off for the phone, too many connections), in <c>refused.log</c> next to <c>commands.log</c>
/// (tray: <b>Refused requests log…</b>).
/// <para>
/// Kept apart from the command log so refused requests can never push real commands out of it, and limited: per
/// address, device and reason, the first refusal in a 10-second window is written and the rest are only counted
/// ("+N more" on a line of its own once the window is over). Over all addresses at most
/// <see cref="MaxLinesPerWindow"/> lines are written per window; anything over that is counted and written as one line.
/// Rotates like the command log (1 MB, 5 files).
/// </para>
/// </summary>
public sealed class RefusedRequestLog
{
    public const string FileName = "refused.log";

    /// <summary>Lines written per window over all addresses; the rest are only counted.</summary>
    public const int MaxLinesPerWindow = 20;

    /// <summary>Addresses remembered at once (older quiet ones are forgotten first).</summary>
    public const int MaxTracked = 4096;

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);

    private readonly CommandLog _file;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _windowStart;
    private int _linesInWindow;
    private long _overCap;
    private long _lastSweep;

    public RefusedRequestLog(string path, TimeProvider? time = null, long maxFileBytes = CommandLog.DefaultMaxFileBytes)
    {
        _file = new CommandLog(path, maxFileBytes);
        _time = time ?? TimeProvider.System;
        _windowStart = _time.GetTimestamp();
        _lastSweep = _windowStart;
    }

    public string FilePath => _file.FilePath;

    /// <summary>Raised after each line is written (the test host mirrors it to its console).</summary>
    public event EventHandler<string>? LineWritten
    {
        add => _file.LineWritten += value;
        remove => _file.LineWritten -= value;
    }

    /// <summary>All files, newest first.</summary>
    public IReadOnlyList<string> ExistingFiles() => _file.ExistingFiles();

    /// <summary>A refused request: written, or counted when this address and reason already got a line in this window.</summary>
    public void Write(string device, string? address, string what, string reason)
    {
        var lines = new List<CommandLogEntry>(2);
        lock (_lock)
        {
            var now = _time.GetTimestamp();
            Sweep(now, lines);

            var key = string.Join('\n', address ?? "-", device, reason);
            if (_entries.TryGetValue(key, out var entry) && _time.GetElapsedTime(entry.WindowStart, now) < Window)
            {
                entry.Suppressed++;
                entry.LastSeen = now;
            }
            else
            {
                if (entry is not null && entry.Suppressed > 0)
                {
                    lines.Add(Summary(entry));
                }

                entry ??= new Entry(device, address, reason);
                entry.WindowStart = now;
                entry.LastSeen = now;
                entry.Suppressed = 0;
                _entries[key] = entry;
                Forget(now);
                lines.Add(new CommandLogEntry(_time.GetLocalNow(), device, address, what, null, "refused: " + reason));
            }

            lines = Cap(now, lines);
        }

        foreach (var line in lines)
        {
            _file.Write(line);
        }
    }

    /// <summary>Writes every count still waiting (at shutdown, and in tests).</summary>
    public void Flush()
    {
        var lines = new List<CommandLogEntry>();
        lock (_lock)
        {
            foreach (var entry in _entries.Values.Where(e => e.Suppressed > 0))
            {
                lines.Add(Summary(entry));
                entry.Suppressed = 0;
            }

            if (_overCap > 0)
            {
                lines.Add(OverCapLine());
                _overCap = 0;
            }
        }

        foreach (var line in lines)
        {
            _file.Write(line);
        }
    }

    /// <summary>At most once a second: the counts of windows that are over become lines of their own.</summary>
    private void Sweep(long now, List<CommandLogEntry> lines)
    {
        if (_time.GetElapsedTime(_lastSweep, now) < SweepInterval)
        {
            return;
        }

        _lastSweep = now;
        foreach (var entry in _entries.Values)
        {
            if (entry.Suppressed > 0 && _time.GetElapsedTime(entry.WindowStart, now) >= Window)
            {
                lines.Add(Summary(entry));
                entry.Suppressed = 0;
            }
        }
    }

    /// <summary>Keeps the lines of this window within <see cref="MaxLinesPerWindow"/>; the rest are counted.</summary>
    private List<CommandLogEntry> Cap(long now, List<CommandLogEntry> lines)
    {
        var result = new List<CommandLogEntry>(lines.Count + 1);
        if (_time.GetElapsedTime(_windowStart, now) >= Window)
        {
            _windowStart = now;
            _linesInWindow = 0;
            if (_overCap > 0)
            {
                result.Add(OverCapLine());
                _linesInWindow++;
                _overCap = 0;
            }
        }

        foreach (var line in lines)
        {
            if (_linesInWindow < MaxLinesPerWindow)
            {
                result.Add(line);
                _linesInWindow++;
            }
            else
            {
                _overCap += line.Action.StartsWith('+') ? CountIn(line) : 1;
            }
        }

        return result;
    }

    /// <summary>Forgets quiet addresses (their counts become a line first) when too many are remembered.</summary>
    private void Forget(long now)
    {
        if (_entries.Count <= MaxTracked)
        {
            return;
        }

        foreach (var (key, entry) in _entries.OrderBy(e => e.Value.LastSeen).Take(_entries.Count - (MaxTracked * 3 / 4)).ToList())
        {
            _overCap += entry.Suppressed;
            _entries.Remove(key);
        }
    }

    private CommandLogEntry Summary(Entry entry) => new(
        _time.GetLocalNow(), entry.Device, entry.Address,
        "+" + entry.Suppressed.ToString(CultureInfo.InvariantCulture) + " more refused within 10 s of the line before (not written one by one)",
        null, "refused: " + entry.Reason);

    private CommandLogEntry OverCapLine() => new(
        _time.GetLocalNow(), "(several)", null,
        "+" + _overCap.ToString(CultureInfo.InvariantCulture) + $" more refused requests not written (over {MaxLinesPerWindow} lines in 10 s)",
        null, "refused");

    private static long CountIn(CommandLogEntry summary)
    {
        var digits = summary.Action.AsSpan(1);
        var end = digits.IndexOf(' ');
        return long.TryParse(end < 0 ? digits : digits[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 1;
    }

    private sealed class Entry(string device, string? address, string reason)
    {
        public string Device { get; } = device;

        public string? Address { get; } = address;

        public string Reason { get; } = reason;

        public long WindowStart { get; set; }

        public long LastSeen { get; set; }

        public long Suppressed { get; set; }
    }
}
