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
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            // Ein vom Betrieb vorgegebenes Verzeichnis mit eigenen Rechten soll den Start nicht verhindern.
            Console.Error.WriteLine($"Warnung: Zugriffsrechte für {dir} konnten nicht eingeschränkt werden: {e.Message}");
        }
    }

    /// <summary>
    /// Unter C:\ProgramData dürfen sonst alle lokalen Benutzer lesen. Zugriff erhalten nur das System,
    /// die Administratoren und das Konto, unter dem der Dienst läuft.
    /// Unter ProgramData darf zudem jeder Benutzer Ordner anlegen. Wer den Ordner vor der Installation selbst anlegt,
    /// bliebe als Besitzer berechtigt und könnte Dateien mit eigenen Rechten hinterlegen. Deshalb wird auch der Besitz
    /// übernommen, und alles im Ordner erbt wieder nur die Rechte des Ordners.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void RestrictWindows(string dir)
    {
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        using var me = WindowsIdentity.GetCurrent();
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        // Den Besitz vergeben darf nur das System oder ein Administrator mit erhöhten Rechten (Dienst und Setup).
        var takeOwnership = me.IsSystem || new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);

        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        if (takeOwnership) acl.SetOwner(admins);
        SecurityIdentifier[] allowed = [new(WellKnownSidType.LocalSystemSid, null), admins, me.User!];
        foreach (var sid in allowed.Distinct())
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        var root = new DirectoryInfo(dir);
        root.SetAccessControl(acl);

        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var entry in root.EnumerateFileSystemInfos("*", all))
        {
            try
            {
                if (entry is DirectoryInfo d)
                {
                    var s = new DirectorySecurity();
                    s.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                    if (takeOwnership) s.SetOwner(admins);
                    d.SetAccessControl(s);
                }
                else if (entry is FileInfo f)
                {
                    var s = new FileSecurity();
                    s.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                    if (takeOwnership) s.SetOwner(admins);
                    f.SetAccessControl(s);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException)
            {
                Console.Error.WriteLine($"Warnung: Zugriffsrechte für {entry.FullName} konnten nicht zurückgesetzt werden: {e.Message}");
            }
        }
    }
}
