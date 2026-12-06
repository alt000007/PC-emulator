using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PocketPC.Core.Remote.Safety;

public enum ResetScope
{
    /// <summary>Only the phone input and on-screen controller settings (safety.json).</summary>
    Input,

    /// <summary>Every setting: input, privacy mode, sound, power, presets, status. Pairing is kept unless asked.</summary>
    Everything,
}

/// <summary>One saved version of the settings files.</summary>
public sealed record SettingsBackup(string Id, DateTimeOffset CreatedAt, string Reason, IReadOnlyList<string> Files);

/// <summary>
/// Keeps the last few versions of the settings files in <c>backups\&lt;id&gt;\</c> next to them: one is taken when
/// PocketPC starts (if anything changed since the last one) and before every reset or restore. Restoring one brings
/// the settings back but never a running state: privacy mode, the muted room and keep-awake stay off, and this PC's
/// pairing identity is kept.
/// </summary>
public sealed partial class SettingsBackups
{
    public const int DefaultKeep = 5;
    private const string InfoFile = "backup.json";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly CompanionPaths _paths;
    private readonly int _keep;
    private readonly TimeProvider _time;
    private readonly object _lock = new();

    public SettingsBackups(CompanionPaths paths, int keep = DefaultKeep, TimeProvider? time = null)
    {
        _paths = paths;
        _keep = Math.Max(1, keep);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Where the backups are.</summary>
    public string Folder => _paths.Backups;

    /// <summary>Ids look like <c>20261205-093000-123</c>; anything else (a path from a phone, say) is refused.</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>
    /// Saves the current settings files. Returns null when there are none yet, or when they're identical to the newest
    /// backup (so restarting PocketPC doesn't push the useful backups out).
    /// </summary>
    public SettingsBackup? Create(string reason)
    {
        lock (_lock)
        {
            var present = _paths.SettingsFiles.Where(File.Exists).ToList();
            if (present.Count == 0)
            {
                return null;
            }

            if (List().FirstOrDefault() is { } newest && SameAs(newest, present))
            {
                return null;
            }

            var now = _time.GetUtcNow();
            var id = now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var folder = Path.Combine(_paths.Backups, id);
            while (Directory.Exists(folder))
            {
                now = now.AddMilliseconds(1);
                id = now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                folder = Path.Combine(_paths.Backups, id);
            }

            Directory.CreateDirectory(folder);
            foreach (var file in present)
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }

            var names = present.Select(Path.GetFileName).ToList();
            File.WriteAllText(Path.Combine(folder, InfoFile), JsonSerializer.Serialize(new Info { Reason = reason, CreatedAt = now }, Options));
            Prune();
            return new SettingsBackup(id, now, reason, names!);
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<SettingsBackup> List()
    {
        if (!Directory.Exists(_paths.Backups))
        {
            return [];
        }

        var backups = new List<SettingsBackup>();
        foreach (var folder in Directory.GetDirectories(_paths.Backups))
        {
            var id = Path.GetFileName(folder);
            if (!IsValidId(id))
            {
                continue;
            }

            var info = ReadInfo(folder);
            var created = info?.CreatedAt ?? (DateTimeOffset.TryParseExact(id, "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : DateTimeOffset.MinValue);
            var files = Directory.GetFiles(folder).Select(Path.GetFileName).Where(n => n != InfoFile).Order(StringComparer.Ordinal).ToList();
            backups.Add(new SettingsBackup(id, created, info?.Reason ?? "", files!));
        }

        return backups.OrderByDescending(b => b.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Puts a backup's settings back (the current ones are backed up first). Settings files the backup didn't have go
    /// back to their defaults. Run before the settings are loaded (PocketPC restarts for it). False if there's no such backup.
    /// </summary>
    public bool Restore(string id)
    {
        if (!IsValidId(id))
        {
            return false;
        }

        lock (_lock)
        {
            var folder = Path.Combine(_paths.Backups, id);
            if (!Directory.Exists(folder))
            {
                return false;
            }

            // Read first: backing up the current files may push this (oldest) backup out.
            var saved = _paths.SettingsFiles.ToDictionary(
                target => target,
                target => File.Exists(Path.Combine(folder, Path.GetFileName(target)))
                    ? File.ReadAllText(Path.Combine(folder, Path.GetFileName(target)))
                    : null);

            Create("before restoring " + id);
            foreach (var (target, text) in saved)
            {
                if (text is null)
                {
                    if (target != _paths.Settings)
                    {
                        File.Delete(target);
                    }

                    continue;
                }

                AtomicFile.WriteAllText(target, WithoutRunningState(Path.GetFileName(target), text, target));
            }

            return true;
        }
    }

    /// <summary>
    /// A restored file never brings back a running state (privacy mode on, the room held muted, keep-awake on, an old
    /// notice), and settings.json keeps this PC's id and port, which phones are paired with.
    /// </summary>
    private static string WithoutRunningState(string name, string text, string target)
    {
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return text; // the loader keeps a copy of a broken file and uses defaults
        }

        if (json is null)
        {
            return text;
        }

        switch (name)
        {
            case "privacy.json":
                json.Remove("active");
                break;
            case "sound.json":
                json.Remove("hold");
                break;
            case "power.json":
                json.Remove("keepAwake");
                json.Remove("keepAwakeUntil");
                break;
            case "safety.json":
                json.Remove("notice");
                json.Remove("noticeId");
                break;
            case "settings.json" when File.Exists(target):
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(target)) is JsonObject current)
                    {
                        json["PcId"] = current["PcId"]?.DeepClone();
                        json["Port"] = current["Port"]?.DeepClone();
                    }
                }
                catch (JsonException)
                {
                    // Keep the backup's values.
                }

                break;
        }

        return json.ToJsonString(Options);
    }

    private static Info? ReadInfo(string folder)
    {
        try
        {
            var path = Path.Combine(folder, InfoFile);
            return File.Exists(path) ? JsonSerializer.Deserialize<Info>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }

    private bool SameAs(SettingsBackup backup, List<string> present)
    {
        var names = present.Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        if (!names.SequenceEqual(backup.Files, StringComparer.Ordinal))
        {
            return false;
        }

        var folder = Path.Combine(_paths.Backups, backup.Id);
        return present.All(file =>
            CryptographicOperations.FixedTimeEquals(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(folder, Path.GetFileName(file)))));
    }

    private void Prune()
    {
        foreach (var old in List().Skip(_keep))
        {
            try
            {
                Directory.Delete(Path.Combine(_paths.Backups, old.Id), recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Tried again next time.
            }
        }
    }

    [GeneratedRegex("^[0-9]{8}-[0-9]{6}-[0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private sealed class Info
    {
        public string Reason { get; set; } = "";

        public DateTimeOffset CreatedAt { get; set; }
    }
}

/// <summary>Puts settings files back to their defaults. Run before the settings are loaded (PocketPC restarts for it).</summary>
public static class SettingsReset
{
    /// <summary>Deletes the settings files of <paramref name="scope"/>; returns the file names reset.</summary>
    /// <param name="forgetPairing">
    /// Also forget every paired phone and this PC's identity (new id and TLS key: phones must pair again). Off by default.
    /// </param>
    public static IReadOnlyList<string> Apply(CompanionPaths paths, ResetScope scope, bool forgetPairing)
    {
        var reset = new List<string>();
        void Delete(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                reset.Add(Path.GetFileName(path));
            }
        }

        Delete(paths.Safety);
        if (scope == ResetScope.Everything)
        {
            foreach (var file in paths.SettingsFiles.Where(f => f != paths.Settings && f != paths.Safety))
            {
                Delete(file);
            }

            // settings.json: keep the PC's id and port (what phones are paired with) and "Start with Windows", which
            // mirrors Windows' own startup entry.
            var old = File.Exists(paths.Settings) ? CompanionSettings.LoadOrCreate(paths.Settings) : new CompanionSettings();
            var fresh = new CompanionSettings { PcId = old.PcId, Port = old.Port, StartWithWindows = old.StartWithWindows };
            if (forgetPairing)
            {
                fresh.PcId = new CompanionSettings().PcId;
            }

            fresh.Save(paths.Settings);
            reset.Add(Path.GetFileName(paths.Settings));
        }

        if (forgetPairing)
        {
            Delete(paths.Devices);
            Delete(paths.ServerCertificate);
        }

        return reset;
    }
}

/// <summary>
/// A reset or restore asked for while PocketPC runs. Its settings live in memory, so the change is written down, PocketPC
/// restarts, and the new start applies it before loading anything (<see cref="ApplyAtStartup"/>).
/// </summary>
public sealed record PendingSettingsChange
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>"reset" or "restore".</summary>
    public string Kind { get; init; } = "";

    public ResetScope Scope { get; init; }

    public bool ForgetPairing { get; init; }

    public string? BackupId { get; init; }

    /// <summary>Who asked: a phone's name or "tray".</summary>
    public string By { get; init; } = "";

    public static PendingSettingsChange Reset(ResetScope scope, bool forgetPairing, string by) =>
        new() { Kind = "reset", Scope = scope, ForgetPairing = forgetPairing, By = by };

    public static PendingSettingsChange Restore(string backupId, string by) => new() { Kind = "restore", BackupId = backupId, By = by };

    public void Save(CompanionPaths paths)
    {
        Directory.CreateDirectory(paths.Root);
        AtomicFile.WriteAllText(paths.PendingChange, JsonSerializer.Serialize(this, Options));
    }

    /// <summary>
    /// Applies a change written down before a restart, if any, and says what was done (for the tray and the phone).
    /// The note is removed first, so a change that fails can't make every start fail.
    /// </summary>
    public static string? ApplyAtStartup(CompanionPaths paths, SettingsBackups backups)
    {
        if (!File.Exists(paths.PendingChange))
        {
            return null;
        }

        PendingSettingsChange? change;
        try
        {
            change = JsonSerializer.Deserialize<PendingSettingsChange>(File.ReadAllText(paths.PendingChange), Options);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            change = null;
        }

        File.Delete(paths.PendingChange);
        if (change is null)
        {
            return null;
        }

        try
        {
            switch (change.Kind)
            {
                case "reset":
                    backups.Create("before reset");
                    SettingsReset.Apply(paths, change.Scope, change.ForgetPairing);
                    return change.Scope == ResetScope.Input
                        ? $"Input and controller settings were reset (asked by {change.By})."
                        : change.ForgetPairing
                            ? $"All settings were reset and every phone was forgotten (asked by {change.By}). Pair your phone again."
                            : $"All settings were reset; pairing was kept (asked by {change.By}).";
                case "restore" when change.BackupId is { } id:
                    var when = Describe(backups, id);
                    return backups.Restore(id)
                        ? $"Settings restored from the backup of {when} (asked by {change.By})."
                        : "The settings backup to restore wasn't found; nothing was changed.";
                default:
                    return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "Changing the settings failed: " + e.Message;
        }
    }

    private static string Describe(SettingsBackups backups, string id) =>
        backups.List().FirstOrDefault(b => b.Id == id) is { } b
            ? b.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            : id;
}
