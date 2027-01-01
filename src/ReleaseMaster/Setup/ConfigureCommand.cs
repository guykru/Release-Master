using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReleaseMaster.Setup;

public static class AppConfig
{
    public const string FileName = "config.json";
    /// <summary>
    /// Von der App geschriebene Abschnitte (Auth, General beim Wiederherstellen). config.json selbst kann der Dienst
    /// unter Windows nur lesen, weil dort auch Update-Schlüssel und Zertifikat stehen.
    /// </summary>
    public const string OverlayName = "config.app.json";
    public static readonly string[] OverlaySections = ["Auth", "General"];

    public static string PathIn(string dataDir) => Path.Combine(dataDir, FileName);
    public static string OverlayIn(string dataDir) => Path.Combine(dataDir, OverlayName);

    /// <summary>
    /// Lädt config.json über appsettings.json, aber unter den Umgebungsvariablen ohne Präfix und der Befehlszeile:
    /// Die Datei ist der vom Setup geschriebene Startwert, ein Betreiber kann einzelne Werte gezielt übersteuern.
    /// Ein Abschnitt aus config.app.json ersetzt denselben Abschnitt aus config.json ganz.
    /// </summary>
    public static void AddTo(IConfigurationBuilder builder, string path)
    {
        var merged = ReadMerged(Path.GetDirectoryName(path)!, Path.GetFileName(path));
        var source = new Microsoft.Extensions.Configuration.Json.JsonStreamConfigurationSource
        {
            Stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(merged.ToJsonString())),
        };
        var index = builder.Sources.ToList().FindIndex(s =>
            s is Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationSource { Prefix: null or "" });
        builder.Sources.Insert(index < 0 ? builder.Sources.Count : index, source);
    }

    /// <summary>config.json mit den Abschnitten aus config.app.json. Fehlt eine Datei, gilt sie als leer.</summary>
    public static JsonObject ReadMerged(string dataDir, string fileName = FileName)
    {
        var root = Read(Path.Combine(dataDir, fileName)) ?? new JsonObject();
        if (Read(OverlayIn(dataDir)) is { } overlay)
            foreach (var name in OverlaySections)
                if (overlay[name] is JsonObject section) root[name] = section.DeepClone();
        return root;
    }

    public static JsonObject? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) as JsonObject
                ?? throw new InvalidDataException($"{path} enthält kein JSON-Objekt.");
        }
        catch (JsonException e) { throw new InvalidDataException($"{path} ist kein gültiges JSON: {e.Message}", e); }
    }

    /// <summary>Schreibt eine Datei vollständig daneben und ersetzt sie dann, damit nie eine halbe Datei liegt.</summary>
    public static void Write(string path, JsonObject root)
    {
        var tmp = path + ".tmp";
        DataDir.WriteNew(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// Ob config.json vom Setup stammt: Besitzer Administratoren/System bzw. root. Fehlt die Datei, könnte der Dienst
    /// sie selbst anlegen; der Update-Helfer übernimmt Schlüssel und Zertifikat deshalb nur aus einer solchen Datei.
    /// </summary>
    public static bool IsFromSetup(string path)
    {
        var f = new FileInfo(path);
        if (!f.Exists || f.LinkTarget is not null) return false;
        if (OperatingSystem.IsWindows())
        {
            var owner = f.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier)) as System.Security.Principal.SecurityIdentifier;
            return owner is not null && (owner.IsWellKnown(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid)
                || owner.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid));
        }
        if (!OperatingSystem.IsMacOS()) return true;
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/stat", ["-f", "%u", path]) { RedirectStandardOutput = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var uid = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return p.ExitCode == 0 && uid == "0";
    }

    internal static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
}

/// <summary>
/// <c>ReleaseMaster configure --mode Server --port 443 …</c> schreibt die Startkonfiguration. Das Setup ruft den
/// Befehl bei jeder Installation auf; nur übergebene Werte werden geändert, ein Update ohne Angaben ändert nichts.
/// </summary>
public static class ConfigureCommand
{
    public const int DesktopPort = 5080;
    public const int ServerPort = 443;

