using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Net;
using PocketPC.Core.Pairing;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Safety;
using PocketPC.Core.Security;
using PocketPC.Core.Server;
using PocketPC.Core.Sunshine;
using PocketPC.TestHost;

namespace PocketPC.Core.Tests;

/// <summary>
/// The fixes from the security audit (22 Dec 2026): Sunshine's minimum version, a fresh unlock and "never weaker" for
/// restores, refused requests in their own limited log, and connection limits per address.
/// </summary>
public sealed class SecurityFixesTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    // ---- 2. Sunshine's minimum version ----

    [Theory]
    [InlineData("2026.906.222525", SunshineVersionState.Ok)]
    [InlineData("v2026.906.222525", SunshineVersionState.Ok)]
    [InlineData("2026.906.222526", SunshineVersionState.Ok)]
    [InlineData("2026.1201.90000", SunshineVersionState.Ok)]
    [InlineData("2027.101.1", SunshineVersionState.Ok)]
    [InlineData("Sunshine 2026.1015.183000-abc123", SunshineVersionState.Ok)]
    [InlineData("2026.906.222524", SunshineVersionState.TooOld)]
    [InlineData("2026.516.143833", SunshineVersionState.TooOld)] // fixes the first hole only
    [InlineData("2025.924.154138", SunshineVersionState.TooOld)]
    [InlineData("0.23.1", SunshineVersionState.TooOld)]
    [InlineData("v0.21.0", SunshineVersionState.TooOld)]
    [InlineData(null, SunshineVersionState.Unknown)]
    [InlineData("", SunshineVersionState.Unknown)]
    [InlineData("nightly", SunshineVersionState.Unknown)]
    public void Sunshine_older_than_2026_906_222525_is_too_old(string? version, SunshineVersionState expected)
    {
        var check = SunshineVersionPolicy.Check(version);
        Assert.Equal(expected, check.State);
        Assert.Equal(expected == SunshineVersionState.TooOld, check.TooOld);
        if (expected == SunshineVersionState.TooOld)
        {
            Assert.Contains("2026.906.222525", check.Message);
            Assert.Contains("install-pc.ps1", check.Message);
        }
    }

    [Fact]
    public void The_running_Sunshine_wins_over_the_installed_files_and_unreadable_ones_are_skipped()
    {
        Assert.Equal("2026.906.222525", SunshineVersionPolicy.CheckFirst(null, "2026.906.222525").Version);
        Assert.Equal("0.23.1", SunshineVersionPolicy.CheckFirst("0.23.1", "2026.906.222525").Version);
        Assert.Equal(SunshineVersionState.Unknown, SunshineVersionPolicy.CheckFirst(null, "", "unknown").State);
    }

    [Fact]
    public async Task The_simulated_Sunshine_reports_its_version_only_with_access()
    {
        var sunshine = new SimulatedSunshine { Version = "0.23.1" };
        Assert.Equal("0.23.1", await sunshine.GetVersionAsync());
        sunshine.Access = SunshineAccess.Unauthorized;
        Assert.Null(await sunshine.GetVersionAsync());
    }

    // ---- 5. Restore and forget-pairing ask for a fresh unlock; a phone's restore never weakens protections ----

    [Fact]
    public void Restoring_a_backup_and_forgetting_paired_phones_are_risky_but_resets_and_stopping_are_not()
    {
        static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

        Assert.Equal("restoring a settings backup", RiskyActions.Describe("settings.restore", Args(new { id = "20261201-120000-000" })));
        Assert.Equal("forgetting every paired phone", RiskyActions.Describe("settings.reset", Args(new { scope = "all", forgetPairing = true })));

        // Normal resets and the ways out never ask: they only make things safer.
        Assert.Null(RiskyActions.Describe("settings.reset", Args(new { scope = "all" })));
        Assert.Null(RiskyActions.Describe("settings.reset", Args(new { scope = "input", forgetPairing = false })));
        Assert.Null(RiskyActions.Describe("settings.backups", Args(new { })));
        Assert.Null(RiskyActions.Describe("input.set", Args(new { phoneInput = false })));
        Assert.Null(RiskyActions.Describe("privacy.set", Args(new { on = false })));
        Assert.Null(RiskyActions.Describe("power.lockNow", null));
    }

    private void WriteSettings(bool riskyNeedsPasskey, bool localInputWins, bool runAsAdmin, bool peekAllowed, string extra)
    {
        File.WriteAllText(_dir.Paths.Safety, new JsonObject
        {
            ["phoneInput"] = true,
            ["riskyNeedsPasskey"] = riskyNeedsPasskey,
            ["localInputWins"] = localInputWins,
            ["runAsAdmin"] = runAsAdmin,
            ["note"] = extra,
        }.ToJsonString());
        File.WriteAllText(_dir.Paths.Status, new JsonObject { ["PeekAllowed"] = peekAllowed, ["note"] = extra }.ToJsonString());
    }

    private JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(path))!;

    [Fact]
    public void A_phones_restore_keeps_every_protection_that_is_on_now_and_restores_the_rest()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
        var backups = new SettingsBackups(_dir.Paths, time: time);

        // An old backup with every protection weakened (case of the names as written by hand: still found).
        WriteSettings(riskyNeedsPasskey: false, localInputWins: false, runAsAdmin: true, peekAllowed: true, extra: "old");
        var weak = backups.Create("weak")!;
        time.Advance(TimeSpan.FromMinutes(1));

        WriteSettings(riskyNeedsPasskey: true, localInputWins: true, runAsAdmin: false, peekAllowed: false, extra: "now");
        Assert.True(backups.Restore(weak.Id, neverWeaken: true, out var kept));

        var safety = Read(_dir.Paths.Safety);
        Assert.True(safety["riskyNeedsPasskey"]!.GetValue<bool>());
        Assert.True(safety["localInputWins"]!.GetValue<bool>());
        Assert.False(safety["runAsAdmin"]!.GetValue<bool>());
        Assert.Equal("old", safety["note"]!.GetValue<string>()); // everything else is restored
        var status = Read(_dir.Paths.Status);
        Assert.False(status["PeekAllowed"]!.GetValue<bool>());
        Assert.Equal("old", status["note"]!.GetValue<string>());
        Assert.Equal(4, kept.Count);
        Assert.Contains("Peek stays off", kept);
    }

    [Fact]
    public void A_phones_restore_may_make_things_safer_and_the_pc_restores_as_saved()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
        var backups = new SettingsBackups(_dir.Paths, time: time);

        WriteSettings(riskyNeedsPasskey: true, localInputWins: true, runAsAdmin: false, peekAllowed: false, extra: "safe");
        var safe = backups.Create("safe")!;
        time.Advance(TimeSpan.FromMinutes(1));
        WriteSettings(riskyNeedsPasskey: false, localInputWins: false, runAsAdmin: true, peekAllowed: true, extra: "weak");
        var weak = backups.Create("weak")!;
        time.Advance(TimeSpan.FromMinutes(1));

        // From a weak state, a phone may restore the safe backup: nothing is kept back.
        Assert.True(backups.Restore(safe.Id, neverWeaken: true, out var kept));
        Assert.Empty(kept);
        Assert.True(Read(_dir.Paths.Safety)["riskyNeedsPasskey"]!.GetValue<bool>());

        // The tray (the PC's owner) restores the weak backup exactly as saved.
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(backups.Restore(weak.Id));
        var safety = Read(_dir.Paths.Safety);
        Assert.False(safety["riskyNeedsPasskey"]!.GetValue<bool>());
        Assert.True(safety["runAsAdmin"]!.GetValue<bool>());
        Assert.True(Read(_dir.Paths.Status)["PeekAllowed"]!.GetValue<bool>());
    }

    [Fact]
    public void A_restore_without_the_safety_file_keeps_the_defaults_safe()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
        var backups = new SettingsBackups(_dir.Paths, time: time);
        WriteSettings(riskyNeedsPasskey: false, localInputWins: false, runAsAdmin: true, peekAllowed: true, extra: "weak");
        var weak = backups.Create("weak")!;
        time.Advance(TimeSpan.FromMinutes(1));

        // No safety.json or status.json now: the defaults are the safe values.
        File.Delete(_dir.Paths.Safety);
        File.Delete(_dir.Paths.Status);
        Assert.True(backups.Restore(weak.Id, neverWeaken: true, out var kept));
        Assert.Equal(4, kept.Count);
        Assert.True(Read(_dir.Paths.Safety)["riskyNeedsPasskey"]!.GetValue<bool>());
    }

    [Fact]
    public void The_restart_message_says_what_a_phones_restore_kept()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
        var backups = new SettingsBackups(_dir.Paths, time: time);
        WriteSettings(riskyNeedsPasskey: false, localInputWins: true, runAsAdmin: false, peekAllowed: true, extra: "weak");
        var weak = backups.Create("weak")!;
        time.Advance(TimeSpan.FromMinutes(1));
        WriteSettings(riskyNeedsPasskey: true, localInputWins: true, runAsAdmin: false, peekAllowed: false, extra: "now");

        PendingSettingsChange.Restore(weak.Id, "Pixel", fromPhone: true).Save(_dir.Paths);
        var message = PendingSettingsChange.ApplyAtStartup(_dir.Paths, backups);
        Assert.NotNull(message);
        Assert.Contains("can't weaken", message);
        Assert.Contains("risky actions ask for the passkey again", message);
        Assert.Contains("Peek stays off", message);
        Assert.True(Read(_dir.Paths.Safety)["riskyNeedsPasskey"]!.GetValue<bool>());
    }

    // ---- 6. Refused requests: their own file, one line per address and reason per 10 s ----

    [Fact]
    public void A_flood_of_refused_requests_never_reaches_the_command_log_and_writes_a_few_lines()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var commands = new CommandLog(_dir.Paths.CommandLog);
        commands.Write(new CommandLogEntry(time.GetLocalNow(), "Pixel", "192.168.1.20", "power.sleep", null, "ok"));
        var refused = new RefusedRequestLog(_dir.Paths.RefusedLog, time);
        var router = new RemoteCommandRouter(commands, time: time, refused: refused);

        // The audit's flood: 52,500 requests in 16 s from one unpaired address.
        for (var i = 0; i < 52_500; i++)
        {
            router.LogRefused("unpaired phone", "192.168.1.66", "POST /v1/remote/command", "not_paired");
            if (i % 3300 == 0)
            {
                time.Advance(TimeSpan.FromSeconds(1));
            }
        }

        refused.Flush();
        var lines = File.ReadAllLines(_dir.Paths.RefusedLog);
        Assert.InRange(lines.Length, 2, 8); // one line and one count per 10 s window
        var counted = lines.Sum(l => l.Contains(" more refused") ? long.Parse(l.Split(" | +")[1].Split(' ')[0]) : 1);
        Assert.Equal(52_500, counted);

        // The owner's command log is untouched.
        var log = File.ReadAllText(_dir.Paths.CommandLog);
        Assert.Contains("power.sleep", log);
        Assert.DoesNotContain("not_paired", log);
    }

    [Fact]
    public void Each_address_and_reason_gets_its_own_line_and_a_new_window_writes_again()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var refused = new RefusedRequestLog(_dir.Paths.RefusedLog, time);
        refused.Write("unpaired phone", "192.168.1.66", "GET /v1/remote/state", "not_paired");
        refused.Write("unpaired phone", "192.168.1.67", "GET /v1/remote/state", "not_paired");
        refused.Write("Pixel", "192.168.1.20", "POST /v1/remote/command", "session_required");
        refused.Write("unpaired phone", "192.168.1.66", "GET /v1/remote/state", "not_paired"); // counted

        Assert.Equal(3, File.ReadAllLines(_dir.Paths.RefusedLog).Length);

        time.Advance(RefusedRequestLog.Window + TimeSpan.FromSeconds(1));
        refused.Write("unpaired phone", "192.168.1.66", "GET /v1/remote/live", "not_paired");
        var lines = File.ReadAllLines(_dir.Paths.RefusedLog);
        Assert.Equal(5, lines.Length);
        Assert.Contains("+1 more refused", lines[3]);
        Assert.Contains("GET /v1/remote/live", lines[4]);
    }

    [Fact]
    public void Many_addresses_at_once_are_capped_per_window_and_the_rest_counted()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var refused = new RefusedRequestLog(_dir.Paths.RefusedLog, time);
        for (var i = 0; i < 500; i++)
        {
            refused.Write("unpaired phone", $"10.0.{i / 250}.{i % 250}", "GET /v1/remote/state", "not_paired");
        }

        Assert.Equal(RefusedRequestLog.MaxLinesPerWindow, File.ReadAllLines(_dir.Paths.RefusedLog).Length);
        refused.Flush();
        var last = File.ReadAllLines(_dir.Paths.RefusedLog)[^1];
        Assert.Contains($"+{500 - RefusedRequestLog.MaxLinesPerWindow} more refused requests not written", last);
    }

    [Fact]
    public void The_refused_log_sits_next_to_the_command_log_by_default()
    {
        using var remote = new RemoteControl(new DeviceStore(_dir.Paths.Devices), new CommandLog(_dir.Paths.CommandLog));
        Assert.Equal(Path.GetFullPath(_dir.Paths.RefusedLog), Path.GetFullPath(remote.RefusedLog.FilePath));
    }

    // ---- 7. Connections per address, a shared pool for unknown devices, room for paired phones ----

    [Fact]
    public void One_address_can_hold_only_a_few_connections()
    {
        var limiter = new ConnectionLimiter(new ConnectionLimits { PerAddress = 3, Unknown = 10, Total = 20 });
        var leases = Enumerable.Range(0, 3).Select(_i => limiter.TryAcquire("192.168.1.66", out string? _)).ToList();
        Assert.All(leases, Assert.NotNull);
        Assert.Null(limiter.TryAcquire("192.168.1.66", out var why));
        Assert.Equal("too_many_connections_from_address", why);
        Assert.NotNull(limiter.TryAcquire("192.168.1.67", out _));

        leases[0]!.Dispose();
        leases[0]!.Dispose(); // twice is harmless
        Assert.NotNull(limiter.TryAcquire("192.168.1.66", out _));
        Assert.Equal(4, limiter.Open);
    }

    [Fact]
    public void Unknown_devices_share_a_pool_and_paired_phones_keep_their_room()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var limiter = new ConnectionLimiter(new ConnectionLimits { PerAddress = 4, PerPairedAddress = 6, Unknown = 8, Total = 20 }, time);
        limiter.RememberPairedAddress("192.168.1.20");

        // Unpaired devices on many addresses fill the shared pool…
        for (var i = 0; i < 8; i++)
        {
            Assert.NotNull(limiter.TryAcquire($"192.168.1.{100 + (i / 4)}", out _));
        }

        Assert.Null(limiter.TryAcquire("192.168.1.150", out var why));
        Assert.Equal("too_many_unknown_connections", why);

        // …and a paired phone still gets in, with more connections than an unknown address.
        var phone = Enumerable.Range(0, 6).Select(_i => limiter.TryAcquire("192.168.1.20", out string? _)).ToList();
        Assert.All(phone, Assert.NotNull);
        Assert.Null(limiter.TryAcquire("192.168.1.20", out why));
        Assert.Equal("too_many_connections_from_address", why);
        Assert.Equal(8, limiter.OpenUnknown);

        // A day later the address is unknown again.
        time.Advance(TimeSpan.FromDays(2));
        Assert.False(limiter.IsPairedAddress("192.168.1.20"));
    }

    [Fact]
    public void A_connection_that_proves_it_is_a_paired_phone_leaves_the_shared_pool()
    {
        var limiter = new ConnectionLimiter(new ConnectionLimits { PerAddress = 4, Unknown = 2, Total = 20 });
        var first = limiter.TryAcquire("192.168.1.20", out _)!;
        var second = limiter.TryAcquire("192.168.1.21", out _)!;
        Assert.Null(limiter.TryAcquire("192.168.1.22", out _));

        first.MarkPaired();
        first.MarkPaired(); // once only
        Assert.True(first.IsPaired);
        Assert.Equal(1, limiter.OpenUnknown);
        Assert.True(limiter.IsPairedAddress("192.168.1.20"));
        Assert.NotNull(limiter.TryAcquire("192.168.1.22", out _));

        first.Dispose();
        second.Dispose();
        Assert.Equal(1, limiter.OpenUnknown);
        Assert.Equal(1, limiter.Open);
    }

    [Fact]
    public void The_total_is_a_hard_limit()
    {
        var limiter = new ConnectionLimiter(new ConnectionLimits { PerAddress = 2, PerPairedAddress = 2, Unknown = 2, Total = 3 });
        limiter.RememberPairedAddress("192.168.1.20");
        limiter.RememberPairedAddress("192.168.1.21");
        Assert.NotNull(limiter.TryAcquire("192.168.1.20", out _));
        Assert.NotNull(limiter.TryAcquire("192.168.1.20", out _));
        Assert.NotNull(limiter.TryAcquire("192.168.1.21", out _));
        Assert.Null(limiter.TryAcquire("192.168.1.21", out var why));
        Assert.Equal("too_many_connections", why);
    }
}

