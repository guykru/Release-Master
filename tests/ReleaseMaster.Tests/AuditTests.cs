using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ReleaseMaster.Tests;

public sealed class AuditTests
{
    private static async Task<JsonElement> Verify(HttpClient http) =>
        await http.GetFromJsonAsync<JsonElement>("/api/audit/verify");

    [Fact]
    public async Task Unveraenderte_Kette_wird_als_gueltig_gemeldet()
    {
        using var app = new AppFactory();
        var http = app.Admin();
        await http.PostAsJsonAsync("/api/releases", new { name = "A" });
        await http.PostAsJsonAsync("/api/releases/1/entries", new { category = "Neu" });

        var v = await Verify(http);
        Assert.True(v.GetProperty("ok").GetBoolean());
        Assert.Equal(3, v.GetProperty("count").GetInt32()); // Ersteinrichtung, Release, Eintrag
    }

    [Fact]
    public async Task Audit_Eintraege_lassen_sich_weder_aendern_noch_loeschen()
    {
        using var app = new AppFactory();
        await app.Admin().PostAsJsonAsync("/api/releases", new { name = "A" });

        Assert.Throws<SqliteException>(() => app.Sql("UPDATE audit SET detail='manipuliert'"));
        Assert.Throws<SqliteException>(() => app.Sql("DELETE FROM audit"));
    }

    [Fact]
    public async Task Manipulation_an_der_Datei_wird_erkannt()
    {
        using var app = new AppFactory();
        var http = app.Admin();
        await http.PostAsJsonAsync("/api/releases", new { name = "A" });
        await http.PostAsJsonAsync("/api/releases", new { name = "B" });
        await http.PostAsJsonAsync("/api/releases", new { name = "C" });

        // Wer die Datei direkt bearbeiten kann, kann auch die Sperren entfernen. Die Kette muss es trotzdem zeigen.
        app.Sql("DROP TRIGGER IF EXISTS audit_no_update; UPDATE audit SET detail='manipuliert' WHERE id=2");

        var v = await Verify(http);
        Assert.False(v.GetProperty("ok").GetBoolean());
        Assert.Equal(2, v.GetProperty("brokenAt").GetInt64());
    }

    [Fact]
    public async Task Entfernter_Eintrag_in_der_Mitte_wird_erkannt()
    {
        using var app = new AppFactory();
        var http = app.Admin();
        await http.PostAsJsonAsync("/api/releases", new { name = "A" });
        await http.PostAsJsonAsync("/api/releases", new { name = "B" });
        await http.PostAsJsonAsync("/api/releases", new { name = "C" });

        app.Sql("DROP TRIGGER IF EXISTS audit_no_delete; DELETE FROM audit WHERE id=2");

        var v = await Verify(http);
        Assert.False(v.GetProperty("ok").GetBoolean());
        Assert.Equal(3, v.GetProperty("brokenAt").GetInt64());
    }

    [Fact]
    public void Pruefwert_unterscheidet_verschobene_Feldgrenzen()
    {
        var a = Db.AuditHash("", "2026-12-08T10:00:00Z", "lokal", "a|b", "c");
        var b = Db.AuditHash("", "2026-12-08T10:00:00Z", "lokal", "a", "b|c");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Aenderung_und_Audit_Eintrag_werden_gemeinsam_verworfen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new Db(Path.Combine(dir, "t.db"));
            db.Init();

            Assert.Throws<InvalidOperationException>(() => db.Write<int>(tx =>
            {
                tx.Insert("INSERT INTO releases(name, customer, version, status, planned) VALUES($a,'','v0.1','Entwurf','')", "A");
                tx.Audit("lokal", "Release erstellt", "A");
                throw new InvalidOperationException("Absturz mitten in der Änderung");
            }));

            Assert.Empty(db.Query("SELECT id FROM releases", r => r.GetInt64(0)));
            Assert.Empty(db.Query("SELECT id FROM audit", r => r.GetInt64(0)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Datenbank_aus_der_ersten_Version_bleibt_nach_dem_Update_gueltig()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "t.db");
            // So hat Version 0.1 den ersten Eintrag geschrieben: Felder mit | verbunden.
            const string ts = "2026-12-08T10:00:00.0000000Z";
            var old = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"|{ts}|lokal|Release erstellt|#1 Alt")));
            using (var c = new SqliteConnection($"Data Source={file};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE audit(id INTEGER PRIMARY KEY AUTOINCREMENT, ts TEXT NOT NULL, user TEXT NOT NULL,
                      action TEXT NOT NULL, detail TEXT NOT NULL, hash TEXT NOT NULL);
                    INSERT INTO audit(ts, user, action, detail, hash) VALUES('{ts}','lokal','Release erstellt','#1 Alt','{old}');
                    """;
                cmd.ExecuteNonQuery();
            }

            var db = new Db(file);
            db.Init();
            db.Init(); // Ein zweiter Start darf nichts verändern.
            db.Write(tx => { tx.Audit("lokal", "Release erstellt", "#2 Neu"); return 0; });

            Assert.Equal(new AuditCheck(true, 2, null), db.VerifyAudit());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }
}
