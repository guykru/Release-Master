using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using ReleaseMaster.Data;

namespace ReleaseMaster.Tests;

/// <summary>Startet die Anwendung im Test mit einem eigenen, leeren Datenverzeichnis.</summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    private static readonly object Gate = new();

    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "rm-test-" + Guid.NewGuid().ToString("N"));
    public string DbPath => Path.Combine(DataDir, "releasemaster.db");

    /// <summary>
    /// Ist RM_TEST_SQLSERVER gesetzt (Verbindung zur master-Datenbank), läuft jede Instanz mit einer eigenen, neuen
    /// Datenbank auf diesem SQL Server statt mit SQLite. So prüft dieselbe Testsuite beide Datenbanken.
    /// </summary>
    public static string? SqlServerMaster => Environment.GetEnvironmentVariable("RM_TEST_SQLSERVER") is { Length: > 0 } cs ? cs : null;
    public static bool OnSqlServer => SqlServerMaster is not null;

    /// <summary>Verbindung zur Testdatenbank dieser Instanz (nur bei SQL Server).</summary>
    public string? SqlServerConnection { get; }

    private readonly IReadOnlyDictionary<string, string?> _settings;

    public AppFactory() : this(new Dictionary<string, string?>()) { }

    /// <summary>Mit zusätzlichen Einstellungen, als kämen sie aus config.json oder der Umgebung (z. B. Servermodus).</summary>
    internal AppFactory(IReadOnlyDictionary<string, string?> settings)
    {
        _settings = settings;
        if (SqlServerMaster is { } master) SqlServerConnection = TestSqlServer.CreateDatabase(master);
        // Das Datenverzeichnis wird beim Start aus der Umgebung gelesen; deshalb einzeln starten.
        lock (Gate)
        {
            Environment.SetEnvironmentVariable("DataDir", DataDir);
            _ = Server;
        }
    }

    /// <summary>
    /// Die Datenbank kommt über die Host-Einstellungen, nicht über Umgebungsvariablen: Tests der Kommandozeile
    /// (Sicherung, Notfallzugang) lesen die Umgebung des Prozesses und liefen sonst parallel auf einer fremden Datenbank.
    /// </summary>
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        foreach (var (k, v) in _settings) builder.UseSetting(k, v);
        if (SqlServerConnection is null) return;
        builder.UseSetting("Database:Provider", "SqlServer");
        builder.UseSetting("Database:ConnectionString", SqlServerConnection);
    }

    private HttpClient? _admin;

    /// <summary>Angemeldeter erster Administrator (Rollen Administrator, Autor, Prüfer). Richtet beim ersten Aufruf ein.</summary>
    public HttpClient Admin()
    {
        if (_admin is not null) return _admin;
        var http = CreateClient();
        var code = File.ReadAllText(Path.Combine(DataDir, "ersteinrichtung.txt")).Trim();
        var r = http.PostAsJsonAsync("/api/setup", new { login = "admin", display = "Admin", password = Password, code }).Result;
        r.EnsureSuccessStatusCode();
        return _admin = http;
    }

    public const string Password = "geheim-und-lang-genug";

    /// <summary>Legt einen Benutzer direkt in der Datenbank an und meldet ihn an.</summary>
    public HttpClient As(string login, params string[] roles)
    {
        Admin();
        Sql($"INSERT INTO users(login, display, roles, password_hash) SELECT '{login}', '{login}', '{string.Join(',', roles)}', '{ReleaseMaster.Auth.Passwords.Hash(Password)}' WHERE NOT EXISTS (SELECT 1 FROM users WHERE login='{login}')");
        var http = CreateClient();
        var r = http.PostAsJsonAsync("/api/auth/login", new { login, password = Password }).Result;
        r.EnsureSuccessStatusCode();
        return http;
    }

    /// <summary>Direkter Zugriff auf die Datei, so wie ihn jemand mit Zugang zum Server hätte.</summary>
    public int Sql(string sql)
    {
        using var c = Connect();
        using var cmd = c.CreateCommand();
        cmd.CommandText = SqlServerConnection is null ? sql : SqlServerDialect.Convert(sql);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Ändert eine geschützte Tabelle wie jemand mit vollen Rechten auf die Datenbank: Schutz-Trigger aus, dann die Anweisung.</summary>
    public int Tamper(string table, string sql) => Sql((SqlServerConnection is null
        ? $"DROP TRIGGER IF EXISTS {table}_no_update; DROP TRIGGER IF EXISTS {table}_no_delete; "
        : $"DISABLE TRIGGER ALL ON [{table}]; ") + sql);

    /// <summary>Eigener Zugang zur Datenbank dieser Instanz (SQLite-Datei oder SQL-Server-Testdatenbank).</summary>
    public Db OpenDb() => SqlServerConnection is { } cs
        ? new Db(new DbSettings { Kind = DbKind.SqlServer, ConnectionString = cs }, pooling: false)
        : new Db(DbPath, pooling: false);

    /// <summary>Erste Spalte aller Zeilen als Text.</summary>
    public List<string> Strings(string sql) => OpenDb().Query(sql, r => r.GetString(0));

    public long ScalarLong(string sql)
    {
        using var c = Connect();
        using var cmd = c.CreateCommand();
        cmd.CommandText = SqlServerConnection is null ? sql : SqlServerDialect.Convert(sql);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private System.Data.Common.DbConnection Connect()
    {
        System.Data.Common.DbConnection c = SqlServerConnection is { } cs
            ? new SqlConnection(cs)
            : new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        if (SqlServerConnection is { } cs) TestSqlServer.DropDatabase(SqlServerMaster!, cs);
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
    }
}
