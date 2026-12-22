using System.Security.AccessControl;
using System.Security.Principal;
using PocketPC.Core.Security;

namespace PocketPC.Companion;

/// <summary>
/// Reads the owners and access lists of PocketPC.exe, its folder and every folder above it, and asks
/// <see cref="InstallLocationPolicy"/> whether "Run as administrator" is safe from there.
/// </summary>
internal static class WindowsInstallLocation
{
    private static InstallLocationCheck? _cached;

    /// <summary>The check for the running PocketPC.exe (read once; the location doesn't change while it runs).</summary>
    public static InstallLocationCheck Current => _cached ??= Check(Environment.ProcessPath);

    public static InstallLocationCheck Check(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            return InstallLocationCheck.Unknown(exePath, "PocketPC.exe wasn't found");
        }

        try
        {
            var file = new FileInfo(exePath);
            var fileSecurity = Read(file.FullName, file.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
            var folder = file.Directory!;
            var folderSecurity = Read(folder.FullName, folder.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
            var ancestors = new List<PathSecurity>();
            for (var parent = folder.Parent; parent is not null; parent = parent.Parent)
            {
                ancestors.Add(Read(parent.FullName, parent.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)));
            }

            return InstallLocationPolicy.Check(fileSecurity, folderSecurity, ancestors, NormalUserSids());
        }
        catch (SystemException e) // access denied, I/O, an identity that can't be translated…
        {
            return InstallLocationCheck.Unknown(exePath, e.Message);
        }
    }

    private static PathSecurity Read(string path, FileSystemSecurity security)
    {
        var owner = security.GetOwner(typeof(SecurityIdentifier))?.Value;
        var entries = new List<AccessEntry>();
        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            entries.Add(new AccessEntry(
                rule.IdentityReference.Value,
                rule.AccessControlType == AccessControlType.Allow,
                unchecked((uint)(int)rule.FileSystemRights),
                (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0));
        }

        return new PathSecurity(path, owner, entries);
    }

    /// <summary>The user and the groups a normal (not elevated) process of this user has.</summary>
    private static IEnumerable<string> NormalUserSids()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } user)
        {
            yield return user.Value;
        }

        foreach (var group in identity.Groups ?? [])
        {
            // Mandatory integrity labels aren't groups that ACLs grant rights to.
            if (!group.Value.StartsWith("S-1-16-", StringComparison.Ordinal))
            {
                yield return group.Value;
            }
        }
    }
}