/// <summary>11. Smaller fixes: the router's XML never processes DTDs.</summary>
public sealed class RouterXmlTests
{
    [Fact]
    public void A_router_answer_with_a_DTD_is_refused()
    {
        const string laughs = """
            <?xml version="1.0"?>
            <!DOCTYPE root [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]>
            <root><URLBase>&b;</URLBase></root>
            """;
        Assert.Throws<System.Xml.XmlException>(() => UpnpRouterProbe.Parse(laughs));

        const string external = """
            <?xml version="1.0"?>
            <!DOCTYPE root SYSTEM "file:///c:/windows/win.ini">
            <root/>
            """;
        Assert.Throws<System.Xml.XmlException>(() => UpnpRouterProbe.Parse(external));
    }

    [Fact]
    public void A_normal_router_answer_still_reads()
    {
        var doc = UpnpRouterProbe.Parse("\ufeff<?xml version=\"1.0\"?><root xmlns=\"urn:schemas-upnp-org:device-1-0\"><URLBase>http://192.168.1.1:5000/</URLBase></root>");
        Assert.Equal("http://192.168.1.1:5000/", doc.Root!.Elements().Single().Value);
    }
}

/// <summary>9. "Run as administrator" only from a folder normal programs can't change.</summary>
public sealed class InstallLocationTests
{
    private const string User = "S-1-5-21-1000-2000-3000-1001";
    private const string Users = "S-1-5-32-545";
    private const string AuthenticatedUsers = "S-1-5-11";
    private const string Admins = "S-1-5-32-544";
    private const string System = "S-1-5-18";
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const string CreatorOwner = "S-1-3-0";
    private const string AllAppPackages = "S-1-15-2-1";
    private const uint Full = 0x1F01FF;
    private const uint Modify = 0x1301BF;
    private const uint ReadExecute = 0x1200A9;
    private const uint GenericReadExecute = 0xA0000000;

