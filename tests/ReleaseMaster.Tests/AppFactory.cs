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

    /// <summary>Direkter Zugriff auf die Datei, so wie ihn jemand mit Zugang zum Server hätte.</summary>
    public int Sql(string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
    }
}
