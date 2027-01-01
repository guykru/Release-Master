using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using ReleaseMaster.Update;

namespace ReleaseMaster.Setup;

/// <summary>
/// Windows: Der Dienst läuft unter dem virtuellen Konto <c>NT SERVICE\ReleaseMaster</c>. Im Netz tritt es als
/// Computerkonto auf (DOMÄNE\SERVER$), deshalb bleiben Windows-Anmeldung (Kerberos) und Sicherungen auf Freigaben
/// wie unter LocalSystem. Auf dem Server selbst darf es nur, was das Setup hier freigibt.
/// </summary>
public static class ServiceAccount
{
    public const string ServiceName = "ReleaseMaster";
    public const string AccountName = @"NT SERVICE\ReleaseMaster";

    /// <summary>
    /// SID eines Dienstkontos (S-1-5-80-…): SHA-1 über den Dienstnamen in Grossbuchstaben (UTF-16), als fünf Zahlen.
    /// Braucht den Dienst nicht; das Setup vergibt Rechte, bevor Windows ihn kennt.
    /// </summary>
    public static string SidFor(string serviceName)
    {
        var hash = SHA1.HashData(Encoding.Unicode.GetBytes(serviceName.ToUpperInvariant()));
        var parts = Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4));
        return "S-1-5-80-" + string.Join('-', parts);
    }

    public static string Sid => SidFor(ServiceName);

    /// <summary>Rechte für den Update-Helfer-Dienst: System und Administratoren wie üblich, das Dienstkonto darf ihn nur starten.</summary>
    public static string HelperServiceSddl(string serviceSid) =>
        "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"
        + $"(A;;CCLCRPLORC;;;{serviceSid})";

    /// <summary>
    /// <c>ReleaseMaster dienstkonto</c>, vom Setup nach dem Einrichten der Dienste aufgerufen (mit vollen Rechten).
    /// Ergänzt nur Rechte und nimmt keine weg; ein Abbruch oder eine ältere Version läuft deshalb weiter.
    /// </summary>
    public static int Run(string dataDir, TextWriter log)
    {
        if (!OperatingSystem.IsWindows()) { log.WriteLine("Nur unter Windows nötig."); return 0; }
        var problems = new List<string>();
        void Step(string what, Action action)
        {
            try { action(); log.WriteLine($"{what}: erledigt"); }
            catch (Exception e)
            {
                problems.Add($"{what}: {e.Message}");
                log.WriteLine($"{what}: FEHLER {e.Message}");
            }
        }
        var sid = new SecurityIdentifier(Sid);
        Step("Dienstkonto", () => log.WriteLine("  " + ApplyAccount(dataDir)));
        Step("Datenverzeichnis", () => DataDir.EnsureProtected(dataDir));
        Step("Ordner des Update-Helfers", () => PrepareHelperDir(UpdateHelperPaths.DefaultRoot, sid));
        Step("Start des Update-Helfers erlauben", () => Exec("sc.exe", "sdset", UpdateHelperPaths.WindowsServiceName, HelperServiceSddl(Sid)));
        Step("Ereignisprotokoll", () =>
        {
            if (!EventLog.SourceExists(ServiceName)) EventLog.CreateEventSource(ServiceName, "Application");
        });
        Step("HTTPS-Zertifikat", () => log.WriteLine("  " + GrantCertificate(dataDir, sid)));
        Step("Sicherungsordner", () => log.WriteLine("  " + GrantBackupFolder(dataDir, sid)));
        // Fehlende Rechte am Zertifikat oder Sicherungsordner meldet die App selbst; ohne Datenverzeichnis läuft nichts.
        // Ein Dienst unter dem falschen Konto erreicht den SQL Server nicht: dann lieber die Installation abbrechen.
        return problems.Any(p => p.StartsWith("Datenverzeichnis", StringComparison.Ordinal) || p.StartsWith("Dienstkonto", StringComparison.Ordinal)) ? 1 : 0;
    }

    /// <summary>
    /// Setzt das Konto des Dienstes nach config.json (Service:Account): ein gruppenverwaltetes Dienstkonto (gMSA) oder das
    /// eingebaute NT SERVICE\ReleaseMaster. Läuft nach jedem Einrichten der Dienste, weil das Setup den Dienst bei einem
    /// Update mit dem eingebauten Konto neu anlegt. Mit gMSA bleibt die Dienst-SID (NT SERVICE\ReleaseMaster) im Token
    /// (SID-Typ «unrestricted»): Alle Rechte, die das Setup dieser SID gibt, gelten unverändert.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static string ApplyAccount(string dataDir)
    {
        var path = AppConfig.PathIn(dataDir);
        // Nur ein Konto aus einer config.json, die vom Setup stammt; der Dienst selbst darf sein Konto nicht wählen.
        var account = File.Exists(path) && AppConfig.IsFromSetup(path) ? ConfigureCommand.ConfiguredServiceAccount(dataDir) : null;
        var current = Microsoft.Win32.Registry.GetValue($@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\{ServiceName}", "ObjectName", null) as string;
        if (account is null)
        {
            // Zurück zum eingebauten Konto nur, wenn vorher ein gMSA eingetragen war; sonst nichts anfassen.
            if (current is not null && !current.Equals(AccountName, StringComparison.OrdinalIgnoreCase))
                Exec("sc.exe", "config", ServiceName, "obj=", AccountName, "password=", "");
            return AccountName;
        }
        SecurityIdentifier sid;
        try { sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier)); }
        catch (IdentityNotMappedException)
        {
            throw new InvalidOperationException($"{account} ist im Active Directory nicht bekannt. gMSA anlegen und auf diesem Server Install-ADServiceAccount ausführen.");
        }
        GrantLogonAsService(sid);
        Exec("sc.exe", "config", ServiceName, "obj=", account, "password=", "");
        Exec("sc.exe", "sidtype", ServiceName, "unrestricted");
        return $"{account} (gMSA), Recht «Als Dienst anmelden» erteilt";
    }

    [SupportedOSPlatform("windows")]
    private static void GrantLogonAsService(SecurityIdentifier sid)
    {
        var attributes = new LsaObjectAttributes { Length = Marshal.SizeOf<LsaObjectAttributes>() };
        var status = LsaOpenPolicy(IntPtr.Zero, ref attributes, PolicyCreateAccount | PolicyLookupNames, out var policy);
        if (status != 0) throw new InvalidOperationException($"Sicherheitsrichtlinie nicht lesbar (LSA {LsaNtStatusToWinError(status)}).");
        try
        {
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            const string right = "SeServiceLogonRight";
            var buffer = Marshal.StringToHGlobalUni(right);
            try
            {
                var rights = new LsaUnicodeString { Length = (ushort)(right.Length * 2), MaximumLength = (ushort)((right.Length + 1) * 2), Buffer = buffer };
                status = LsaAddAccountRights(policy, bytes, [rights], 1);
                if (status != 0) throw new InvalidOperationException($"Recht «Als Dienst anmelden» nicht erteilt (LSA {LsaNtStatusToWinError(status)}).");
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { LsaClose(policy); }
    }

    private const int PolicyCreateAccount = 0x10;
    private const int PolicyLookupNames = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes { public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public uint Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }

    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(IntPtr systemName, ref LsaObjectAttributes attributes, int access, out IntPtr policy);

    [DllImport("advapi32.dll")]
    private static extern uint LsaAddAccountRights(IntPtr policy, byte[] accountSid, LsaUnicodeString[] rights, uint count);

    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr policy);

    [DllImport("advapi32.dll")]
    private static extern int LsaNtStatusToWinError(uint status);

    [SupportedOSPlatform("windows")]
    public static void PrepareHelperDir(string root, SecurityIdentifier sid)
    {
        DataDir.EnsureProtected(root, forService: false);
        var status = UpdateHelperPaths.StatusDir(root);
        Directory.CreateDirectory(status);
        Directory.CreateDirectory(UpdateHelperPaths.WorkDir(root));
        AddRule(new DirectoryInfo(status), sid, FileSystemRights.ReadAndExecute);
    }

    /// <summary>Leserecht auf den privaten Schlüssel des eingetragenen Zertifikats bzw. auf die Zertifikatsdatei.</summary>
    [SupportedOSPlatform("windows")]
    public static string GrantCertificate(string dataDir, SecurityIdentifier sid)
    {
        if (File.Exists(AppConfig.PathIn(dataDir)) && !AppConfig.IsFromSetup(AppConfig.PathIn(dataDir)))
            throw new InvalidOperationException("config.json stammt nicht vom Setup (Besitzer ist nicht Administratoren/System).");
        var https = AppConfig.Read(AppConfig.PathIn(dataDir))?["Https"];
        if ((string?)https?["CertificateThumbprint"] is { Length: > 0 } thumbprint)
        {
            using var cert = ConfigureCommand.FindInStore(thumbprint) ?? throw new InvalidOperationException($"Zertifikat {thumbprint} nicht im Speicher.");
            var file = PrivateKeyFile(cert) ?? throw new InvalidOperationException("Datei des privaten Schlüssels nicht gefunden.");
            AddRule(new FileInfo(file), sid, FileSystemRights.Read);
            return $"Leserecht auf den Schlüssel von {thumbprint}";
        }
        if ((string?)https?["CertificatePath"] is { Length: > 0 } path && File.Exists(path))
        {
            // Liegt die Datei im Datenverzeichnis (selbst ausgestellt), gilt dessen Recht schon.
            if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(dataDir), StringComparison.OrdinalIgnoreCase))
                AddRule(new FileInfo(path), sid, FileSystemRights.Read);
            return $"Leserecht auf {path}";
        }
        return "kein Zertifikat eingetragen";
    }

    /// <summary>Ein lokaler Sicherungsordner braucht Schreibrecht. Freigaben (\\server\…) erreicht der Dienst als Computerkonto.</summary>
    [SupportedOSPlatform("windows")]
    public static string GrantBackupFolder(string dataDir, SecurityIdentifier sid)
    {
        var settings = Data.DbConfig.Load(dataDir);
        if (settings.Kind == Data.DbKind.Sqlite && !File.Exists(settings.SqliteFile)) return "noch keine Datenbank";
        string? folder;
        try
        {
            folder = new Db(settings, pooling: false).Query("SELECT value FROM settings WHERE key='Backup:Folder'", r => r.GetString(0)).FirstOrDefault();
        }
        catch (System.Data.Common.DbException e) { return "Datenbank nicht lesbar: " + e.Message; }
        if (string.IsNullOrWhiteSpace(folder)) return "kein Sicherungsordner eingestellt";
        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
            return $"{folder} ist eine Freigabe: Schreibrecht für das Computerkonto auf der Freigabe nötig";
        if (!Directory.Exists(folder)) return $"{folder} existiert nicht";
        // Der Ordner steht in der Datenbank, die der Dienst schreibt. Das Setup (SYSTEM) vergibt darum kein Recht auf
        // Ordner des Systems oder des Programms: der Dienst könnte sonst sein eigenes Programm ersetzen.
        if (BackupFolderProblem(folder) is { } problem) return $"{folder}: kein Recht vergeben, {problem}";
        AddRule(new DirectoryInfo(folder), sid, FileSystemRights.Modify);
        return $"Schreibrecht auf {folder}";
    }

    public static string? BackupFolderProblem(string folder)
    {
        string full;
        try { full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar; }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return "der Pfad ist ungültig"; }
        if (Path.GetPathRoot(full) == full) return "ein ganzes Laufwerk ist nicht erlaubt";
        string?[] forbidden =
        [
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows),
            UpdateHelperPaths.DefaultRoot,
            // Der Ordner steht in der Datenbank, die der Dienst schreibt: auch keine Profile (Autostart einer Person) und
            // nichts von Windows unter ProgramData (Schlüssel, Startmenü aller Benutzer).
            UsersRoot(),
            Sub(System.Environment.SpecialFolder.CommonApplicationData, "Microsoft"),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonStartMenu),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonStartup),
        ];
        foreach (var f in forbidden)
        {
            if (string.IsNullOrEmpty(f)) continue;
            var root = Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || root.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                return "Ordner des Systems oder des Programms sind als Sicherungsordner nicht erlaubt. Das Recht bei Bedarf von Hand vergeben (icacls)";
        }
        // Auch über einen Verweis (Junction) auf dem Weg dorthin nicht.
        for (var d = new DirectoryInfo(full); d is not null; d = d.Parent)
            if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "der Pfad führt über einen Verweis";
        return null;
    }

    private static string? Sub(System.Environment.SpecialFolder folder, string name) =>
        System.Environment.GetFolderPath(folder) is { Length: > 0 } f ? Path.Combine(f, name) : null;

    /// <summary>Ordner der Benutzerprofile (C:\Users), nur unter Windows.</summary>
    private static string? UsersRoot() => OperatingSystem.IsWindows()
        && Path.GetPathRoot(System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows)) is { Length: > 0 } drive ? Path.Combine(drive, "Users") : null;

    /// <summary>Datei des privaten Schlüssels: CNG unter Crypto\Keys, ältere (CAPI) unter Crypto\RSA\MachineKeys.</summary>
    [SupportedOSPlatform("windows")]
    private static string? PrivateKeyFile(X509Certificate2 cert)
    {
        string? name = null;
        using (var rsa = cert.GetRSAPrivateKey())
            name = rsa switch { RSACng c => c.Key.UniqueName, RSACryptoServiceProvider p => p.CspKeyContainerInfo.UniqueKeyContainerName, _ => null };
        if (name is null)
            using (var ec = cert.GetECDsaPrivateKey())
                name = (ec as ECDsaCng)?.Key.UniqueName;
        if (name is null) return null;
        var crypto = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Crypto");
        return new[] { Path.Combine(crypto, "Keys", name), Path.Combine(crypto, "RSA", "MachineKeys", name) }.FirstOrDefault(File.Exists);
    }

    [SupportedOSPlatform("windows")]
    private static void AddRule(FileSystemInfo target, SecurityIdentifier sid, FileSystemRights rights)
    {
        if (target is DirectoryInfo d)
        {
            var acl = d.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            d.SetAccessControl(acl);
        }
        else if (target is FileInfo f)
        {
            var acl = f.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(sid, rights, AccessControlType.Allow));
            f.SetAccessControl(acl);
        }
    }

    private static void Exec(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{file} liess sich nicht starten.");
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{file} meldet {p.ExitCode}: {output.Trim()}");
    }
}