    // What Windows sets up (icacls on a fresh Windows 11).
    private static readonly PathSecurity Drive = new(@"C:\", TrustedInstaller,
    [
        new(Admins, true, Full), new(System, true, Full), new(Users, true, ReadExecute),
        new(AuthenticatedUsers, true, Modify, InheritOnly: true),
        new(AuthenticatedUsers, true, InstallLocationPolicy.AppendData), // "create folders" at the root
    ]);

    private static readonly PathSecurity ProgramFiles = new(@"C:\Program Files", TrustedInstaller,
    [
        new(TrustedInstaller, true, Full), new(System, true, Modify), new(Admins, true, Modify), new(Users, true, ReadExecute),
        new(Users, true, GenericReadExecute, InheritOnly: true), new(CreatorOwner, true, 0x10000000, InheritOnly: true),
        new(AllAppPackages, true, ReadExecute),
    ]);

    private static PathSecurity Inherited(string path, string owner) =>
        new(path, owner, [new(System, true, Full), new(Admins, true, Full), new(Users, true, ReadExecute), new(AllAppPackages, true, ReadExecute)]);

    private static InstallLocationCheck CheckProgramFiles(PathSecurity? file = null, PathSecurity? folder = null) =>
        InstallLocationPolicy.Check(
            file ?? Inherited(@"C:\Program Files\PocketPC\PocketPC.exe", Admins),
            folder ?? Inherited(@"C:\Program Files\PocketPC", Admins),
            [ProgramFiles, Drive],
            [User, Users, AuthenticatedUsers, "S-1-5-4", "S-1-1-0"]);

