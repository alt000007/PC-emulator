using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketPC.Core.Sunshine;

/// <summary>
/// Ends every running stream. Sunshine ends a client's sessions when that client is disabled, and on ending a
/// session it lets go of everything the phone held: mouse buttons, keys and its virtual gamepads. So each enabled
/// client is disabled for a moment and enabled again; phones can stream again straight away. Sunshine versions that
/// can't disable a client get the running app closed instead.
/// </summary>
public static class SunshineStreams
{
    /// <summary>How long clients stay disabled, so Sunshine has ended their sessions before they're enabled again.</summary>
    public static TimeSpan DisabledFor { get; set; } = TimeSpan.FromMilliseconds(500);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <param name="recoveryFile">
    /// Where the clients being disabled are noted first. If PocketPC stops in that half second, the next start enables
    /// them again (<see cref="RecoverAsync"/>), so no phone is left unable to stream.
    /// </param>
    public static async Task<string> EndAllAsync(ISunshineApi sunshine, string? recoveryFile, ILogger? logger = null, CancellationToken ct = default)
    {
        logger ??= NullLogger.Instance;
        var enabled = (await sunshine.ListClientsAsync(ct)).Where(c => c.Enabled).ToList();
        if (enabled.Count == 0)
        {
            await sunshine.CloseRunningAppAsync(ct);
            return "no paired streaming client; running app closed";
        }

        if (recoveryFile is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(recoveryFile)!);
            AtomicFile.WriteAllText(recoveryFile, JsonSerializer.Serialize(enabled.Select(c => c.Uuid).ToList(), Options));
        }

        var disabled = new List<SunshineClient>();
        var supported = true;
        try
        {
            foreach (var client in enabled)
            {
                var result = await sunshine.SetClientEnabledAsync(client.Uuid, false, ct);
                if (result is null)
                {
                    supported = false;
                    break;
                }

                if (result == true)
                {
                    disabled.Add(client);
                }
            }

            if (disabled.Count > 0)
            {
                await Task.Delay(DisabledFor, CancellationToken.None);
            }
        }
        finally
        {
            var all = true;
            foreach (var client in disabled)
            {
                try
                {
                    all &= await sunshine.SetClientEnabledAsync(client.Uuid, true, CancellationToken.None) != false;
                }
                catch (Exception e) when (e is SunshineApiException or HttpRequestException or TaskCanceledException)
                {
                    all = false;
                    logger.LogWarning(e, "Couldn't enable {Client} in Sunshine again; the next start tries again", client.Name);
                }
            }

            if (all && recoveryFile is not null)
            {
                File.Delete(recoveryFile);
            }
        }

        if (!supported)
        {
            await sunshine.CloseRunningAppAsync(ct);
            return "this Sunshine can't end one client's stream; running app closed";
        }

        return disabled.Count == 1 ? "1 stream ended" : $"{disabled.Count} streams ended";
    }

    /// <summary>Enables again the clients an interrupted <see cref="EndAllAsync"/> left disabled. Returns how many.</summary>
    public static async Task<int> RecoverAsync(ISunshineApi sunshine, string recoveryFile, ILogger? logger = null, CancellationToken ct = default)
    {
        if (!File.Exists(recoveryFile))
        {
            return 0;
        }

        List<string>? uuids;
        try
        {
            uuids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(recoveryFile), Options);
        }
        catch (JsonException)
        {
            uuids = null;
        }

        var count = 0;
        var all = true;
        foreach (var uuid in uuids ?? [])
        {
            try
            {
                if (await sunshine.SetClientEnabledAsync(uuid, true, ct) == true)
                {
                    count++;
                }
            }
            catch (Exception e) when (e is SunshineApiException or HttpRequestException or TaskCanceledException)
            {
                all = false;
                (logger ?? NullLogger.Instance).LogWarning(e, "Couldn't enable a Sunshine client again; trying at the next start");
            }
        }

        if (all)
        {
            File.Delete(recoveryFile);
        }

        return count;
    }
}