    public static int Run(string[] args, string dataDir)
    {
        try
        {
            if (args is ["--rollback"])
            {
                if (Rollback(dataDir)) ApplyFirewall(dataDir);
                Log(dataDir, "Einrichtung nach abgebrochener Installation zurückgesetzt.");
                return 0;
            }
            DataDir.EnsureProtected(dataDir);
            // Die Firewallregel nur anfassen, wenn sich etwas geändert hat; so bleiben Anpassungen des Betriebs erhalten.
            var options = SetupOptions.Parse(args);
            if (Apply(options, dataDir, ThumbprintExists, MachineFqdn(), PortFree)) ApplyFirewall(dataDir);
            // Neue Angaben zur Datenbank gleich prüfen: Das Setup läuft als SYSTEM und erreicht den SQL Server unter Windows
            // mit demselben Computerkonto wie später der Dienst. Scheitert die Prüfung, wird die Einrichtung zurückgesetzt.
            if (options.HasDb || options.ServiceAccount is not null) CheckDatabase(dataDir);
            // Neu geschriebene Dateien (config.json, Zertifikat) erhalten die Rechte für das Dienstkonto.
            DataDir.EnsureProtected(dataDir);
            Log(dataDir, $"Konfiguration gespeichert: {AppConfig.PathIn(dataDir)}");
            return 0;
        }
        catch (Exception e)
        {
            // Das Setup zeigt nur einen allgemeinen Fehler; der Grund steht in setup.log im Datenverzeichnis.
            var reason = e is SetupException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            Log(dataDir, "Einrichtung fehlgeschlagen: " + reason, error: true);
            return 1;
        }
    }

    private static void CheckDatabase(string dataDir)
    {
        List<Data.DbCheckStep> steps;
        try
        {
            var settings = Data.DbConfig.Load(dataDir);
            if (settings.Kind != Data.DbKind.SqlServer) return;
            // Mit eigenem Dienstkonto meldet sich der Dienst als gMSA an; das Setup (SYSTEM) kann das nicht nachstellen und
            // prüft darum nur Name und Port. Die Anmeldung prüft der Dienst beim Start (Ereignisprotokoll, /api/health).
            var gmsa = ConfiguredServiceAccount(dataDir) is not null && settings.Auth == "Windows" && settings.ConnectionString.Length == 0;
            steps = Data.DbCheck.Run(settings, networkOnly: gmsa);
        }
        catch (Exception e) when (e is not SetupException)
        {
            Rollback(dataDir);
            throw new SetupException($"SQL Server nicht nutzbar: {e.Message}");
        }
        foreach (var s in steps) Log(dataDir, $"Datenbank, {s.Name}: {(s.Ok ? s.Warning ? "Hinweis" : "ok" : "FEHLER")} {s.Detail} {s.Hint}".TrimEnd());
        if (steps.LastOrDefault() is { Ok: false } failed)
        {
            Rollback(dataDir);
            throw new SetupException($"SQL Server nicht nutzbar ({failed.Name}): {failed.Detail} {failed.Hint}".TrimEnd());
        }
    }

    /// <summary>Eigenes Dienstkonto (gMSA) aus config.json, null für das eingebaute Konto.</summary>
    public static string? ConfiguredServiceAccount(string dataDir) =>
        (string?)AppConfig.Read(AppConfig.PathIn(dataDir))?["Service"]?["Account"] is { Length: > 0 } a && SetupOptions.IsGmsa(a) ? a : null;

    /// <summary>Prüft, ob sich der Port exklusiv belegen lässt, so wie es der Dienst später tut.</summary>
    public static bool PortFree(int port)
    {
        foreach (var address in new[] { IPAddress.Any, IPAddress.Loopback })
        {
            try
            {
                using var l = new System.Net.Sockets.TcpListener(address, port) { ExclusiveAddressUse = OperatingSystem.IsWindows() };
                l.Start();
                l.Stop();
            }
            catch (System.Net.Sockets.SocketException) { return false; }
        }
        return true;
    }

