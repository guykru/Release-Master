using System.Text.RegularExpressions;

namespace ReleaseMaster.Setup;

/// <summary>Fehler in den Angaben zur Einrichtung. Die Meldung wird dem Administrator angezeigt.</summary>
public sealed class SetupException(string message) : Exception(message);

/// <summary>Angaben aus dem Setup. Was null ist, wurde nicht angegeben und bleibt in der Konfiguration unverändert.</summary>
public sealed record SetupOptions(
    string? Mode = null, int? Port = null, string? HostName = null,
    string? CertThumbprint = null, string? CertPath = null, string? CertPassword = null,
    string? AuthMode = null, string? AdminGroup = null, string? InitialAdmin = null,
    string? Db = null, string? DbServer = null, string? DbName = null, string? DbAuth = null,
    string? DbUser = null, string? DbPassword = null, string? DbEncrypt = null, bool? DbTrustCert = null,
    string? ServiceAccount = null)
{
    /// <summary>Ob eine Angabe zur Datenbank dabei ist.</summary>
    public bool HasDb => Db is not null || DbServer is not null || DbName is not null || DbAuth is not null
        || DbUser is not null || DbPassword is not null || DbEncrypt is not null || DbTrustCert is not null;

    public static readonly string[] Modes = ["Desktop", "Server"];
    public static readonly string[] AuthModes = ["Windows", "Oidc", "Local"];

    public static SetupOptions Parse(string[] args)
    {
        var o = new SetupOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (i + 1 >= args.Length) throw new SetupException($"Für {key} fehlt ein Wert.");
            var value = args[++i].Trim();
            if (value.Length == 0) continue; // Leere MSI-Eigenschaft heisst: nicht angegeben.
            o = key switch
            {
                "--mode" => o with { Mode = OneOf(value, Modes, "Modus") },
                "--port" => o with { Port = ParsePort(value) },
                "--host" => o with { HostName = ParseHostName(value) },
                "--cert-thumbprint" => o with { CertThumbprint = NormalizeThumbprint(value) },
                "--cert-path" => o with { CertPath = value },
                "--cert-password" => o with { CertPassword = value },
                "--auth" => o with { AuthMode = OneOf(value, AuthModes, "Anmeldeart") },
                "--admin-group" => o with { AdminGroup = value },
                "--initial-admin" => o with { InitialAdmin = value },
                "--db" => o with { Db = OneOf(value, Data.DbSettings.Providers, "Datenbank") },
                "--db-server" => o with { DbServer = Data.DbSettings.ValidServer(value) ? value
                    : throw new SetupException($"SQL Server «{value}» ist ungültig. Erwartet: DNS-Name, optional mit \\Instanz und ,Port (z. B. sqlhost.bank.local oder sqlhost\\RELEASE,1433).") },
                "--db-name" => o with { DbName = Data.DbSettings.ValidDatabase(value) ? value
                    : throw new SetupException($"Datenbankname «{value}» ist ungültig. Erlaubt: Buchstaben, Ziffern, _ und -.") },
                "--db-auth" => o with { DbAuth = OneOf(value, Data.DbSettings.AuthModes, "Anmeldung an SQL Server") },
                "--db-user" => o with { DbUser = value },
                "--db-password" => o with { DbPassword = value },
                "--db-encrypt" => o with { DbEncrypt = OneOf(value, Data.DbSettings.EncryptModes, "Verschlüsselung") },
                "--db-trust-cert" => o with { DbTrustCert = bool.TryParse(value, out var trust) ? trust
                    : throw new SetupException($"--db-trust-cert «{value}»: erwartet true oder false.") },
                "--service-account" => o with { ServiceAccount = ParseServiceAccount(value) },
                _ => throw new SetupException($"Unbekannte Angabe: {key}"),
            };
        }
        return o;
    }

    /// <summary>Konto des Dienstes, wenn nicht das eingebaute NT SERVICE\ReleaseMaster.</summary>
    public const string DefaultServiceAccount = @"NT SERVICE\ReleaseMaster";

    // Gruppenverwaltetes Dienstkonto (gMSA): DOMÄNE\name$ (sAMAccountName höchstens 15 Zeichen plus $).
    private static readonly Regex Gmsa = new(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\\[A-Za-z0-9][A-Za-z0-9_.-]{0,14}\$$");

    public static bool IsGmsa(string account) => Gmsa.IsMatch(account);

    /// <summary>gMSA in der Form DOMÄNE\name$, oder «Standard» bzw. NT SERVICE\ReleaseMaster für das eingebaute Konto.</summary>
    private static string ParseServiceAccount(string value)
    {
        if (value.Equals("Standard", StringComparison.OrdinalIgnoreCase) || value.Equals(DefaultServiceAccount, StringComparison.OrdinalIgnoreCase))
            return DefaultServiceAccount;
        return IsGmsa(value) ? value
            : throw new SetupException($"Dienstkonto «{value}» ist ungültig. Erwartet: gruppenverwaltetes Dienstkonto als DOMÄNE\\name$ (z. B. BANK\\svc-relmaster$) oder «Standard».");
    }

    private static string OneOf(string value, string[] allowed, string what) =>
        allowed.FirstOrDefault(a => a.Equals(value, StringComparison.OrdinalIgnoreCase))
        ?? throw new SetupException($"{what} «{value}» ist ungültig. Erlaubt: {string.Join(", ", allowed)}.");

    // DNS-Name: Labels aus Buchstaben, Ziffern und Bindestrich, durch Punkte getrennt. Kein «*», kein «;», keine URL.
    private static readonly Regex DnsName = new(@"^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$");

    private static string ParseHostName(string value) =>
        DnsName.IsMatch(value) ? value : throw new SetupException($"Adresse «{value}» ist kein gültiger DNS-Name, z. B. releases.bank.local (ohne https:// und Port).");

    private static int ParsePort(string value) =>
        int.TryParse(value, out var p) && p is >= 1 and <= 65535
            ? p
            : throw new SetupException($"Port «{value}» ist ungültig. Erlaubt ist eine Zahl von 1 bis 65535.");

    /// <summary>Aus der Zertifikatskonsole kopierte Werte enthalten Leerzeichen und oft ein unsichtbares Steuerzeichen.</summary>
    private static string NormalizeThumbprint(string value)
    {
        var hex = Regex.Replace(value, "[^0-9A-Fa-f]", "").ToUpperInvariant();
        return hex.Length == 40 ? hex : throw new SetupException($"Fingerabdruck «{value}» ist ungültig. Erwartet werden 40 Hex-Zeichen.");
    }
}