    [Fact]
    public void Program_Files_installed_by_the_installer_allows_admin_mode()
    {
        var check = CheckProgramFiles();
        Assert.True(check.AdminAllowed, check.Message);
    }

    [Fact]
    public void The_old_LOCALAPPDATA_install_is_refused()
    {
        var appData = new PathSecurity(@"C:\Users\me\AppData\Local\Programs\PocketPC", User,
            [new(System, true, Full), new(Admins, true, Full), new(User, true, Full)]);
        var check = InstallLocationPolicy.Check(
            new PathSecurity(appData.Path + @"\PocketPC.exe", User, appData.Entries),
            appData,
            [
                new(@"C:\Users\me\AppData\Local\Programs", User, appData.Entries),
                new(@"C:\Users\me\AppData\Local", User, appData.Entries),
                new(@"C:\Users\me\AppData", User, appData.Entries),
                new(@"C:\Users\me", User, appData.Entries),
                new(@"C:\Users", System, [new(System, true, Full), new(Admins, true, Full), new(Users, true, ReadExecute)]),
                Drive,
            ],
            [User, Users, AuthenticatedUsers]);
        Assert.False(check.AdminAllowed);
        Assert.Contains("install-pc.ps1", check.Message);
        Assert.Contains(InstallLocationPolicy.SuggestedFolder, check.Message);
    }

