using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ReleaseMaster.Domain;

namespace ReleaseMaster.Tests;

/// <summary>
/// Demo-Modus: erfundene Beispieldaten in einer eigenen Datenbank. Die echten Daten (Releases, Audit-Kette, Siegel,
/// Kundenkartei) bleiben unberührt; nur Ein- und Ausschalten steht im echten Audit-Trail. Eigene App, weil der Schalter global gilt.
/// </summary>
public sealed class DemoTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static readonly object On = new { confirm = "DEMO" };

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode) throw new Exception($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Demo_bringt_Beispieldaten_mit_und_laesst_die_echten_Daten_unberuehrt()
    {
        var admin = app.Admin();
        var leser = app.As("demo-leser", "Leser");
        var realRelease = await Flow.Release(admin, "Echtes Release", customer: "Echte Bank AG");
        var realAudit = app.ScalarLong("SELECT COUNT(*) FROM audit");
        var realHead = app.Strings("SELECT hash FROM audit ORDER BY id DESC LIMIT 1")[0];

        // Nur Administratoren, und nur mit dem eingetippten Wort.
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/demo/start", On)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/demo/start", new { confirm = "ja" })).StatusCode);

        var started = await Json(await admin.PostAsJsonAsync("/api/demo/start", On));
        var s = started.GetProperty("summary");
        Assert.Equal(35, s.GetProperty("apps").GetInt32());
        Assert.True(s.GetProperty("customers").GetInt32() >= 5);
        Assert.Equal(40, s.GetProperty("incidents").GetInt32());
        Assert.Equal(21, s.GetProperty("problems").GetInt32());
        Assert.True(s.GetProperty("changes").GetInt32() >= 30);
        Assert.True(s.GetProperty("contacts").GetInt32() >= 20);
        Assert.Equal(3, s.GetProperty("releases").GetInt32());

        // Dieselbe Sitzung arbeitet weiter, jetzt mit den Beispieldaten; das Banner weiss es.
        var me = await admin.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.True(me.GetProperty("demo").GetBoolean());
        Assert.Contains("Freigeber", me.GetProperty("roles").EnumerateArray().Select(x => x.GetString()));
        var releases = await admin.GetFromJsonAsync<JsonElement>("/api/releases");
        Assert.Equal(3, releases.GetArrayLength());
        Assert.DoesNotContain(releases.EnumerateArray(), r => r.GetProperty("name").GetString() == "Echtes Release");
        Assert.Contains(releases.EnumerateArray(), r => r.GetProperty("status").GetString() == "Freigegeben");
        // Auch Leser sehen die Demo (alle Benutzer wurden übernommen).
        Assert.Equal(3, (await leser.GetFromJsonAsync<JsonElement>("/api/releases")).GetArrayLength());

        // Versiegelte Beispiel-Fassung: eigene, gültige Kette, PDF mit DEMO im Namen.
        var archive = await admin.GetFromJsonAsync<JsonElement>("/api/archive");
        var seal = archive.EnumerateArray().Single().GetProperty("id").GetInt64();
        Assert.True((await admin.GetFromJsonAsync<JsonElement>($"/api/archive/{seal}/verify")).GetProperty("ok").GetBoolean());
        var pdf = await admin.GetAsync($"/api/archive/{seal}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Contains("DEMO", pdf.Content.Headers.ContentDisposition!.FileName);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify")).GetProperty("ok").GetBoolean());

        // Release im Status «In Prüfung» mit Lücken und «speziell testen»; Applikationen und Empfänger aus der Kundenkartei.
        var review = releases.EnumerateArray().First(r => r.GetProperty("customer").GetString() == "Beispielbank Testtal").GetProperty("id").GetInt64();
        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/releases/{review}");
        var entries = detail.GetProperty("entries").EnumerateArray().ToList();
        Assert.True(entries.Count >= 5);
        Assert.Contains(entries, e => e.GetProperty("status").GetString() == "In Prüfung");
        Assert.Contains(entries, e => e.GetProperty("status").GetString() == "Entwurf");
        Assert.NotEmpty(await admin.GetFromJsonAsync<JsonElement[]>($"/api/releases/{review}/apps") ?? []);

        // Arbeiten in der Demo ändert die echte Datenbank nicht.
        await Flow.Release(admin, "Nur in der Demo", customer: "Musterwerke AG");
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM releases"));
        Assert.Equal(0, app.ScalarLong("SELECT COUNT(*) FROM applications"));
        Assert.Equal(0, app.ScalarLong("SELECT COUNT(*) FROM seals"));
        Assert.Equal(realAudit + 1, app.ScalarLong("SELECT COUNT(*) FROM audit"));
        Assert.Equal("Demo-Modus eingeschaltet", app.Strings("SELECT action FROM audit ORDER BY id DESC LIMIT 1")[0]);
        Assert.Equal(realHead, app.Strings("SELECT hash FROM audit ORDER BY id DESC LIMIT 1 OFFSET 1")[0]);

        // Gesperrt, weil es echte Dateien oder Systeme beträfe.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync("/api/backup/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.GetAsync("/api/update/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/heat/sync", null)).StatusCode);

        // Nachimport vorführen: Stand 2 einmal einspielen.
        var second = await Json(await admin.PostAsync("/api/demo/second-stand", null));
        Assert.True(second.GetProperty("count").GetInt32() > 0);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/demo/second-stand", null)).StatusCode);

        // Zurücksetzen baut neu auf: das eigene Release ist weg, Stand 1 gilt wieder.
        var reset = await Json(await admin.PostAsJsonAsync("/api/demo/reset", On));
        Assert.False(reset.GetProperty("summary").GetProperty("secondStand").GetBoolean());
        Assert.Equal(3, (await admin.GetFromJsonAsync<JsonElement>("/api/releases")).GetArrayLength());

        // Ausschalten: zurück zu den echten Daten, die Demo-Datei ist weg.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/demo/stop", new { })).StatusCode);
        await Json(await admin.PostAsJsonAsync("/api/demo/stop", On));
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("demo").GetBoolean());
        var back = await admin.GetFromJsonAsync<JsonElement>("/api/releases");
        Assert.Equal(realRelease, back.EnumerateArray().Single().GetProperty("id").GetInt64());
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDir, "demo"), "*.db"));
        Assert.Equal(new[] { "Demo-Modus beendet", "Demo-Daten zurückgesetzt", "Demo-Modus eingeschaltet" },
            app.Strings("SELECT action FROM audit ORDER BY id DESC LIMIT 3"));
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify")).GetProperty("ok").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/backup/settings")).StatusCode);
    }

    [Fact]
    public void Demo_ueberlebt_einen_Neustart_und_schickt_nichts_nach_aussen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rm-demo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var real = new Db(Path.Combine(dir, "releasemaster.db"), pooling: false);
            real.Init();
            real.Write(tx =>
            {
                tx.Exec("INSERT INTO users(login, display, roles) VALUES('chefin', 'Chefin', 'Administrator')");
                tx.SetSetting("Mail:Host", "smtp.example.test");
                tx.SetSetting("Mail:From", "release@example.test");
                return 0;
            });
            var cfg = new ConfigurationBuilder().Build();
            Assert.True(new Mailer(real, cfg).Configured);

            var demo = new DemoMode(real, dir);
            Assert.Null(demo.Resume());
            demo.Start("chefin");
            var file = demo.Current.Path;
            Assert.True(demo.Current.IsDemo);
            // Auch wenn jemand in der Demo einen Mailserver einträgt: es geht nichts hinaus.
            demo.Current.Write(tx => { tx.SetSetting("Mail:Host", "smtp.example.test"); tx.SetSetting("Mail:From", "x@example.test"); return 0; });
            Assert.False(new Mailer(demo.Current, cfg).Configured);
            var mailer = new Mailer(demo.Current, cfg);
            Assert.Throws<InvalidOperationException>(() => { mailer.Send("a@example.test", "Test", "Test"); });

            // Neustart: derselbe Stand geht weiter.
            var again = new DemoMode(real, dir);
            Assert.NotNull(again.Resume());
            Assert.True(again.Active);
            Assert.Equal(file, again.Current.Path);
            Assert.Equal("chefin", again.Started()!.Value.By);

            again.Stop("chefin");
            Assert.False(again.Active);
            Assert.Same(real, again.Current);
            Assert.Empty(Directory.GetFiles(Path.Combine(dir, "demo"), "*.db"));
            Assert.True(real.VerifyAudit().Ok);
            Assert.Equal(0, real.Query("SELECT COUNT(*) FROM releases", r => r.GetInt64(0))[0]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Beispieldaten_sind_eingebettet_und_erfunden()
    {
        foreach (var f in DemoSeed.Files)
        {
            var (name, bytes) = DemoSeed.Read(f.Prefix);
            Assert.EndsWith(".xlsx", name);
            Assert.NotEmpty(bytes);
        }
        // Alle E-Mail-Adressen der Kontakte enden auf .example.test: nichts davon kann zugestellt werden.
        var (file, data) = DemoSeed.Read("Customer Export");
        var table = TableReader.Read(file, new MemoryStream(data)).First();
        var email = Array.FindIndex(table.Header, h => h.Equals("Email", StringComparison.OrdinalIgnoreCase));
        Assert.All(table.Rows, r => Assert.EndsWith(".example.test", r[email]));
    }
}
