using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ReleaseMaster;

/// <summary>Das Datenverzeichnis enthält Kundendaten und den Audit-Trail und ist deshalb nur für den Dienst zugänglich.</summary>
public static class DataDir
{
    public static string Default => OperatingSystem.IsMacOS()
        ? "/Library/Application Support/ReleaseMaster"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ReleaseMaster");

    public static void EnsureProtected(string dir)
    {
        Directory.CreateDirectory(dir);
        try
        {
            if (OperatingSystem.IsWindows()) RestrictWindows(dir);
            else File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Ein vom Betrieb vorgegebenes Verzeichnis mit eigenen Rechten soll den Start nicht verhindern.
            Console.Error.WriteLine($"Warnung: Zugriffsrechte für {dir} konnten nicht eingeschränkt werden: {e.Message}");
        }
    }

    /// <summary>
    /// Unter C:\ProgramData dürfen sonst alle lokalen Benutzer lesen. Zugriff erhalten nur das System,
    /// die Administratoren und das Konto, unter dem der Dienst läuft.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void RestrictWindows(string dir)
    {
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        SecurityIdentifier[] allowed =
        [
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
            WindowsIdentity.GetCurrent().User!,
        ];
        foreach (var sid in allowed.Distinct())
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(acl);
    }
}
