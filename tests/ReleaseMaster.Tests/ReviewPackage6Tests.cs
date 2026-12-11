using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ReleaseMaster.Setup;

namespace ReleaseMaster.Tests;

/// <summary>Vierte unabhängige Prüfung (11.12.2026): Löschantrag und Ersteinrichtung.</summary>
public sealed class ReviewPackage6Tests(AppFactory app) : IClassFixture<AppFactory>
{
    private static Task<HttpResponseMessage> Confirm(HttpClient c, long rid, string name) =>
        c.PostAsJsonAsync($"/api/releases/{rid}/delete-confirm", new { confirm = name });

    [Fact]
    public async Task Loeschantrag_friert_den_Stand_ein_und_loescht_nie_ein_freigegebenes_Release()
    {
        var (rid, approver) = await Flow.SealedRelease(app, "Antrag 1.0");
        var admin = app.Admin();
        var second = app.As("admin-zwei", "Administrator");
        // Wieder öffnen, Löschung beantragen (wartet auf die zweite Person).
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-18" })).EnsureSuccessStatusCode();
        var asked = await admin.PostAsJsonAsync($"/api/releases/{rid}/delete-request", new { confirm = "Antrag 1.0", reason = "Doppelt angelegt, bitte entfernen" });
        asked.EnsureSuccessStatusCode();
        Assert.False((await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetBoolean());

        // Solange der Antrag offen ist, bleibt der Stand eingefroren: keine Änderung, keine Freigabe.
        var frozen = await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-20" });
        Assert.Equal(HttpStatusCode.Conflict, frozen.StatusCode);
        Assert.Contains("Löschung beantragt", await frozen.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/releases/{rid}/entries", new { title = "Nachgeschoben" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await approver.PostAsync($"/api/releases/{rid}/approve", null)).StatusCode);
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM audit WHERE action='Löschung versiegelter Entwurf beantragt'"));

        // Zurückgezogen: wieder änderbar, und die normale Freigabe geht.
        (await admin.DeleteAsync($"/api/releases/{rid}/delete-request")).EnsureSuccessStatusCode();
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM audit WHERE action='Löschung versiegelter Entwurf zurückgezogen'"));
        var approved = await approver.PostAsync($"/api/releases/{rid}/approve", null);
        Assert.True(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync());

        // Auch ein Antrag, der trotzdem noch in der Datenbank stünde, löscht kein freigegebenes Release.
        app.Sql($"UPDATE releases SET delete_requested_by='admin', delete_requested_at='2026-12-11T10:00:00Z', delete_reason='Alter Antrag aus dem Entwurf' WHERE id={rid}");
        var late = await Confirm(second, rid, "Antrag 1.0");
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Contains("freigegeben", await late.Content.ReadAsStringAsync());
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM releases WHERE id={rid}"));
        Assert.Equal(2, app.ScalarLong($"SELECT COUNT(*) FROM seals WHERE release_id={rid}"));
    }

    [Fact]
    public async Task Anmeldename_trifft_nie_die_Bremse_der_Ersteinrichtung()
    {
        using var fresh = new AppFactory(new Dictionary<string, string?> { ["Server:Mode"] = "Server" });
        var http = fresh.CreateClient();
        // Im Test hat der Absender keine Adresse: Der Schlüssel der Ersteinrichtung wäre genau «setup:».
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/auth/login", new { login = "setup:", password = "falsch-falsch" })).StatusCode);
        var code = File.ReadAllText(Path.Combine(fresh.DataDir, "ersteinrichtung.txt")).Trim();
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("/api/setup/check", new { code })).StatusCode);
    }

    [Fact]
    public void Notfallzugang_beendet_den_Demo_Modus()
    {
        using var d = new TempData();
        d.Db.Write(tx => { tx.SetMeta(DemoMode.ActiveKey, "2026-12-11T10:00:00Z"); tx.SetMeta(DemoMode.ByKey, "chefin"); return 0; });
        var output = new StringWriter();
        Assert.Equal(0, AdminCommand.Run(["notfall-admin", "anna"], d.Dir, output));
        Assert.Contains("Demo-Modus", output.ToString());
        Assert.Equal(0, d.Db.Query("SELECT COUNT(*) FROM meta WHERE key IN ('demo_active','demo_by')", r => r.GetInt64(0))[0]);
        Assert.Contains("Demo-Modus beendet", d.Db.Query("SELECT action FROM audit", r => r.GetString(0)));
        Assert.True(d.Db.VerifyAudit().Ok);
        // Ohne laufende Demo: kein zusätzlicher Eintrag.
        var before = d.Db.Query("SELECT COUNT(*) FROM audit", r => r.GetInt64(0))[0];
        Assert.Equal(0, AdminCommand.Run(["notfall-admin", "anna"], d.Dir, new StringWriter()));
        Assert.Equal(before + 1, d.Db.Query("SELECT COUNT(*) FROM audit", r => r.GetInt64(0))[0]);
    }
}