    [Fact]
    public void A_folder_a_user_made_at_the_drive_root_is_refused()
    {
        // C:\PocketPC made without admin rights: the user owns it and Authenticated Users may change it.
        var folder = new PathSecurity(@"C:\PocketPC", User,
            [new(Admins, true, Full), new(System, true, Full), new(Users, true, ReadExecute), new(AuthenticatedUsers, true, Modify)]);
        var check = InstallLocationPolicy.Check(new PathSecurity(@"C:\PocketPC\PocketPC.exe", Admins, folder.Entries), folder, [Drive], [User]);
        Assert.False(check.AdminAllowed);
    }

    [Theory]
    [InlineData(InstallLocationPolicy.WriteData)]
    [InlineData(InstallLocationPolicy.Delete)]
    [InlineData(InstallLocationPolicy.WriteDac)]
    [InlineData(InstallLocationPolicy.WriteOwner)]
    [InlineData(InstallLocationPolicy.GenericAll)]
    public void Any_way_for_users_to_change_the_exe_is_refused(uint right)
    {
        var file = Inherited(@"C:\Program Files\PocketPC\PocketPC.exe", Admins);
        file = file with { Entries = [.. file.Entries, new(Users, true, right)] };
        Assert.False(CheckProgramFiles(file: file).AdminAllowed);
    }

