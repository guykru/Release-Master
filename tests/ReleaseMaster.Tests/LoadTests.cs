using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;

namespace ReleaseMaster.Tests;

/// <summary>
/// Datenmenge nach etwa fünf Jahren mit mehreren Kunden: 300 Releases mit je 20 Einträgen samt Texten,
/// 20'000 Changes und 20'000 Incidents aus dem Ticket-System. Die häufigsten Seiten müssen dann noch zügig antworten.
/// Die Grenzen sind grosszügig (langsame CI-Rechner); sie fangen Abfragen ab, die mit den Daten wachsen.
/// Läuft allein (eigene Sammlung ohne Parallelität) und nimmt je Seite die beste von drei Messungen: Sonst misst er auf
/// dem CI-Rechner vor allem, wie viele andere Tests gerade gleichzeitig laufen (16.12.2026: Ticketliste 1147 ms statt 300 ms).
/// </summary>
[Collection(LoadTestsAlone.Name)]
public sealed class LoadTests
{
    private const int Releases = 300, EntriesPer = 20, Tickets = 20_000;

    [Fact, Trait("Db", "SqliteOnly")]
    public async Task Haeufige_Seiten_bleiben_bei_fuenf_Jahren_Daten_schnell()
    {
        using var app = new AppFactory();
        var admin = app.Admin();
        var seedRelease = await Flow.Release(admin, "Vorlage");
        var seedEntry = await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{seedRelease}/entries", new
        {
            category = "Neu", title = "Vorlage", description = new string('x', 1500), reference = "CHG-1",
        }));
        Seed(app.DbPath, seedRelease, seedEntry);

        var open = seedRelease;
        var timings = new List<(string Url, long Ms)>();
        foreach (var url in new[] { "/api/releases", "/api/tips", "/api/me/tasks", "/api/me/briefing", $"/api/releases/{open}/cockpit",
                     $"/api/releases/{open}/autopilot", "/api/heat/changes", "/api/heat/incidents", "/api/archive", "/api/calendar?month=" + AppClock.Today.ToString("yyyy-MM"), "/api/apps", "/api/audit" })
        {
            var warm = await admin.GetAsync(url); // erster Aufruf wärmt auf
            Assert.True(warm.IsSuccessStatusCode, url + ": " + (int)warm.StatusCode + " " + await warm.Content.ReadAsStringAsync());
            var best = long.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var sw = Stopwatch.StartNew();
                var r = await admin.GetAsync(url);
                sw.Stop();
                r.EnsureSuccessStatusCode();
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            timings.Add((url, best));
        }
        var report = string.Join(", ", timings.Select(t => $"{t.Url} {t.Ms} ms"));
        // Gemessen auf GitHub (16.12.2026): Cockpit 260 ms, Wochenübersicht 240 ms, Ticketlisten um 300 ms, Rest unter 160 ms.
        // Vorher lasen Cockpit und Wochenübersicht alle Tickets mehrmals neu (über 1 s).
        Assert.True(timings.All(t => t.Ms < 1000), "Zu langsam: " + report);
    }

    /// <summary>Vervielfacht ein echtes Release und einen echten Eintrag direkt in der Datenbank.</summary>
    private static void Seed(string dbPath, long releaseId, long entryId)
    {
        using var c = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        c.Open();
        using var tx = c.BeginTransaction();
        string Cols(string table) => string.Join(", ", Read(c, tx, $"SELECT name FROM pragma_table_info('{table}') WHERE name NOT IN ('id','release_id')"));
        var relCols = Cols("releases");
        var entryCols = Cols("entries");
        var customers = new[] { "Musterbank AG", "Beispiel Privatbank AG", "Regionalbank Seeland", "Kantonalbank Test", "Versicherung Muster" };
        var start = AppClock.Today.AddYears(-5);
        for (var i = 0; i < Releases; i++)
        {
            var planned = start.AddDays(i * 6).ToString("yyyy-MM-dd");
            Exec(c, tx, $"INSERT INTO releases({relCols}) SELECT {relCols} FROM releases WHERE id=$id", ("$id", releaseId));
            var rid = (long)Scalar(c, tx, "SELECT last_insert_rowid()")!;
            Exec(c, tx, "UPDATE releases SET name=$n, customer=$c, planned=$p, archived_at=$a WHERE id=$id",
                ("$n", "Release " + i), ("$c", customers[i % customers.Length]), ("$p", planned),
                ("$a", i < Releases - 20 ? AppClock.UtcNow.ToString("o") : ""), ("$id", rid));
            for (var e = 0; e < EntriesPer; e++)
                Exec(c, tx, $"INSERT INTO entries(release_id, {entryCols}) SELECT $rid, {entryCols} FROM entries WHERE id=$id", ("$rid", rid), ("$id", entryId));
        }
        var extra = "{\"Kategorie\":\"Standard\",\"Service\":\"Kernbanken\",\"Beschreibung\":\"" + new string('y', 400) + "\"}";
        foreach (var table in new[] { "heat_changes", "heat_incidents" })
            for (var n = 0; n < Tickets; n++)
                Exec(c, tx, table == "heat_changes"
                        ? "INSERT INTO heat_changes(number, status, subject, source, fetched_at, extra) VALUES($n, 'Abgeschlossen', $s, 'Export', $t, $x)"
                        : "INSERT INTO heat_incidents(number, status, subject, fetched_at, extra) VALUES($n, 'Gelöst', $s, $t, $x)",
                    ("$n", (100_000 + n).ToString()), ("$s", "Ticket " + n + " für " + customers[n % customers.Length]),
                    ("$t", AppClock.UtcNow.ToString("o")), ("$x", extra));
        tx.Commit();
    }

    private static List<string> Read(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static object? Scalar(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static void Exec(SqliteConnection c, SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>Lasttests laufen nicht gleichzeitig mit anderen Tests.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LoadTestsAlone
{
    public const string Name = "Lasttest allein";
}
