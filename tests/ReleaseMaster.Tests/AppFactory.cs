using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace ReleaseMaster.Tests;

/// <summary>Startet die Anwendung im Test mit einem eigenen, leeren Datenverzeichnis.</summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    private static readonly object Gate = new();

    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "rm-test-" + Guid.NewGuid().ToString("N"));
    public string DbPath => Path.Combine(DataDir, "releasemaster.db");

    public AppFactory()
    {
        // Das Datenverzeichnis wird beim Start aus der Umgebung gelesen; deshalb einzeln starten.
        lock (Gate)
        {
            Environment.SetEnvironmentVariable("DataDir", DataDir);
            _ = Server;
        }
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
        Sql($"INSERT OR IGNORE INTO users(login, display, roles, password_hash) VALUES('{login}', '{login}', '{string.Join(',', roles)}', '{ReleaseMaster.Auth.Passwords.Hash(Password)}')");
        var http = CreateClient();
        var r = http.PostAsJsonAsync("/api/auth/login", new { login, password = Password }).Result;
        r.EnsureSuccessStatusCode();
        return http;
    }

    /// <summary>Direkter Zugriff auf die Datei, so wie ihn jemand mit Zugang zum Server hätte.</summary>
    public int Sql(string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }

    public long ScalarLong(string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
    }
}
