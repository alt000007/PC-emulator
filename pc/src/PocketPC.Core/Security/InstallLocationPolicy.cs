namespace PocketPC.Core.Security;

/// <summary>One allow or deny entry of a Windows access list (the raw access mask, the SID it's for).</summary>
public sealed record AccessEntry(string Sid, bool Allow, uint Rights, bool InheritOnly = false);

/// <summary>The owner and access list of a file or folder.</summary>
public sealed record PathSecurity(string Path, string? OwnerSid, IReadOnlyList<AccessEntry> Entries);

/// <summary>Whether "Run as administrator" may be used from where PocketPC.exe is, and why not.</summary>
public sealed record InstallLocationCheck(bool AdminAllowed, string? ExePath, string Message)
{
    public static InstallLocationCheck Unknown(string? exePath, string why) => new(false, exePath,
        $"PocketPC couldn't check who can change {exePath ?? "PocketPC.exe"} ({why}), so it won't run as administrator.");
}

/// <summary>
/// "Run as administrator" starts PocketPC.exe with full rights. If programs running as a normal user can change
/// PocketPC.exe or its folder (as in %LOCALAPPDATA%), any of them could replace it and get those rights at the next
/// start. So admin mode is allowed only when none of these can be changed by a normal user:
/// <list type="bullet">
/// <item>PocketPC.exe: write, append, delete, change permissions or owner.</item>
/// <item>Its folder: add files or folders (a planted DLL), delete or rename anything in it, change permissions or owner.</item>
/// <item>Every folder above it: delete or rename the folder below, change permissions or owner (and rename the folder
/// itself, except for the drive).</item>
/// </list>
/// A normal user owning any of them counts too (owners can always change permissions). Deny entries are ignored, so a
/// path that's only safe because of a deny entry counts as changeable: the check errs on the safe side.
/// C:\Program Files\PocketPC (install-pc.ps1) passes; %LOCALAPPDATA%\Programs\PocketPC doesn't.
/// </summary>
public static class InstallLocationPolicy
{
    public const uint WriteData = 0x2;          // file: change contents; folder: add files
    public const uint AppendData = 0x4;         // file: append; folder: add subfolders
    public const uint DeleteChild = 0x40;       // folder: delete or rename anything in it
    public const uint Delete = 0x10000;
    public const uint WriteDac = 0x40000;       // change permissions
    public const uint WriteOwner = 0x80000;     // take ownership
    public const uint GenericAll = 0x10000000;
    public const uint GenericWrite = 0x40000000;

    public const string SuggestedFolder = @"C:\Program Files\PocketPC";

    private const uint FileRisk = WriteData | AppendData | Delete | WriteDac | WriteOwner | GenericAll | GenericWrite;
    private const uint FolderRisk = WriteData | AppendData | DeleteChild | Delete | WriteDac | WriteOwner | GenericAll | GenericWrite;
    private const uint AncestorRisk = DeleteChild | Delete | WriteDac | WriteOwner | GenericAll;
    private const uint RootRisk = DeleteChild | WriteDac | WriteOwner | GenericAll;

    /// <summary>
    /// Groups every normal user is in (Everyone, Users, Authenticated Users, Interactive, Local, Guests, all app
    /// packages). Add the user's own SID and groups.
    /// </summary>
    public static readonly IReadOnlyList<string> AlwaysUntrusted =
        ["S-1-1-0", "S-1-5-32-545", "S-1-5-11", "S-1-5-4", "S-1-2-0", "S-1-5-32-546", "S-1-15-2-1", "S-1-15-2-2"];

    /// <summary>
    /// Accounts that are administrators already (SYSTEM, Administrators, TrustedInstaller, the local and network
    /// service, Creator Owner, local admin accounts): never counted as normal users even if the token lists them.
    /// </summary>
    public static readonly IReadOnlySet<string> Trusted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "S-1-5-18", "S-1-5-19", "S-1-5-20", "S-1-5-32-544", "S-1-3-0", "S-1-3-1", "S-1-5-114",
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464",
    };

    /// <summary>
    /// <paramref name="file"/> is PocketPC.exe, <paramref name="folder"/> its folder, <paramref name="ancestors"/> the
    /// folders above, nearest first (the drive last). <paramref name="untrusted"/>: SIDs a normal process of this user
    /// has (<see cref="AlwaysUntrusted"/> plus the user and their groups).
    /// </summary>
    public static InstallLocationCheck Check(
        PathSecurity file, PathSecurity folder, IReadOnlyList<PathSecurity> ancestors, IEnumerable<string> untrusted)
    {
        var normal = new HashSet<string>(untrusted.Concat(AlwaysUntrusted), StringComparer.OrdinalIgnoreCase);
        normal.ExceptWith(Trusted);

        var problem = Problem(file, FileRisk, normal, "PocketPC.exe")
            ?? Problem(folder, FolderRisk, normal, "its folder");
        for (var i = 0; problem is null && i < ancestors.Count; i++)
        {
            var isDrive = i == ancestors.Count - 1;
            problem = Problem(ancestors[i], isDrive ? RootRisk : AncestorRisk, normal, "a folder above it");
        }

        return problem is null
            ? new InstallLocationCheck(true, file.Path,
                $"PocketPC.exe is in {folder.Path}, which only administrators can change: \"Run as administrator\" can be used.")
            : new InstallLocationCheck(false, file.Path,
                $"PocketPC.exe is in {folder.Path}, and programs running without administrator rights can change {problem}. " +
                "Running it as administrator would let any of them take over this PC, so \"Run as administrator\" stays off. " +
                $"Run install-pc.ps1 to install PocketPC to {SuggestedFolder}, then switch it on again.");
    }

    private static string? Problem(PathSecurity path, uint risky, HashSet<string> normal, string what)
    {
        if (path.OwnerSid is not null && normal.Contains(path.OwnerSid))
        {
            return $"{what} ({path.Path}: owned by a normal user)";
        }

        foreach (var entry in path.Entries)
        {
            if (entry.Allow && !entry.InheritOnly && (entry.Rights & risky) != 0 && normal.Contains(entry.Sid))
            {
                return $"{what} ({path.Path})";
            }
        }

        return null;
    }
}
