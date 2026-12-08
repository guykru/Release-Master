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
            DataDir.EnsureProtected(dataDir);
            Apply(SetupOptions.Parse(args), dataDir, ThumbprintExists, MachineFqdn());
            var cfg = JsonNode.Parse(File.ReadAllText(AppConfig.PathIn(dataDir)))!;
            Firewall.Apply((string?)cfg["Server"]?["Mode"] == "Server", (int?)cfg["Server"]?["Port"] ?? ServerPort);
            Log(dataDir, $"Konfiguration gespeichert: {AppConfig.PathIn(dataDir)}");
            return 0;
        }
        catch (SetupException e)
        {
            // Das Setup zeigt nur einen allgemeinen Fehler; der Grund steht in setup.log im Datenverzeichnis.
            Log(dataDir, "Einrichtung fehlgeschlagen: " + e.Message, error: true);
            return 1;
        }
    }

    public static void Apply(SetupOptions o, string dataDir, Func<string, bool> thumbprintExists, string machineFqdn)
    {
        var path = AppConfig.PathIn(dataDir);
        var exists = File.Exists(path);
        if (exists && o == new SetupOptions()) return;

        var root = exists ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : Defaults();
        var server = Section(root, "Server");
        var https = Section(root, "Https");
        var auth = Section(root, "Auth");

        var modeChanged = o.Mode is not null && o.Mode != (string?)server["Mode"];
        if (o.Mode is not null) server["Mode"] = o.Mode;
        var isServer = (string?)server["Mode"] == "Server";
        if (o.Port is not null) server["Port"] = o.Port;
        else if (modeChanged) server["Port"] = isServer ? ServerPort : DesktopPort;
        if (o.HostName is not null) server["HostName"] = o.HostName;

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
        if (authMode == "Local" && string.IsNullOrEmpty((string?)auth["InitialAdmin"]))
            throw new SetupException("Bei Anmeldeart «Local» muss ein erster Administrator angegeben werden.");
        if (isServer && authMode == "Windows" && string.IsNullOrEmpty((string?)auth["AdminGroup"]))
            throw new SetupException("Bei Anmeldeart «Windows» auf einem Server muss eine Administratorgruppe angegeben werden.");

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

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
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
        ["Auth"] = new JsonObject { ["Mode"] = "Windows" },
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
