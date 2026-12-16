using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace WindowScatter;

internal static class ProtectedInstallation
{
    private const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{EBCE0479-6557-4200-B7A9-896378FE24C5}_is1";
    private const string Folder = "Amon View Protected";
    private const FileSystemRights Changes = FileSystemRights.Write | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
        FileSystemRights.TakeOwnership | (FileSystemRights)0x50000000; // GENERIC_WRITE and GENERIC_ALL

    internal static bool IsRegistered()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var windows = machine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion");
        using var registration = machine.OpenSubKey(Registration);
        const RegistryValueOptions raw = RegistryValueOptions.DoNotExpandEnvironmentNames;
        return windows?.GetValue("ProgramFilesDir", null, raw) is string root &&
            registration?.GetValue("DisplayIcon", null, raw) is string icon &&
            registration.GetValue("DisplayVersion", null, raw) is string version &&
            Matches(root, Environment.ProcessPath, AppContext.BaseDirectory, icon, version);
    }

    internal static bool Matches(string root, string? executable, string directory, string icon, string version)
    {
        if (version != typeof(ProtectedInstallation).Assembly.GetName().Version?.ToString(3) ||
            !Path.IsPathFullyQualified(root) || !char.IsAsciiLetter(root[0]) || root[1] != ':') return false;
        string folder = Path.Combine(root, Folder);
        string expected = Path.Combine(folder, "MissionView.exe");
        return string.Equals(Path.TrimEndingDirectorySeparator(directory), folder, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(executable, expected, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(icon, expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static string VerifiedExecutable()
    {
        if (!IsRegistered()) throw new InvalidOperationException("Only the matching Amon View (Protected) installation in Program Files can run as administrator. Open it from Start.");
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        if (directory.Parent == null || new DriveInfo(directory.Root.FullName).DriveType != DriveType.Fixed)
            throw new InvalidOperationException("A local Program Files installation is required.");
        Verify(directory.Parent);
        VerifyTree(directory);
        return Environment.ProcessPath!;
    }

    private static void VerifyTree(DirectoryInfo folder)
    {
        Verify(folder);
        foreach (var entry in folder.EnumerateFileSystemInfos())
            if (entry is DirectoryInfo child) VerifyTree(child);
            else Verify(entry);
    }

    private static void Verify(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("The protected installation contains a redirected path.");
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
        FileSystemSecurity security = entry is DirectoryInfo folder ? folder.GetAccessControl(sections) :
            ((FileInfo)entry).GetAccessControl(sections);
        if (!IsProtected(new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0)))
            throw new InvalidOperationException("Amon View could not verify the installation permissions. Reinstall the protected edition.");
    }

    internal static bool IsProtected(RawSecurityDescriptor acl)
    {
        static bool Trusted(SecurityIdentifier? id) => id?.Value is "S-1-5-18" or "S-1-5-32-544" or
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller
        if (!Trusted(acl.Owner) || acl.DiscretionaryAcl == null) return false;
        foreach (GenericAce ace in acl.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not CommonAce rule) return false;
            if (rule.AceQualifier == AceQualifier.AccessAllowed && (rule.AccessMask & (int)Changes) != 0 &&
                !Trusted(rule.SecurityIdentifier)) return false;
        }
        return true;
    }
}