    private static void ApplyFirewall(string dataDir)
    {
        var path = AppConfig.PathIn(dataDir);
        if (!File.Exists(path)) { Firewall.Apply(false, 0); return; }
        var server = JsonNode.Parse(File.ReadAllText(path), documentOptions: AppConfig.ReadOptions)?["Server"];
        var port = int.TryParse(server?["Port"]?.ToString(), out var p) ? p : ServerPort;
        Firewall.Apply(server?["Mode"]?.ToString() == "Server", port);
    }

    /// <summary>
    /// Stellt den Stand vor dem letzten Schreiben wieder her. Das Setup ruft das auf, wenn die Installation
    /// nach der Einrichtung scheitert (z. B. weil der Port belegt ist). Gibt zurück, ob etwas zurückgesetzt wurde.
    /// </summary>
    public static bool Rollback(string dataDir)
    {
        var path = AppConfig.PathIn(dataDir);
        var restored = false;
        var overlay = AppConfig.OverlayIn(dataDir);
        if (File.Exists(overlay + ".bak")) { File.Move(overlay + ".bak", overlay, overwrite: true); restored = true; }
        // Nur eine Sicherungskopie des Setups zurückholen. Eine vom Dienst untergeschobene Datei würde sonst zu config.json
        // und beim nächsten Setup als «vom Setup» gelten (Update-Schlüssel).
        if (File.Exists(path + ".bak") && !AppConfig.IsFromSetup(path + ".bak")) File.Delete(path + ".bak");
        if (File.Exists(path + ".bak")) { File.Move(path + ".bak", path, overwrite: true); DataDir.ProtectSetupFile(path); restored = true; }
        // Auch der Merker «config.json gab es vorher nicht» zählt nur vom Setup: Sonst liesse der Dienst damit die
        // Konfiguration löschen.
        else if (File.Exists(path + ".new") && AppConfig.IsFromSetup(path + ".new")) { File.Delete(path); restored = true; }
        File.Delete(path + ".new");
        return restored;
    }

