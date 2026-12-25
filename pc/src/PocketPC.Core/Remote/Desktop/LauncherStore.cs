using System.Security.Cryptography;
using System.Text.Json;

namespace PocketPC.Core.Remote.Desktop;

/// <summary>Something pinned to the phone's quick launcher.</summary>
/// <param name="Kind"><c>app</c> (target: its Windows id), <c>website</c> (an http or https address) or <c>file</c> (a full path; folders too).</param>
public sealed record LauncherItem(string Id, string Kind, string Name, string Target);

/// <summary>
/// The quick launcher's pinned items, kept on the PC (<c>launcher.json</c>): every phone sees the same ones, and a phone
/// can only open what's pinned here.
/// </summary>
public sealed class LauncherStore
{
    public const int MaxItems = 60;
    public const int MaxName = 60;
    public const int MaxTarget = 1000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();
    private List<LauncherItem> _items;

    public LauncherStore(string path)
    {
        _path = path;
        _items = Load(path);
    }

    public IReadOnlyList<LauncherItem> Items
    {
        get
        {
            lock (_lock)
            {
                return _items.ToList();
            }
        }
    }

    public LauncherItem? Find(string id) => Items.FirstOrDefault(i => i.Id == id);

    /// <summary>Pins it; something already pinned is returned as it is. Null when the launcher is full.</summary>
    public LauncherItem? Add(string kind, string name, string target)
    {
        lock (_lock)
        {
            if (_items.FirstOrDefault(i => i.Kind == kind && i.Target.Equals(target, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                return existing;
            }

            if (_items.Count >= MaxItems)
            {
                return null;
            }

            var item = new LauncherItem(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)), kind, Clean(name, target), target);
            _items = [.. _items, item];
            Save();
            return item;
        }
    }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            var left = _items.Where(i => i.Id != id).ToList();
            if (left.Count == _items.Count)
            {
                return false;
            }

            _items = left;
            Save();
            return true;
        }
    }

    private static string Clean(string name, string fallback)
    {
        var clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        clean = clean.Length == 0 ? fallback : clean;
        return clean.Length > MaxName ? clean[..MaxName] : clean;
    }

    private static List<LauncherItem> Load(string path)
    {
        try
        {
            var items = File.Exists(path) ? JsonSerializer.Deserialize<List<LauncherItem>>(File.ReadAllText(path), Json) : null;

            // Checked again: the file can be edited, or come from a restored backup.
            return items?.Where(i => i is { Id: not null, Name: not null, Target: not null }
                && LauncherTargets.IsAllowed(i.Kind, i.Target)).Take(MaxItems).ToList() ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_items, Json));
    }
}

/// <summary>What may be pinned: normal websites, installed apps, and files on this PC's own drives.</summary>
public static class LauncherTargets
{
    public static bool IsAllowed(string? kind, string? target) => target is { Length: > 0 and <= LauncherStore.MaxTarget }
        && !target.Any(char.IsControl) && !target.Contains('"')
        && kind switch
        {
            "website" => Website(target) is not null,
            "app" => true,
            "file" => IsLocalPath(target),
            _ => false,
        };

    /// <summary>"youtube.com" → "https://youtube.com/". Null for anything but http and https (no file:, no app links).</summary>
    public static string? Website(string typed)
    {
        var text = typed.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? uri.AbsoluteUri
            : null;
    }

    /// <summary>A full path on a drive letter: no network shares (<c>\\server</c>) and no device paths.</summary>
    public static bool IsLocalPath(string path) =>
        path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' && !path.Contains("..", StringComparison.Ordinal);
}