/// <summary>Demo-Modus: Rechte, öffentliche Links, gesperrte Wege. Eigene App, weil der Schalter global gilt.</summary>
public sealed class ReviewPackage6DemoTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static readonly object On = new { confirm = "DEMO" };

    private HttpClient Public(string token)
    {
        var c = app.CreateClient();
        c.DefaultRequestHeaders.Add("X-Access-Token", token);
        return c;
    }

    [Fact]
    public async Task Echte_Links_gelten_weiter_und_nur_echte_Administratoren_beenden_die_Demo()
    {
        var admin = app.Admin();
        var leser = app.As("nur-leser", "Leser");
        // Echter Empfänger-Link aus dem echten Betrieb.
        var (rid, _) = await Flow.SealedRelease(app, "Echt 1.0");
        await Flow.Id(await admin.PostAsJsonAsync($"/api/releases/{rid}/recipients", new { name = "IT Person", email = "it.person@bank.example", audience = "it" }));
        var sent = await (await admin.PostAsync($"/api/releases/{rid}/send", null)).Content.ReadFromJsonAsync<JsonElement>();
        var url = sent.GetProperty("links")[0].GetProperty("url").GetString()!;
        var token = url[(url.IndexOf('#') + 1)..];

        (await admin.PostAsJsonAsync("/api/demo/start", On)).EnsureSuccessStatusCode();
        var demo = app.Services.GetRequiredService<DemoMode>();

        // Der Empfänger kann während der Demo lesen und bestätigen; das landet in der echten Datenbank.
        var view = await Public(token).GetAsync("/api/public/recipient");
        Assert.Equal(HttpStatusCode.OK, view.StatusCode);
        (await Public(token).PostAsync("/api/public/recipient/ack", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM recipients WHERE ack_at<>''"));
        Assert.Equal("Kenntnisnahme bestätigt", app.Strings("SELECT action FROM audit ORDER BY id DESC LIMIT 1")[0]);
        Assert.Equal(0, demo.Current.Query("SELECT COUNT(*) FROM audit WHERE action='Kenntnisnahme bestätigt'", r => r.GetInt64(0))[0]);
        // Ein unbekannter Link bleibt abgewiesen.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Public("gibt-es-nicht").GetAsync("/api/public/recipient")).StatusCode);

        // Wer nur in der Demo Administrator ist, beendet sie nicht und setzt sie nicht zurück.
        demo.Current.Write(tx => tx.Exec("UPDATE users SET roles='Administrator' WHERE login='nur-leser'"));
        Assert.Equal(HttpStatusCode.OK, (await leser.GetAsync("/api/demo")).StatusCode);
        var realAudit = app.ScalarLong("SELECT COUNT(*) FROM audit");
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/demo/stop", On)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await leser.PostAsJsonAsync("/api/demo/reset", On)).StatusCode);
        Assert.True(demo.Active);
        Assert.Equal(realAudit, app.ScalarLong("SELECT COUNT(*) FROM audit"));

        // Passwörter und Sperren gälten nur in der Demo und verfielen beim Beenden: gesperrt.
        var uid = demo.Current.Query("SELECT id FROM users WHERE login='nur-leser'", r => r.GetInt64(0))[0];
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/auth/password", new { current = AppFactory.Password, @new = "ein-ganz-neues-passwort" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/users/{uid}/password", new { @new = "ein-ganz-neues-passwort" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/users/{uid}", new { active = false })).StatusCode);
        // Rollen ändern geht in der Demo weiter.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{uid}", new { roles = new[] { "Leser", "Autor" } })).StatusCode);
        // Anmeldeversuche während der Demo stehen auch im echten Audit-Trail.
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsJsonAsync("/api/auth/login", new { login = "admin", password = "geraten-geraten" })).StatusCode);
        Assert.Equal(1, app.ScalarLong("SELECT COUNT(*) FROM audit WHERE action='Anmeldung fehlgeschlagen' AND detail='Im Demo-Modus'"));
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/audit/verify")).GetProperty("ok").GetBoolean());

        // Heat einrichten bleibt gesperrt, auch mit Schrägstrich am Ende.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/heat/", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/heat/test", null)).StatusCode);

        (await admin.PostAsJsonAsync("/api/demo/stop", On)).EnsureSuccessStatusCode();
        Assert.False(demo.Active);
    }

    [Fact]
    public void Halb_aufgebaute_Demo_wird_beim_Start_neu_aufgebaut()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rm-demo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var real = new Db(Path.Combine(dir, "releasemaster.db"), pooling: false);
            real.Init();
            real.Write(tx => tx.Exec("INSERT INTO users(login, display, roles) VALUES('chefin', 'Chefin', 'Administrator')"));
            var demo = new DemoMode(real, dir);
            demo.Start("chefin");
            var file = demo.Current.Path;
            // Als wäre der Dienst mitten im Aufbau beendet worden: Merker fehlt, Benutzer fehlen.
            demo.Current.Write(tx => { tx.Exec("DELETE FROM meta WHERE key='demo_seeded'"); tx.Exec("DELETE FROM users"); return 0; });

            var again = new DemoMode(real, dir);
            Assert.NotNull(again.Resume());
            Assert.True(again.Active);
            Assert.NotEqual(file, again.Current.Path);
            Assert.True(again.Current.Query("SELECT COUNT(*) FROM users", r => r.GetInt64(0))[0] > 0);
            Assert.Equal(3, again.Current.Query("SELECT COUNT(*) FROM releases", r => r.GetInt64(0))[0]);
            again.Stop("chefin");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}

/// <summary>Nur eine administrierende Person: Ein wieder geöffneter Entwurf mit Siegel lässt sich nicht allein löschen.</summary>
public sealed class ReviewPackage6AloneTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Wieder_geoeffneter_Entwurf_braucht_immer_eine_zweite_Person()
    {
        var (rid, _) = await Flow.SealedRelease(app, "Umweg 1.0");
        var admin = app.Admin();
        (await admin.PutAsJsonAsync($"/api/releases/{rid}/planned", new { planned = "2026-12-18" })).EnsureSuccessStatusCode();
        var r = await admin.PostAsJsonAsync($"/api/releases/{rid}/delete-request", new { confirm = "Umweg 1.0", reason = "Allein über den Umweg löschen" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("zweite administrierende Person", await r.Content.ReadAsStringAsync());
        Assert.Equal(1, app.ScalarLong($"SELECT COUNT(*) FROM releases WHERE id={rid}"));
    }
}