    /// <summary>Schreibt config.json. Gibt zurück, ob die Datei geändert wurde.</summary>
    public static bool Apply(SetupOptions o, string dataDir, Func<string, bool> thumbprintExists, string machineFqdn,
        Func<int, bool>? portFree = null)
    {
        var path = AppConfig.PathIn(dataDir);
        // Sicherung eines früheren, erfolgreichen Laufs ist überholt.
        var overlay = AppConfig.OverlayIn(dataDir);
        File.Delete(path + ".bak");
        File.Delete(path + ".new");
        File.Delete(overlay + ".bak");
        var exists = File.Exists(path);
        if (exists && o == new SetupOptions()) return false;

        // Was die App beim Wiederherstellen geschrieben hat, geht in config.json auf: Das Setup sieht und ändert den
        // geltenden Stand, und danach gilt wieder nur config.json.
        var root = exists ? AppConfig.ReadMerged(dataDir) : Defaults();
        var server = Section(root, "Server");
        var https = Section(root, "Https");
        var auth = Section(root, "Auth");

        var oldPort = exists ? (int?)server["Port"] : null;
        var modeChanged = o.Mode is not null && o.Mode != (string?)server["Mode"];
        if (o.Mode is not null) server["Mode"] = o.Mode;
        var isServer = (string?)server["Mode"] == "Server";
        if (o.Port is not null) server["Port"] = o.Port;
        else if (modeChanged) server["Port"] = isServer ? ServerPort : DesktopPort;
        if (o.HostName is not null) server["HostName"] = o.HostName;
        var newPort = (int)server["Port"]!;
        // Ein belegter Port (z. B. durch IIS) liesse den Dienst später ohne klaren Grund scheitern.
        if (newPort != oldPort && portFree is not null && !portFree(newPort))
            throw new SetupException($"Port {newPort} ist bereits von einem anderen Programm belegt. Bitte einen freien Port angeben.");

        if (o.HasDb) ApplyDatabase(o, Section(root, Data.DbSettings.Section), dataDir);
        // Das Konto setzt «dienstkonto» (vom Setup nach jedem Einrichten der Dienste aufgerufen, auch bei Updates).
        if (o.ServiceAccount == SetupOptions.DefaultServiceAccount) Section(root, "Service").Remove("Account");
        else if (o.ServiceAccount is not null) Section(root, "Service")["Account"] = o.ServiceAccount;

        if (o.AuthMode is not null) auth["Mode"] = o.AuthMode;
        if (o.AdminGroup is not null) auth["AdminGroup"] = o.AdminGroup;
        if (o.InitialAdmin is not null) auth["InitialAdmin"] = o.InitialAdmin;

        if (o.CertThumbprint is not null)
        {
            if (!thumbprintExists(o.CertThumbprint))
                throw new SetupException($"Zertifikat {o.CertThumbprint} wurde im Speicher «Lokaler Computer\\Eigene Zertifikate» nicht gefunden oder hat keinen privaten Schlüssel.");
            https["CertificateThumbprint"] = o.CertThumbprint;
            https.Remove("CertificatePath");
            https.Remove("CertificatePassword");
        }
        else if (o.CertPath is not null)
        {
            if (!File.Exists(o.CertPath)) throw new SetupException($"Zertifikatsdatei {o.CertPath} wurde nicht gefunden.");
            https["CertificatePath"] = o.CertPath;
            https["CertificatePassword"] = o.CertPassword ?? "";
            https.Remove("CertificateThumbprint");
        }

        var authMode = (string?)auth["Mode"];
        if (isServer && authMode == "Windows" && string.IsNullOrEmpty((string?)auth["AdminGroup"]))
            throw new SetupException("Bei Anmeldeart «Windows» auf einem Server muss eine Administratorgruppe angegeben werden.");
        if (o.AuthMode is not null && authMode == "Oidc" && string.IsNullOrEmpty((string?)auth["InitialAdmin"]))
            throw new SetupException("Bei Anmeldung über ein Firmenkonto (OIDC) muss der erste Administrator angegeben werden (--initial-admin, Anmeldename wie im Firmenkonto).");

        var shortName = machineFqdn.Split('.')[0];
        var hostName = (string?)server["HostName"];
        string[] hosts = isServer
            ? [.. new[] { hostName ?? "", hostName?.Split('.')[0] ?? "", machineFqdn, shortName, "localhost", "127.0.0.1", "[::1]" }
                .Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)]
            : ["localhost", "127.0.0.1", "[::1]"];
        root["AllowedHosts"] = string.Join(';', hosts);

        if (isServer && https["CertificateThumbprint"] is null && https["CertificatePath"] is null)
        {
            var (certPath, password) = SelfSignedCert.Create(dataDir, hosts.Where(h => !h.Contains('[') && h != "127.0.0.1"));
            https["CertificatePath"] = certPath;
            https["CertificatePassword"] = password;
        }