    [Theory]
    [InlineData(InstallLocationPolicy.WriteData)]   // plant a DLL next to it
    [InlineData(InstallLocationPolicy.DeleteChild)] // delete and replace PocketPC.exe
    [InlineData(InstallLocationPolicy.WriteDac)]
    public void A_folder_users_can_add_to_or_delete_from_is_refused(uint right)
    {
        var folder = Inherited(@"C:\Program Files\PocketPC", Admins);
        folder = folder with { Entries = [.. folder.Entries, new(AuthenticatedUsers, true, right)] };
        Assert.False(CheckProgramFiles(folder: folder).AdminAllowed);
    }

    [Fact]
    public void Owned_by_the_user_inherit_only_entries_and_admins_rights()
    {
        Assert.False(CheckProgramFiles(file: Inherited(@"C:\Program Files\PocketPC\PocketPC.exe", User)).AdminAllowed);

        // Entries only for new children don't count; administrators and SYSTEM may change anything.
        var folder = Inherited(@"C:\Program Files\PocketPC", Admins);
        folder = folder with { Entries = [.. folder.Entries, new(Users, true, Full, InheritOnly: true), new(Admins, true, Full), new(System, true, Full)] };
        Assert.True(CheckProgramFiles(folder: folder).AdminAllowed);

        // Even if a token lists Administrators, it never counts as a normal user.
        var check = InstallLocationPolicy.Check(
            Inherited(@"C:\Program Files\PocketPC\PocketPC.exe", Admins), Inherited(@"C:\Program Files\PocketPC", Admins),
            [ProgramFiles, Drive], [User, Admins, System]);
        Assert.True(check.AdminAllowed);
    }

