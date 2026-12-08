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

    /// <param name="forService">false für den Ordner des Update-Helfers: Dort darf der Dienst nichts schreiben.</param>
    public static void EnsureProtected(string dir, bool forService = true)
    {
        Directory.CreateDirectory(dir);
        try
        {
            if (OperatingSystem.IsWindows()) RestrictWindows(dir, forService);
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
    private static void RestrictWindows(string dir, bool forService)
    {
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        using var me = WindowsIdentity.GetCurrent();
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        // Rechte und Besitz vergibt nur das System oder ein Administrator mit erhöhten Rechten (Setup, Befehle auf
        // dem Server). Der Dienst selbst läuft unter NT SERVICE\ReleaseMaster und lässt die Rechte, wie sie sind.
        if (!me.IsSystem && !new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) return;
        var service = new SecurityIdentifier(Setup.ServiceAccount.Sid);

        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.SetOwner(admins);
        SecurityIdentifier[] allowed = [new(WellKnownSidType.LocalSystemSid, null), admins, me.User!];
        foreach (var sid in allowed.Distinct())
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        // Der Dienst darf lesen und schreiben, aber keine Rechte ändern und nichts löschen, was ihm nicht gehört.
        if (forService) acl.AddAccessRule(new FileSystemAccessRule(service, FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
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
                    s.SetOwner(admins);
                    d.SetAccessControl(s);
                }
                else if (entry is FileInfo f)
                {
                    var s = new FileSecurity();
                    s.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                    s.SetOwner(admins);
                    f.SetAccessControl(s);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException)
            {
                Console.Error.WriteLine($"Warnung: Zugriffsrechte für {entry.FullName} konnten nicht zurückgesetzt werden: {e.Message}");
            }
        }
        if (forService) ProtectConfig(Path.Combine(dir, Setup.AppConfig.FileName), admins, service);
    }

    /// <summary>
    /// config.json enthält Update-Schlüssel und das Zertifikat. Der Dienst darf sie nur lesen; sonst könnte ein
    /// übernommener Dienst dem Update-Helfer einen eigenen Schlüssel unterschieben.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void ProtectConfig(string path, SecurityIdentifier admins, SecurityIdentifier service)
    {
        if (!File.Exists(path)) return;
        var s = new FileSecurity();
        s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        s.SetOwner(admins);
        s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new FileSystemAccessRule(service, FileSystemRights.Read, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(s);
    }
}
