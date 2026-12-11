using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace ReleaseMaster.Data;

/// <summary>
/// Wo die Daten liegen. Abschnitt <c>Database</c> in config.json, geschrieben vom Setup (<c>configure --db …</c>):
/// <code>
/// "Database": { "Provider": "SqlServer", "Server": "sqlhost.bank.local", "Name": "ReleaseMaster",
///               "Auth": "Windows", "Encrypt": "Mandatory" }
/// </code>
/// Ohne Abschnitt gilt SQLite im Datenverzeichnis. Das Passwort eines SQL-Logins steht nur verschlüsselt in der Datei
/// (<c>PasswordProtected</c>) oder kommt aus einer Secret-Datei (<c>Database__Password_FILE</c>).
/// </summary>
public sealed record DbSettings
{
    public const string Section = "Database";
    public const string SqliteFileName = "releasemaster.db";
    public static readonly string[] Providers = ["Sqlite", "SqlServer"];
    public static readonly string[] AuthModes = ["Windows", "Sql"];
    public static readonly string[] EncryptModes = ["Mandatory", "Strict"];

    public DbKind Kind { get; init; } = DbKind.Sqlite;
    /// <summary>SQLite: Pfad der Datei.</summary>
    public string SqliteFile { get; init; } = "";
    /// <summary>SQL Server: DNS-Name, optional mit Instanz und Port (sqlhost\INSTANZ,1433).</summary>
    public string Server { get; init; } = "";
    public string Database { get; init; } = "ReleaseMaster";
    /// <summary>Windows (Dienstkonto bzw. Computerkonto über Kerberos) oder Sql (Benutzer und Passwort).</summary>
    public string Auth { get; init; } = "Windows";
    public string User { get; init; } = "";
    public string Password { get; init; } = "";
    /// <summary>Mandatory: verschlüsselt, Zertifikat wird geprüft. Strict: TDS 8 (SQL Server 2022, Azure SQL).</summary>
    public string Encrypt { get; init; } = "Mandatory";
    /// <summary>Zertifikat nicht prüfen. Nur für Tests; die Gesundheitsprüfung warnt dauerhaft.</summary>
    public bool TrustServerCertificate { get; init; }
    /// <summary>Name im Zertifikat, falls er vom Servernamen abweicht (z. B. Verbindung über einen Alias).</summary>
    public string HostNameInCertificate { get; init; } = "";
    /// <summary>Vollständige Verbindungszeichenfolge für Sonderfälle (übersteuert die Einzelangaben).</summary>
    public string ConnectionString { get; init; } = "";

    public static DbSettings Sqlite(string file) => new() { Kind = DbKind.Sqlite, SqliteFile = file };

    /// <summary>Liest den Abschnitt Database. <paramref name="unprotect"/> entschlüsselt PasswordProtected.</summary>
    public static DbSettings From(IConfiguration config, string dataDir, Func<string, string>? unprotect = null)
    {
        var s = config.GetSection(Section);
        var provider = s["Provider"] is { Length: > 0 } p ? p : "Sqlite";
        if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
            return Sqlite(Path.Combine(dataDir, SqliteFileName));
        if (!provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Database:Provider «{provider}» ist unbekannt. Erlaubt: {string.Join(", ", Providers)}.");
        var password = s["Password"] is { Length: > 0 } plain ? plain
            : s["PasswordProtected"] is { Length: > 0 } enc && unprotect is not null ? unprotect(enc) : "";
        var settings = new DbSettings
        {
            Kind = DbKind.SqlServer,
            Server = s["Server"] ?? "",
            Database = s["Name"] is { Length: > 0 } n ? n : "ReleaseMaster",
            Auth = s["Auth"] is { Length: > 0 } a ? a : "Windows",
            User = s["User"] ?? "",
            Password = password,
            Encrypt = s["Encrypt"] is { Length: > 0 } e ? e : "Mandatory",
            TrustServerCertificate = bool.TryParse(s["TrustServerCertificate"], out var t) && t,
            HostNameInCertificate = s["HostNameInCertificate"] ?? "",
            ConnectionString = s["ConnectionString"] ?? "",
        };
        settings.Validate();
        return settings;
    }

    /// <summary>Prüft die Angaben und nennt in Klartext, was fehlt.</summary>
    public void Validate()
    {
        if (Kind != DbKind.SqlServer || ConnectionString.Length > 0) return;
        if (!ValidServer(Server)) throw new InvalidOperationException($"SQL Server «{Server}» ist ungültig. Erwartet: DNS-Name, optional mit \\Instanz und ,Port (z. B. sqlhost.bank.local oder sqlhost\\RELEASE,1433).");
        if (!ValidDatabase(Database)) throw new InvalidOperationException($"Datenbankname «{Database}» ist ungültig. Erlaubt: Buchstaben, Ziffern, _ und -, höchstens 100 Zeichen.");
        if (!AuthModes.Contains(Auth)) throw new InvalidOperationException($"Anmeldung «{Auth}» ist unbekannt. Erlaubt: {string.Join(", ", AuthModes)}.");
        if (!EncryptModes.Contains(Encrypt)) throw new InvalidOperationException($"Verschlüsselung «{Encrypt}» ist unbekannt. Erlaubt: {string.Join(", ", EncryptModes)}.");
        if (Auth == "Sql" && (User.Length == 0 || Password.Length == 0))
            throw new InvalidOperationException("Für die Anmeldung mit SQL-Login fehlen Benutzer oder Passwort.");
    }

    private static readonly Regex ServerPattern = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]{0,252})(\\[A-Za-z0-9_$-]{1,16})?(,[0-9]{1,5})?$");
    private static readonly Regex DatabasePattern = new(@"^[A-Za-z0-9_][A-Za-z0-9_-]{0,99}$");

    public static bool ValidServer(string server) => ServerPattern.IsMatch(server) || server is "localhost" or "(local)" || server.StartsWith("tcp:", StringComparison.Ordinal) && ServerPattern.IsMatch(server[4..]);
    public static bool ValidDatabase(string name) => DatabasePattern.IsMatch(name);

    /// <summary>Verbindungszeichenfolge für SQL Server.</summary>
    public string SqlServerConnectionString(bool pooling = true)
    {
        if (ConnectionString.Length > 0) return ConnectionString;
        var b = new SqlConnectionStringBuilder
        {
            DataSource = Server,
            InitialCatalog = Database,
            ApplicationName = "Release Master",
            ConnectTimeout = 15,
            Pooling = pooling,
            Encrypt = Encrypt == "Strict" ? SqlConnectionEncryptOption.Strict : SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = TrustServerCertificate,
            MultipleActiveResultSets = false,
        };
        if (HostNameInCertificate.Length > 0) b.HostNameInCertificate = HostNameInCertificate;
        if (Auth == "Sql") { b.UserID = User; b.Password = Password; }
        else b.IntegratedSecurity = true;
        return b.ConnectionString;
    }

    /// <summary>Für Anzeige und Protokoll, ohne Passwort.</summary>
    public string Describe() => Kind == DbKind.Sqlite
        ? $"SQLite ({SqliteFile})"
        : ConnectionString.Length > 0 ? "SQL Server (eigene Verbindungszeichenfolge)"
        : $"SQL Server {Server}, Datenbank {Database}, Anmeldung {(Auth == "Sql" ? "SQL-Login " + User : "Windows")}, "
          + (TrustServerCertificate ? "Zertifikat NICHT geprüft" : Encrypt == "Strict" ? "verschlüsselt (streng)" : "verschlüsselt");
}