    [Fact]
    public void A_folder_above_that_users_can_rename_or_empty_is_refused()
    {
        var weakProgramFiles = ProgramFiles with { Entries = [.. ProgramFiles.Entries, new(Users, true, InstallLocationPolicy.DeleteChild)] };
        var check = InstallLocationPolicy.Check(
            Inherited(@"C:\Program Files\PocketPC\PocketPC.exe", Admins), Inherited(@"C:\Program Files\PocketPC", Admins),
            [weakProgramFiles, Drive], [User]);
        Assert.False(check.AdminAllowed);
        Assert.Contains("a folder above it", check.Message);
    }

    [Fact]
    public void An_unreadable_location_is_refused()
    {
        var check = InstallLocationCheck.Unknown(@"C:\x\PocketPC.exe", "access denied");
        Assert.False(check.AdminAllowed);
        Assert.Contains("won't run as administrator", check.Message);
    }
}

/// <summary>Connection limits and the passkey check for restores through the real server, over mutual TLS.</summary>
public sealed class SecurityServerTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly SimulatedSunshine _sunshine = new();
    private readonly PairingWindow _pairing = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private X509Certificate2Holder _cert = null!;
    private DeviceStore _devices = null!;
    private RemoteControl _remote = null!;
    private CompanionServer _server = null!;
    private int _restores;

    public async Task InitializeAsync()
    {
        _cert = new X509Certificate2Holder(ServerCertificate.LoadOrCreate(_dir.Paths.ServerCertificate, new EphemeralSecretProtector(), "TEST-PC"));
        _devices = new DeviceStore(_dir.Paths.Devices);
        _remote = new RemoteControl(_devices, new CommandLog(_dir.Paths.CommandLog));
        _remote.Commands.Register("settings.restore", _ =>
        {
            Interlocked.Increment(ref _restores);
            return Task.FromResult(RemoteReply.Ok(new { restart = true }));
        });
        _remote.Commands.Register("settings.reset", _ => Task.FromResult(RemoteReply.Ok(new { restart = true })));
        _server = new CompanionServer(
            new CompanionServerOptions
            {
                Certificate = _cert.Value,
                PcId = "pc-1",
                PcName = () => "Test PC",
                Port = 0,
                Sunshine = () => new SunshineInfo(true, 47989, "sunshine-fp"),
                Connections = new ConnectionLimits
                {
                    PerAddress = 3,
                    PerPairedAddress = 6,
                    Unknown = 4,
                    Total = 16,
                    // Long enough for a TLS handshake and one request on a busy test machine; short enough to wait out.
                    UnpairedLifetime = TimeSpan.FromMilliseconds(1500),
                },
            },
            _devices,
            _pairing,
            new SunshinePairing(_sunshine, _devices, waitForRequest: TimeSpan.FromSeconds(1)),
            new DeviceRevoker(_devices, _sunshine),
            _remote,
            time: _time);
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _remote.Dispose();
        _cert.Value.Dispose();
        _dir.Dispose();
    }

    private sealed record X509Certificate2Holder(System.Security.Cryptography.X509Certificates.X509Certificate2 Value);

    private static Task<HttpResponseMessage> Command(HttpClient client, string action, object? args = null) =>
        client.PostAsJsonAsync("v1/remote/command", new { action, args });

    [Fact]
    public async Task Restoring_a_backup_or_forgetting_phones_with_an_old_unlock_is_refused()
    {
        var cert = TestCertificates.CreateClient("Pixel");
        using var client = TestCertificates.PhoneClient(_server.BoundPort, _server.ServerFingerprint, cert);
        var session = _pairing.Open();
        var proof = PairingProof.ForClient(session.Code, Fingerprint.Of(cert), _server.ServerFingerprint);
        var paired = await (await client.PostAsJsonAsync("v1/pair", new PairRequest("Pixel", "Model X", proof))).ReadJson<PairResponse>();
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, paired.DeviceId);

        _time.Advance(TimeSpan.FromMinutes(3));
        var restore = await Command(client, "settings.restore", new { id = "20261201-120000-000" });
        Assert.Equal(HttpStatusCode.Forbidden, restore.StatusCode);
        var body = await restore.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("fresh_unlock_required", body.GetProperty("error").GetString());
        Assert.Equal("restoring a settings backup", body.GetProperty("detail").GetString());
        Assert.Equal(0, _restores);

        var forget = await Command(client, "settings.reset", new { scope = "all", forgetPairing = true });
        Assert.Equal(HttpStatusCode.Forbidden, forget.StatusCode);

        // A normal reset never asks; after a fresh unlock the restore goes through.
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "settings.reset", new { scope = "all" })).StatusCode);
        await passkey.UnlockAsync(client, paired.DeviceId);
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "settings.restore", new { id = "20261201-120000-000" })).StatusCode);
        Assert.Equal(1, _restores);
    }

    /// <summary>True when the server closed the connection (a read returns nothing or fails).</summary>
    private static async Task<bool> ClosedByServer(TcpClient tcp, TimeSpan within)
    {
        using var timeout = new CancellationTokenSource(within);
        try
        {
            var buffer = new byte[16];
            return await tcp.GetStream().ReadAsync(buffer, timeout.Token) == 0;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    [Fact]
    public async Task An_unpaired_device_gets_a_few_connections_that_close_quickly()
    {
        var held = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, _server.BoundPort);
                held.Add(tcp);
            }

            // The handshake hasn't started: TLS would wait, so these stay open for now.
            Assert.False(await ClosedByServer(held[0], TimeSpan.FromMilliseconds(150)));

            // A fourth from the same address is closed at once and logged as refused.
            using var fourth = new TcpClient();
            await fourth.ConnectAsync(IPAddress.Loopback, _server.BoundPort);
            Assert.True(await ClosedByServer(fourth, TimeSpan.FromSeconds(5)));
            _remote.RefusedLog.Flush();
            Assert.Contains("refused: too_many_connections_from_address", File.ReadAllText(_remote.RefusedLog.FilePath));
        }
        finally
        {
            held.ForEach(t => t.Dispose());
        }

        // An unpaired TLS connection that stays open is closed after its lifetime.
        using var stranger = TestCertificates.PhoneClient(_server.BoundPort, _server.ServerFingerprint, TestCertificates.CreateClient("Stranger"));
        await WaitUntil(() => _server.Connections.Open == 0);
        Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync("v1/hello")).StatusCode);
        Assert.Equal(1, _server.Connections.Open);
        await WaitUntil(() => _server.Connections.Open == 0, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_paired_phone_keeps_its_connection_and_its_address_gets_more_room()
    {
        var cert = TestCertificates.CreateClient("Pixel");
        using var client = TestCertificates.PhoneClient(_server.BoundPort, _server.ServerFingerprint, cert);
        var session = _pairing.Open();
        var proof = PairingProof.ForClient(session.Code, Fingerprint.Of(cert), _server.ServerFingerprint);
        var paired = await (await client.PostAsJsonAsync("v1/pair", new PairRequest("Pixel", "Model X", proof))).ReadJson<PairResponse>();
        using var passkey = new TestPasskey();
        await passkey.RegisterAsync(client, paired.DeviceId);

        Assert.True(_server.Connections.IsPairedAddress("127.0.0.1"));
        Assert.Equal(0, _server.Connections.OpenUnknown);

        // Well past the unpaired lifetime, the phone's connection is still the same one and still works.
        await Task.Delay(TimeSpan.FromMilliseconds(2500));
        Assert.Equal(1, _server.Connections.Open);
        Assert.Equal(HttpStatusCode.OK, (await Command(client, "ping")).StatusCode);
    }

    private static async Task WaitUntil(Func<bool> condition, TimeSpan? within = null)
    {
        var deadline = DateTime.UtcNow + (within ?? TimeSpan.FromSeconds(5));
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20);
        }
    }
}
