using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReleaseMaster.Setup;

public static class AppConfig
{
    public const string FileName = "config.json";
    public static string PathIn(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>
    /// Lädt config.json über appsettings.json, aber unter den Umgebungsvariablen ohne Präfix und der Befehlszeile:
    /// Die Datei ist der vom Setup geschriebene Startwert, ein Betreiber kann einzelne Werte gezielt übersteuern.
    /// </summary>
    public static void AddTo(IConfigurationBuilder builder, string path)
    {
        var source = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource { Path = path, Optional = true };
        source.ResolveFileProvider();
        var index = builder.Sources.ToList().FindIndex(s =>
            s is Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationSource { Prefix: null or "" });
        builder.Sources.Insert(index < 0 ? builder.Sources.Count : index, source);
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
            if (Apply(SetupOptions.Parse(args), dataDir, ThumbprintExists, MachineFqdn(), PortFree)) ApplyFirewall(dataDir);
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
        if (File.Exists(path + ".bak")) { File.Move(path + ".bak", path, overwrite: true); restored = true; }
        else if (File.Exists(path + ".new")) { File.Delete(path); restored = true; }
        File.Delete(path + ".new");
        return restored;
    }

    /// <summary>Schreibt config.json. Gibt zurück, ob die Datei geändert wurde.</summary>
    public static bool Apply(SetupOptions o, string dataDir, Func<string, bool> thumbprintExists, string machineFqdn,
        Func<int, bool>? portFree = null)
    {
        var path = AppConfig.PathIn(dataDir);
        // Sicherung eines früheren, erfolgreichen Laufs ist überholt.
        File.Delete(path + ".bak");
        File.Delete(path + ".new");
        var exists = File.Exists(path);
        if (exists && o == new SetupOptions()) return false;

        var root = exists ? JsonNode.Parse(File.ReadAllText(path), documentOptions: AppConfig.ReadOptions)!.AsObject() : Defaults();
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

        if (exists) File.Copy(path, path + ".bak", overwrite: true);
        else File.WriteAllText(path + ".new", "");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
        return true;
    }

    private static void Log(string dataDir, string message, bool error = false)
    {
        (error ? Console.Error : Console.Out).WriteLine(message);
        try { File.AppendAllText(Path.Combine(dataDir, "setup.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"); }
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
