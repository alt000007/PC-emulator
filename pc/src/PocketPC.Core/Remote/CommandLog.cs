using System.Text;

namespace PocketPC.Core.Remote;

/// <summary>One line of the command log.</summary>
/// <param name="Device">Who sent it: a phone's <c>LogLabel</c>, or "unpaired phone".</param>
/// <param name="Action">The command (e.g. <c>sound.setVolume</c>) or what was attempted.</param>
/// <param name="Arguments">Compact JSON of the command's arguments, if any. Never contains secrets: phones have none to send.</param>
/// <param name="Result"><c>ok</c>, or the error code it was answered with.</param>
public sealed record CommandLogEntry(
    DateTimeOffset Time,
    string Device,
    string? Address,
    string Action,
    string? Arguments,
    string Result,
    TimeSpan? Duration = null);

/// <summary>
/// The audit trail of everything phones asked the Remote tab to do, in
/// <c>%LOCALAPPDATA%\PocketPC\commands.log</c> (open it from the tray: <b>Command log…</b>).
/// One line per command: time, phone, address, action, arguments, result.
/// The file rotates at 1 MB and the last 5 files are kept (<c>commands.log</c>, <c>commands.1.log</c> … <c>commands.4.log</c>).
/// </summary>
public sealed class CommandLog
{
    public const long DefaultMaxFileBytes = 1024 * 1024;
    public const int FilesKept = 5;
    public const int MaxArgumentsLength = 300;

    private readonly object _lock = new();
    private readonly long _maxFileBytes;

    public CommandLog(string path, long maxFileBytes = DefaultMaxFileBytes)
    {
        FilePath = path;
        _maxFileBytes = maxFileBytes;
    }

    /// <summary>The current file (older ones sit next to it as <c>commands.1.log</c> …).</summary>
    public string FilePath { get; }

    /// <summary>Raised after each line is written (on the writing thread). The test host mirrors it to its console.</summary>
    public event EventHandler<string>? LineWritten;

    public static string Format(CommandLogEntry entry)
    {
        var line = new StringBuilder(160)
            .Append(entry.Time.ToString("yyyy-MM-dd HH:mm:ss zzz"))
            .Append(" | ").Append(Clean(entry.Device, 100))
            .Append(" | ").Append(Clean(entry.Address ?? "-", 64))
            .Append(" | ").Append(Clean(entry.Action, 100));
        if (!string.IsNullOrEmpty(entry.Arguments) && entry.Arguments != "{}")
        {
            line.Append(' ').Append(Clean(entry.Arguments, MaxArgumentsLength));
        }

        line.Append(" | ").Append(Clean(entry.Result, 100));
        if (entry.Duration is { } duration)
        {
            line.Append(" | ").Append((long)Math.Round(duration.TotalMilliseconds)).Append(" ms");
        }

        return line.ToString();
    }

    public void Write(CommandLogEntry entry)
    {
        var line = Format(entry);
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length + line.Length + 2 > _maxFileBytes)
                {
                    Rotate();
                }

                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException)
            {
                // The log must never break a command (e.g. the file is open in an editor that locks it).
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        LineWritten?.Invoke(this, line);
    }

    /// <summary>All files, newest first (for tests and "open log").</summary>
    public IReadOnlyList<string> ExistingFiles()
    {
        var files = new List<string>();
        for (var i = 0; i < FilesKept; i++)
        {
            var path = RotatedPath(i);
            if (File.Exists(path))
            {
                files.Add(path);
            }
        }

        return files;
    }

    /// <summary>Path of the n-th file: 0 is the current one, 1 the one before it, …</summary>
    public string RotatedPath(int index)
    {
        if (index == 0)
        {
            return FilePath;
        }

        var directory = Path.GetDirectoryName(FilePath) ?? "";
        var name = Path.GetFileNameWithoutExtension(FilePath);
        var extension = Path.GetExtension(FilePath);
        return Path.Combine(directory, $"{name}.{index}{extension}");
    }

    private void Rotate()
    {
        var oldest = RotatedPath(FilesKept - 1);
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (var i = FilesKept - 2; i >= 0; i--)
        {
            var from = RotatedPath(i);
            if (File.Exists(from))
            {
                File.Move(from, RotatedPath(i + 1), overwrite: true);
            }
        }
    }

    /// <summary>One line per entry: no control characters, no newlines, bounded length.</summary>
    private static string Clean(string value, int maxLength)
    {
        var builder = new StringBuilder(Math.Min(value.Length, maxLength + 1));
        foreach (var c in value)
        {
            if (builder.Length >= maxLength)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        return builder.ToString();
    }
}
