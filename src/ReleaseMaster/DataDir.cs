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
            else if (forService && MacServiceIds() is { } ids)
            {
                // macOS mit eigenem Dienstkonto: Rechte setzt nur root (Setup, Befehle mit sudo).
                if (Environment.IsPrivilegedProcess && !OperatingSystem.IsWindows()) ProtectMac(dir, ids.Gid);
            }
            else File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            // Ein vom Betrieb vorgegebenes Verzeichnis mit eigenen Rechten soll den Start nicht verhindern.
            Console.Error.WriteLine($"Warnung: Zugriffsrechte für {dir} konnten nicht eingeschränkt werden: {e.Message}");
        }
    }

    /// <summary>macOS: Benutzer, unter dem der Dienst läuft (vom Paket angelegt).</summary>
    public const string MacUser = "_releasemaster";

    /// <summary>Benutzer- und Gruppennummer von _releasemaster, oder null (nicht macOS oder noch nicht angelegt).</summary>
    public static (uint Uid, uint Gid)? MacServiceIds()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        return Id("-u") is { } uid && Id("-g") is { } gid ? (uid, gid) : null;

        static uint? Id(string flag)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/id", [flag, MacUser]) { RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = System.Diagnostics.Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode == 0 && uint.TryParse(output.Trim(), out var v) ? v : null;
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }
    }

    /// <summary>
    /// macOS: Ordner root:_releasemaster mit Sticky-Bit (1770). Der Dienst schreibt seine eigenen Dateien, kann aber
    /// config.json (Update-Schlüssel, Zertifikat) und das Zertifikat von root weder ändern noch umbenennen noch löschen.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private static void ProtectMac(string dir, uint gid)
    {
        Check(Lchown(dir, 0, gid), dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.StickyBit);
        foreach (var name in new[] { Setup.AppConfig.FileName, Setup.SelfSignedCert.FileName })
        {
            var f = new FileInfo(Path.Combine(dir, name));
            if (!f.Exists || f.LinkTarget is not null) continue;
            Check(Lchown(f.FullName, 0, gid), f.FullName);
            File.SetUnixFileMode(f.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }

        static void Check(int rc, string path)
        {
            if (rc != 0) throw new IOException($"Besitz von {path} liess sich nicht setzen (Fehler {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).");
        }
    }

    /// <summary>
    /// macOS: Befehle, die mit sudo gestartet werden und die Daten ändern (notfall-admin, backup, restore), laufen als
    /// _releasemaster weiter. So entstehen im Datenverzeichnis keine Dateien, die der Dienst nicht mehr schreiben kann,
    /// und root fasst nichts an, was der Dienst dort hinlegen konnte.
    /// </summary>
    public static void DropToServiceAccount()
    {
        if (!OperatingSystem.IsMacOS() || !Environment.IsPrivilegedProcess || MacServiceIds() is not { } ids) return;
        if (SetGroups(1, [ids.Gid]) != 0 || SetGid(ids.Gid) != 0 || SetUid(ids.Uid) != 0 || GetUid() != ids.Uid)
            throw new InvalidOperationException($"Konnte nicht zum Benutzer {MacUser} wechseln.");
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "lchown", SetLastError = true)]
    private static extern int Lchown(string path, uint owner, uint group);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setgroups", SetLastError = true)]
    private static extern int SetGroups(int count, uint[] groups);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setgid", SetLastError = true)]
    private static extern int SetGid(uint gid);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setuid", SetLastError = true)]
    private static extern int SetUid(uint uid);
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();

    /// <summary>
    /// Schreibt eine Datei neu, ohne einem Verweis zu folgen: Was am Ort liegt, wird zuerst entfernt, dann wird die
    /// Datei exklusiv angelegt. Liegt in der Zwischenzeit wieder etwas dort, schlägt das Schreiben fehl. Für root
    /// (bzw. System) in einem Ordner, in dem auch der Dienst Dateien anlegen kann.
    /// </summary>
    public static void WriteNew(string path, ReadOnlySpan<byte> content)
    {
        if (File.Exists(path) || new FileInfo(path).LinkTarget is not null) File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var f = new FileStream(path, options);
        f.Write(content);
    }

    public static void WriteNew(string path, string text) => WriteNew(path, System.Text.Encoding.UTF8.GetBytes(text));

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
                else if (entry is FileInfo copy && forService && SetupCopy(copy, dir))
                {
                    // Rückfallkopien des Setups: Eine, die nicht vom Setup stammt (vom Dienst hingelegt), verschwindet. Sonst
                    // gälte sie nach der Übernahme des Besitzes als «vom Setup» und käme beim Zurückrollen als config.json zurück.
                    if (!Setup.AppConfig.IsFromSetup(copy.FullName)) copy.Delete();
                    else ProtectConfig(copy.FullName, admins, service);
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

    /// <summary>Rückfallkopie oder Merker des Setups direkt im Datenverzeichnis (config.json.bak, config.json.new).</summary>
    private static bool SetupCopy(FileInfo f, string dir) =>
        string.Equals(f.DirectoryName?.TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
        && (f.Name.Equals(Setup.AppConfig.FileName + ".bak", StringComparison.OrdinalIgnoreCase) || f.Name.Equals(Setup.AppConfig.FileName + ".new", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Schützt eine Datei des Setups wie config.json: Der Dienst darf sie lesen, aber nicht ändern. Für die Rückfallkopie
    /// (config.json.bak), den Merker (config.json.new) und die zurückgeholte config.json. Nur unter Windows und nur, wenn
    /// das System oder ein Administrator mit erhöhten Rechten läuft; sonst ändert sich nichts.
    /// </summary>
    public static void ProtectSetupFile(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        ProtectSetupFileWindows(path);
    }

    [SupportedOSPlatform("windows")]
    private static void ProtectSetupFileWindows(string path)
    {
        using var me = WindowsIdentity.GetCurrent();
        if (!me.IsSystem && !new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) return;
        ProtectConfig(path, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), new SecurityIdentifier(Setup.ServiceAccount.Sid));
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