        // Der Dienst darf die Rückfallkopie lesen, aber nicht ändern: Beim Zurückrollen wird sie wieder zu config.json.
        if (exists) { DataDir.WriteNew(path + ".bak", File.ReadAllBytes(path)); DataDir.ProtectSetupFile(path + ".bak"); }
        else { DataDir.WriteNew(path + ".new", ""); DataDir.ProtectSetupFile(path + ".new"); }
        AppConfig.Write(path, root);
        if (File.Exists(overlay)) File.Move(overlay, overlay + ".bak", overwrite: true);
        return true;
    }

    /// <summary>
    /// Abschnitt Database. Das Passwort eines SQL-Logins steht nur verschlüsselt in der Datei (Schlüsselbund im
    /// Datenverzeichnis, unter Windows mit DPAPI des Computers geschützt).
    /// </summary>
    private static void ApplyDatabase(SetupOptions o, JsonObject db, string dataDir)
    {
        if (o.Db is not null) db["Provider"] = o.Db;
        if ((string?)db["Provider"] != "SqlServer")
        {
            // Zurück auf lokal: Angaben zum SQL Server bleiben stehen, gelten aber nicht.
            db["Provider"] = "Sqlite";
            return;
        }
        if (o.DbServer is not null) db["Server"] = o.DbServer;
        if (o.DbName is not null) db["Name"] = o.DbName;
        if (o.DbAuth is not null) db["Auth"] = o.DbAuth;
        if (o.DbEncrypt is not null) db["Encrypt"] = o.DbEncrypt;
        if (o.DbTrustCert is not null) db["TrustServerCertificate"] = o.DbTrustCert.Value;
        if ((string?)db["Auth"] == "Sql")
        {
            if (o.DbUser is not null) db["User"] = o.DbUser;
            if (o.DbPassword is not null)
            {
                db["PasswordProtected"] = Data.DbConfig.Protector(dataDir).Protect(o.DbPassword);
                db.Remove("Password");
            }
        }
        else
        {
            // Windows-Anmeldung: kein Passwort aufbewahren.
            db.Remove("User");
            db.Remove("Password");
            db.Remove("PasswordProtected");
        }
        if (string.IsNullOrEmpty((string?)db["Server"]))
            throw new SetupException("Für SQL Server fehlt der Server (--db-server, z. B. sqlhost.bank.local).");
        if (string.IsNullOrEmpty((string?)db["Name"])) db["Name"] = "ReleaseMaster";
        if (string.IsNullOrEmpty((string?)db["Auth"])) db["Auth"] = "Windows";
        if (string.IsNullOrEmpty((string?)db["Encrypt"])) db["Encrypt"] = "Mandatory";
        if ((string?)db["Auth"] == "Sql" && (string.IsNullOrEmpty((string?)db["User"]) || db["PasswordProtected"] is null && db["Password"] is null))
            throw new SetupException("Für die Anmeldung mit SQL-Login fehlen Benutzer (--db-user) oder Passwort (--db-password).");
    }

    private static void Log(string dataDir, string message, bool error = false)
    {
        (error ? Console.Error : Console.Out).WriteLine(message);
        try
        {
            // Neu schreiben statt anhängen: Auch der Dienst kann im Datenverzeichnis Dateien anlegen, etwa einen Verweis.
            var log = Path.Combine(dataDir, "setup.log");
            var before = File.Exists(log) && new FileInfo(log).LinkTarget is null ? File.ReadAllText(log) : "";
            if (before.Length > 256 * 1024) before = before[^(128 * 1024)..];
            DataDir.WriteNew(log, before + $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static JsonObject Defaults() => new()
    {
        ["Server"] = new JsonObject { ["Mode"] = "Desktop", ["Port"] = DesktopPort },
        ["Https"] = new JsonObject(),
        // Ohne Angabe gilt die Vorgabe der App: eigene Benutzer mit Ersteinrichtung im Browser.
        ["Auth"] = new JsonObject(),
    };

    private static JsonObject Section(JsonObject root, string name)
    {
        if (root[name] is JsonObject o) return o;
        var created = new JsonObject();
        root[name] = created;
        return created;
    }

    private static bool ThumbprintExists(string thumbprint) => OperatingSystem.IsWindows() && FindInStore(thumbprint) is { HasPrivateKey: true };

    [SupportedOSPlatform("windows")]
    public static X509Certificate2? FindInStore(string thumbprint)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false).FirstOrDefault();
    }

    private static string MachineFqdn()
    {
        try { return Dns.GetHostEntry("").HostName; }
        catch (System.Net.Sockets.SocketException) { return Environment.MachineName; }
    }
}
